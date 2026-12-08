using System.Numerics;
using System.Runtime.InteropServices;
using IslandsGame.Core;

namespace IslandsGame.UI;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct UiVertex
{
    public Vector2 Pos;
    public Vector2 Uv;
    public Vector4 Color;

    public UiVertex(Vector2 pos, Vector2 uv, Vector4 color)
    {
        Pos = pos;
        Uv = uv;
        Color = color;
    }
}

public sealed class RustHudBuilder
{
    public const int MaxVertices = 48000;
    private const int MapGridRes = 44;
    private readonly List<UiVertex> _verts = new(12288);
    private readonly List<(float x, float y, float w, float h, bool isBelt, int idx)> _slotRects = [];
    private readonly List<(float x, float y, float w, float h, int recipeIdx)> _craftRects = [];
    private readonly List<(float x, float y, float w, float h, int researchIdx)> _researchRects = [];
    private (float x, float y, float w, float h) _researchCloseRect;
    private int _cachedMapTopoVersion = -1;
    private Vector4[]? _mapTerrainCache;
    private float _w;
    private float _h;
    private float _uiScale = 1f;
    private VulkanFontAtlas _font = null!;

    public IReadOnlyList<UiVertex> Vertices => _verts;
    public int OverlayStartVertex { get; private set; }
    public (float X, float Y, float W, float H) InventoryCharScreenRect { get; private set; }

    public bool IsPointInCharCard(Vector2 mousePos, float fbScaleX, float fbScaleY)
    {
        float fx = mousePos.X * fbScaleX;
        float fy = mousePos.Y * fbScaleY;
        var r = InventoryCharScreenRect;
        return r.W > 1f && fx >= r.X && fx <= r.X + r.W && fy >= r.Y && fy <= r.Y + r.H;
    }

    public void ProcessMouseDragAndDrop(WorldState world, InputState input, float fbScaleX, float fbScaleY)
    {
        if (!world.UiOpen) return;

        float mx = (input.MousePos.X * fbScaleX) / _uiScale;
        float my = (input.MousePos.Y * fbScaleY) / _uiScale;

        if (world.ShowResearch && !world.ShowInventory)
        {
            if (input.MouseLeftPressed)
            {
                if (mx >= _researchCloseRect.x && mx <= _researchCloseRect.x + _researchCloseRect.w &&
                    my >= _researchCloseRect.y && my <= _researchCloseRect.y + _researchCloseRect.h)
                {
                    world.ShowResearch = false;
                    return;
                }

                foreach (var rr in _researchRects)
                {
                    if (mx >= rr.x && mx <= rr.x + rr.w && my >= rr.y && my <= rr.y + rr.h)
                    {
                        if (world.Inv.TryResearch(rr.researchIdx, out string msg))
                            world.QueueSound(SoundEventKind.Notify);
                        if (!string.IsNullOrEmpty(msg))
                            world.ShowToast(msg);
                        return;
                    }
                }
            }
            return;
        }

        if (!world.ShowInventory) return;

        if (input.MouseLeftPressed)
        {
            foreach (var sr in _slotRects)
            {
                if (mx >= sr.x && mx <= sr.x + sr.w && my >= sr.y && my <= sr.y + sr.h)
                {
                    world.Inv.BeginDrag(sr.isBelt, sr.idx);
                    return;
                }
            }
            foreach (var cr in _craftRects)
            {
                if (mx >= cr.x && mx <= cr.x + cr.w && my >= cr.y && my <= cr.y + cr.h)
                {
                    if (world.Inv.StartCraft(cr.recipeIdx, out string msg) || !string.IsNullOrEmpty(msg))
                        world.ShowToast(msg);
                    return;
                }
            }
        }

        if (input.MouseLeftReleased && world.Inv.DragSource != null)
        {
            foreach (var sr in _slotRects)
            {
                if (mx >= sr.x && mx <= sr.x + sr.w && my >= sr.y && my <= sr.y + sr.h)
                {
                    world.Inv.DropOnSlot(sr.isBelt, sr.idx);
                    return;
                }
            }
            world.Inv.CancelDrag();
        }
    }

    public void Build(WorldState world, VulkanFontAtlas font, float width, float height, int _, Vector2 mouseFbPos)
    {
        _verts.Clear();
        _slotRects.Clear();
        _craftRects.Clear();
        _researchRects.Clear();
        _researchCloseRect = default;
        InventoryCharScreenRect = default;
        OverlayStartVertex = 0;
        _font = font;
        _uiScale = Math.Clamp(height / 900f, 0.95f, 1.65f);
        _w = MathF.Max(1f, width) / _uiScale;
        _h = MathF.Max(1f, height) / _uiScale;
        Vector2 mouseUi = mouseFbPos / _uiScale;

        var cellBg = new Vector4(0.09f, 0.10f, 0.12f, 0.80f);
        var cellHover = new Vector4(0.16f, 0.18f, 0.21f, 0.90f);
        var cellActive = new Vector4(0.18f, 0.23f, 0.28f, 0.92f);
        var cellBorder = new Vector4(1f, 1f, 1f, 0.09f);
        var rustOrange = new Vector4(0.83f, 0.44f, 0.20f, 0.96f);
        var skyBlue = new Vector4(0.32f, 0.60f, 0.80f, 0.94f);
        var textWhite = new Vector4(0.94f, 0.94f, 0.92f, 0.98f);
        var textDim = new Vector4(0.65f, 0.67f, 0.70f, 0.92f);
        var amber = new Vector4(0.88f, 0.68f, 0.30f, 1f);
        var green = new Vector4(0.45f, 0.69f, 0.36f, 1f);
        var red = new Vector4(0.82f, 0.31f, 0.28f, 1f);

        // Низкое здоровье — деликатная тёмно-красная виньетка по краям
        if (world.Health < 40f)
        {
            float intensity = (1f - Math.Clamp(world.Health / 40f, 0f, 1f)) * 0.28f;
            var vig = new Vector4(0.65f, 0.06f, 0.06f, intensity);
            var clear = new Vector4(0.65f, 0.06f, 0.06f, 0f);
            DrawGradRect(0f, 0f, _w, 60f, vig, clear);
            DrawGradRect(0f, _h - 60f, _w, 60f, clear, vig);
        }
        else if (world.InWater)
        {
            var uwVig = new Vector4(0.04f, 0.34f, 0.44f, 0.18f);
            var uwClear = new Vector4(0.04f, 0.34f, 0.44f, 0f);
            DrawGradRect(0f, 0f, _w, 54f, uwVig, uwClear);
            DrawGradRect(0f, _h - 54f, _w, 54f, uwClear, uwVig);
        }

        // Верхний минималистичный компас выживания
        if (!world.UiOpen && !world.OverviewCamera && !world.ShowMap)
            DrawCompass(world, textWhite, textDim, rustOrange);

        // Центр экрана: точка прицела и контекстный кейкап [E]
        if (!world.UiOpen && !world.ShowMap)
        {
            float cx = _w * 0.5f;
            float cy = _h * 0.5f;
            var dotCol = (world.HoldingPlan || world.HoldingTurret || world.HoldingDoor || world.HoldingWorkbench)
                ? (world.BuildPreviewValid ? new Vector4(0.40f, 0.88f, 0.48f, 0.92f) : new Vector4(0.92f, 0.30f, 0.28f, 0.92f))
                : (world.TargetedBot != null ? red : (world.HoldingBomb ? new Vector4(0.28f, 0.86f, 1.0f, 0.94f) : new Vector4(1f, 1f, 1f, 0.85f)));
            DrawRect(cx - 2f, cy - 2f, 4f, 4f, new Vector4(0f, 0f, 0f, 0.45f));
            DrawRect(cx - 1.25f, cy - 1.25f, 2.5f, 2.5f, dotCol);

            if (world.HitMarkerTimer > 0f)
            {
                float hmA = Math.Clamp(world.HitMarkerTimer / 0.12f, 0f, 1f);
                var hmCol = new Vector4(1f, 0.94f, 0.84f, hmA * 0.95f);
                DrawSegment(new(cx - 9f, cy - 9f), new(cx - 4f, cy - 4f), 2f, hmCol);
                DrawSegment(new(cx + 9f, cy - 9f), new(cx + 4f, cy - 4f), 2f, hmCol);
                DrawSegment(new(cx - 9f, cy + 9f), new(cx - 4f, cy + 4f), 2f, hmCol);
                DrawSegment(new(cx + 9f, cy + 9f), new(cx + 4f, cy + 4f), 2f, hmCol);
            }

            float hintY = cy + 28f;
            if (world.TargetedBot is { } bot)
            {
                DrawPanel(cx - 38f, cy + 16f, 76f, 6f, new Vector4(0.06f, 0.07f, 0.09f, 0.85f), new Vector4(1f, 1f, 1f, 0.14f));
                DrawRect(cx - 36f, cy + 18f, MathF.Max(2f, 72f * Math.Clamp(bot.Health / bot.MaxHealth, 0f, 1f)), 2.5f, red);
                hintY = cy + 32f;
            }
            else if (!string.IsNullOrEmpty(world.TargetInfoLabel) && world.TargetInfoMaxHp > 0f)
            {
                float lw = MeasureText(world.TargetInfoLabel, 13.5f);
                DrawTextShadow(cx - lw * 0.5f, cy + 12f, world.TargetInfoLabel, 13.5f, textWhite);
                DrawPanel(cx - 48f, cy + 30f, 96f, 6f, new Vector4(0.06f, 0.07f, 0.09f, 0.85f), new Vector4(1f, 1f, 1f, 0.14f));
                float pct = Math.Clamp(world.TargetInfoHp / world.TargetInfoMaxHp, 0f, 1f);
                var barCol = world.TargetInfoLabel.Contains("Чужая") ? red : skyBlue;
                DrawRect(cx - 46f, cy + 32f, MathF.Max(2f, 92f * pct), 2.5f, barCol);
                hintY = cy + 44f;
            }

            if (!string.IsNullOrEmpty(world.ContextHint))
                DrawContextPrompt(cx, hintY, world.ContextHint, rustOrange, textWhite, red);
        }

        // Компактная лента выбора чертежа (при удержании Плана строительства)
        if (world.HoldingPlan && !world.UiOpen && !world.ShowMap)
        {
            float bpW = 114f;
            float bpGap = 5f;
            float totalBpW = WorldState.Blueprints.Length * bpW + (WorldState.Blueprints.Length - 1) * bpGap;
            float bx0 = (_w - totalBpW) * 0.5f;
            float by0 = _h - 134f;
            for (int i = 0; i < WorldState.Blueprints.Length; i++)
            {
                var bp = WorldState.Blueprints[i];
                bool sel = i == world.SelectedBlueprintIdx;
                float bx = bx0 + i * (bpW + bpGap);
                DrawPanel(bx, by0, bpW, 34f,
                    sel ? new Vector4(0.14f, 0.28f, 0.42f, 0.88f) : new Vector4(0.09f, 0.11f, 0.13f, 0.72f),
                    sel ? new Vector4(0.40f, 0.76f, 1.0f, 0.55f) : cellBorder);
                if (sel) DrawRect(bx, by0, bpW, 2f, skyBlue);
                float nw = MeasureText(bp.Name, 14f);
                DrawTextShadow(bx + (bpW - nw) * 0.5f, by0 + 8.5f, bp.Name, 14f, sel ? textWhite : textDim);
            }
        }

        // === ПОЯС (6 СЛОТОВ) И ИНВЕНТАРЬ RUST ===
        const float cell = 64f;
        const float gap = 5f;
        float beltW = cell * InventorySystem.BeltSize + gap * (InventorySystem.BeltSize - 1);
        float beltX0 = (_w - beltW) * 0.5f;
        float beltY = _h - 84f;

        if (world.ShowInventory)
        {
            DrawRect(0f, 0f, _w, _h, new Vector4(0.04f, 0.05f, 0.06f, 0.66f));

            // Сетка инвентаря 4x6
            float invGridX = beltX0;
            float invGridH = 4f * cell + 3f * gap;
            float invGridY = beltY - 26f - invGridH;

            DrawTextShadow(invGridX, invGridY - 26f, "ИНВЕНТАРЬ", 16f, textWhite);

            for (int i = 0; i < InventorySystem.InventorySize; i++)
            {
                int col = i % 6;
                int row = i / 6;
                float sx = invGridX + col * (cell + gap);
                float sy = invGridY + row * (cell + gap);
                bool hovered = IsHovered(sx, sy, cell, cell, mouseUi);
                bool draggingThis = world.Inv.DragSource is { IsBelt: false, Index: var di } && di == i;

                DrawSlot(sx, sy, cell, draggingThis ? default : world.Inv.Inventory[i], null, hovered, false,
                    cellBg, cellHover, cellActive, cellBorder, textWhite, textDim, skyBlue);
                _slotRects.Add((sx, sy, cell, cell, false, i));
            }

            // Левая колонка: студийная сцена 3D-модели персонажа и кнопка команды
            float panelW = 196f;
            float panelX = MathF.Max(28f, invGridX - panelW - 24f);
            float panelY = invGridY;
            float panelH = invGridH + 4f;
            DrawPanel(panelX, panelY, panelW, panelH, new Vector4(0.06f, 0.08f, 0.11f, 0.90f), cellBorder);
            DrawGradRect(panelX + 1f, panelY + 1f, panelW - 2f, panelH * 0.58f,
                new Vector4(0.13f, 0.17f, 0.23f, 0.36f), new Vector4(0.05f, 0.07f, 0.09f, 0.06f));
            DrawRect(panelX, panelY, panelW, 2f, rustOrange);
            InventoryCharScreenRect = ((panelX + 2f) * _uiScale, (panelY + 4f) * _uiScale, (panelW - 4f) * _uiScale, (panelH - 8f) * _uiScale);

            bool teamHov = IsHovered(panelX, beltY + 30f, panelW, 32f, mouseUi);
            DrawPanel(panelX, beltY + 30f, panelW, 32f, teamHov ? cellHover : new Vector4(0.14f, 0.16f, 0.19f, 0.85f), cellBorder);
            float teamW = MeasureText("СОЗДАТЬ КОМАНДУ", 13.5f);
            DrawTextShadow(panelX + (panelW - teamW) * 0.5f, beltY + 38f, "СОЗДАТЬ КОМАНДУ", 13.5f, textWhite);

            // Правая колонка: КРАФТ
            float craftX = invGridX + beltW + 30f;
            float craftY = invGridY;
            float craftTile = 68f;
            DrawTextShadow(craftX, craftY - 26f, "КРАФТ", 16f, textWhite);

            int hoveredRecipe = -1;
            for (int i = 0; i < InventorySystem.CraftRecipes.Length; i++)
            {
                var r = InventorySystem.CraftRecipes[i];
                int col = i % 4;
                int row = i / 4;
                float rx = craftX + col * (craftTile + 6f);
                float ry = craftY + row * (craftTile + 6f);
                bool unlocked = world.Inv.IsUnlocked(r.Output);
                bool afford = world.Inv.CanAfford(r);
                bool hov = IsHovered(rx, ry, craftTile, craftTile, mouseUi);
                if (hov) hoveredRecipe = i;

                var tileBg = hov ? cellHover : (afford ? new Vector4(0.13f, 0.16f, 0.19f, 0.84f) : new Vector4(0.08f, 0.09f, 0.11f, 0.66f));
                DrawPanel(rx, ry, craftTile, craftTile, tileBg, hov ? amber : cellBorder);
                if (afford) DrawRect(rx + 1f, ry + 1f, craftTile - 2f, 2f, new Vector4(0.45f, 0.69f, 0.36f, 0.60f));
                else if (!unlocked) DrawRect(rx + 1f, ry + 1f, craftTile - 2f, 2f, new Vector4(0.88f, 0.68f, 0.30f, 0.45f));

                float tint = unlocked ? (afford ? 1f : 0.56f) : 0.36f;
                float iconAlpha = unlocked ? (afford ? 1f : 0.80f) : 0.62f;
                DrawItemIcon(r.Output, rx + 7f, ry + 6f, craftTile - 14f, iconAlpha, tint);

                if (!unlocked)
                    DrawRect(rx + craftTile - 9f, ry + 6f, 4f, 4f, amber);

                _craftRects.Add((rx, ry, craftTile, craftTile, i));
            }

            int craftRows = (InventorySystem.CraftRecipes.Length + 3) / 4;
            float belowCraftY = craftY + craftRows * (craftTile + 6f) + 10f;
            float infoW = 4 * craftTile + 3 * 6f;

            if (hoveredRecipe >= 0)
            {
                var r = InventorySystem.CraftRecipes[hoveredRecipe];
                bool unlocked = world.Inv.IsUnlocked(r.Output);
                bool afford = world.Inv.CanAfford(r);
                DrawPanel(craftX, belowCraftY, infoW, 56f, new Vector4(0.08f, 0.09f, 0.11f, 0.94f), cellBorder);
                DrawRect(craftX, belowCraftY, 3f, 56f, afford ? green : (unlocked ? red : amber));
                DrawTextShadow(craftX + 12f, belowCraftY + 7f, r.Name, 15.5f, textWhite);
                DrawTextShadow(craftX + 12f, belowCraftY + 29f, BuildCost(r), 14f, afford ? amber : red);
            }

            if (world.Inv.CraftQueue.Count > 0)
            {
                var head = world.Inv.CraftQueue[0];
                float qy = hoveredRecipe >= 0 ? belowCraftY + 64f : belowCraftY;
                float pct = 1f - Math.Clamp(head.Remaining / head.Recipe.CraftSeconds, 0f, 1f);
                DrawPanel(craftX, qy, infoW, 28f, new Vector4(0.08f, 0.09f, 0.11f, 0.90f), cellBorder);
                DrawRect(craftX + 2f, qy + 2f, MathF.Max(2f, (infoW - 4f) * pct), 24f, rustOrange);
                DrawTextShadow(craftX + 10f, qy + 5f, $"{head.Recipe.Name} · {head.Remaining:0.0}с", 14.5f, textWhite);
            }
        }
        else if (world.ShowResearch)
        {
            DrawResearchWorkbenchUi(world, mouseUi, cellBorder, rustOrange, textWhite, textDim, amber, green);
        }
        else if (world.ShowMap)
        {
            DrawWorldMap(world, cellBorder, rustOrange, skyBlue, textWhite, textDim, amber, green, red);
        }

        // Пояс (6 слотов)
        for (int i = 0; i < InventorySystem.BeltSize; i++)
        {
            float sx = beltX0 + i * (cell + gap);
            bool active = i == world.Inv.ActiveBeltSlot;
            bool hov = world.ShowInventory && IsHovered(sx, beltY, cell, cell, mouseUi);
            bool draggingThis = world.Inv.DragSource is { IsBelt: true, Index: var di } && di == i;

            DrawSlot(sx, beltY, cell, draggingThis ? default : world.Inv.Belt[i], null, hov, active,
                cellBg, cellHover, cellActive, cellBorder, textWhite, textDim, skyBlue);
            if (world.ShowInventory)
                _slotRects.Add((sx, beltY, cell, cell, true, i));
        }

        // Короткое уведомление снизу справа над шкалами (с плавным затуханием)
        if (!string.IsNullOrEmpty(world.ToastMessage) && world.ToastTimer > 0f)
        {
            float fade = Math.Clamp(world.ToastTimer / 0.45f, 0f, 1f);
            float tw = MeasureText(world.ToastMessage, 15f);
            float boxW = tw + 26f;
            float tx = _w - boxW - 16f;
            float ty = _h - 124f;
            DrawPanel(tx, ty, boxW, 28f, new Vector4(0.07f, 0.09f, 0.11f, 0.80f * fade), new Vector4(1f, 1f, 1f, 0.10f * fade));
            DrawRect(tx, ty, 3f, 28f, new Vector4(rustOrange.X, rustOrange.Y, rustOrange.Z, fade));
            DrawTextShadow(tx + 13f, ty + 5f, world.ToastMessage, 15f, new Vector4(textWhite.X, textWhite.Y, textWhite.Z, fade));
        }

        // Индикатор воды и ветра над шкалами
        if (!world.UiOpen && !world.ShowMap && world.InWater)
        {
            float waterY = (world.ToastTimer > 0f && !string.IsNullOrEmpty(world.ToastMessage)) ? _h - 156f : _h - 124f;
            DrawPanel(_w - 214f, waterY, 198f, 24f, new Vector4(0.06f, 0.16f, 0.24f, 0.86f), new Vector4(0.32f, 0.72f, 0.96f, 0.35f));
            DrawRect(_w - 214f, waterY, 3f, 24f, skyBlue);
            DrawTextShadow(_w - 203f, waterY + 4f, "В воде · Пробел — всплыть", 13f, textWhite);
        }

        // Шкалы выживания (правый нижний угол)
        DrawVitalsPanel(_w - 214f, _h - 90f, world);

        OverlayStartVertex = _verts.Count;

        // Перетаскиваемый предмет под курсором (рисуется поверх 3D-превью)
        if (world.ShowInventory && world.Inv.DragSource is { } drag)
        {
            var draggedSlot = drag.IsBelt ? world.Inv.Belt[drag.Index] : world.Inv.Inventory[drag.Index];
            if (!draggedSlot.IsEmpty)
                DrawItemIcon(draggedSlot.Item, mouseUi.X - 24f, mouseUi.Y - 24f, 48f, 0.95f);
        }
    }

    private void DrawResearchWorkbenchUi(
        WorldState world, Vector2 mouseUi, Vector4 border, Vector4 rustOrange, Vector4 textWhite, Vector4 textDim, Vector4 amber, Vector4 green)
    {
        DrawRect(0f, 0f, _w, _h, new Vector4(0.04f, 0.05f, 0.06f, 0.70f));

        float pw = 620f;
        float rowH = 62f;
        float ph = 112f + InventorySystem.ResearchTree.Length * (rowH + 8f);
        float px = (_w - pw) * 0.5f;
        float py = MathF.Max(32f, (_h - 110f - ph) * 0.5f);

        DrawPanel(px, py, pw, ph, new Vector4(0.08f, 0.09f, 0.11f, 0.95f), new Vector4(1f, 1f, 1f, 0.12f));
        DrawRect(px, py, pw, 3f, rustOrange);

        // Заголовок + счётчик металлолома + кнопка закрыть
        DrawItemIcon(ItemId.ResearchBench, px + 14f, py + 12f, 34f, 1f);
        DrawTextShadow(px + 56f, py + 18f, "ВЕРСТАК", 18f, textWhite);

        float closeX = px + pw - 42f;
        float closeY = py + 14f;
        string scrapStr = $"{world.Inv.ScrapCount}";
        float scrapW = MeasureText(scrapStr, 15.5f);
        float badgeX = closeX - scrapW - 44f;
        DrawItemIcon(ItemId.Scrap, badgeX, py + 16f, 22f, 1f);
        DrawTextShadow(badgeX + 27f, py + 18f, scrapStr, 15.5f, amber);

        bool closeHov = IsHovered(closeX, closeY, 28f, 28f, mouseUi);
        DrawPanel(closeX, closeY, 28f, 28f, closeHov ? new Vector4(0.72f, 0.24f, 0.22f, 0.90f) : new Vector4(0.14f, 0.15f, 0.18f, 0.90f), border);
        float xw = MeasureText("X", 14.5f);
        DrawTextShadow(closeX + (28f - xw) * 0.5f, closeY + 5f, "X", 14.5f, textWhite);
        _researchCloseRect = (closeX, closeY, 28f, 28f);

        float listY = py + 62f;
        for (int i = 0; i < InventorySystem.ResearchTree.Length; i++)
        {
            var entry = InventorySystem.ResearchTree[i];
            float ry = listY + i * (rowH + 8f);
            float rx = px + 16f;
            float rw = pw - 32f;

            bool unlocked = world.Inv.IsUnlocked(entry.Target);
            bool afford = !unlocked && world.Inv.ScrapCount >= entry.ScrapCost;

            DrawPanel(rx, ry, rw, rowH, new Vector4(0.11f, 0.12f, 0.15f, 0.90f), border);
            DrawItemIcon(entry.Target, rx + 10f, ry + 8f, 46f, unlocked ? 1f : (afford ? 0.96f : 0.65f), unlocked || afford ? 1f : 0.72f);

            DrawTextShadow(rx + 68f, ry + 10f, entry.Name, 16f, textWhite);
            DrawTextShadow(rx + 68f, ry + 33f, entry.Hint, 13.5f, textDim);

            // Кнопка открытия справа и стоимость в ломе
            float btnW = 114f;
            float btnH = 36f;
            float btnX = rx + rw - btnW - 12f;
            float btnY = ry + (rowH - btnH) * 0.5f;
            bool btnHov = IsHovered(btnX, btnY, btnW, btnH, mouseUi);

            if (unlocked)
            {
                DrawPanel(btnX, btnY, btnW, btnH, new Vector4(0.16f, 0.28f, 0.17f, 0.84f), new Vector4(0.45f, 0.69f, 0.36f, 0.48f));
                string lbl = "Открыто";
                float lw = MeasureText(lbl, 14f);
                DrawTextShadow(btnX + (btnW - lw) * 0.5f, btnY + 9f, lbl, 14f, green);
            }
            else
            {
                string costStr = $"{entry.ScrapCost}";
                float cw = MeasureText(costStr, 14.5f);
                float costX = btnX - cw - 36f;
                DrawItemIcon(ItemId.Scrap, costX, btnY + 8f, 20f, afford ? 0.96f : 0.55f);
                DrawTextShadow(costX + 24f, btnY + 9f, costStr, 14.5f, afford ? amber : textDim);

                var btnBg = afford
                    ? (btnHov ? new Vector4(0.90f, 0.50f, 0.24f, 0.98f) : rustOrange)
                    : new Vector4(0.14f, 0.16f, 0.19f, 0.85f);
                DrawPanel(btnX, btnY, btnW, btnH, btnBg, afford ? new Vector4(1f, 0.86f, 0.68f, 0.38f) : border);
                string lbl = "Открыть";
                float lw = MeasureText(lbl, 14f);
                DrawTextShadow(btnX + (btnW - lw) * 0.5f, btnY + 9f, lbl, 14f, afford ? textWhite : textDim);
                _researchRects.Add((btnX, btnY, btnW, btnH, i));
            }
        }

        string footer = "[E] / [ESC] — закрыть";
        float fw = MeasureText(footer, 13f);
        DrawTextShadow(px + (pw - fw) * 0.5f, py + ph - 28f, footer, 13f, textDim);
    }

    private void DrawWorldMap(
        WorldState world, Vector4 border, Vector4 rustOrange, Vector4 skyBlue, Vector4 textWhite, Vector4 textDim, Vector4 amber, Vector4 green, Vector4 red)
    {
        DrawRect(0f, 0f, _w, _h, new Vector4(0.03f, 0.04f, 0.06f, 0.58f));

        float mapSize = Math.Clamp(MathF.Min(_w * 0.62f, _h - 164f), 340f, 620f);
        float panelW = mapSize + 24f;
        float panelH = mapSize + 74f;
        float px = (_w - panelW) * 0.5f;
        float py = MathF.Max(16f, (_h - 96f - panelH) * 0.5f);
        float mapX = px + 12f;
        float mapY = py + 42f;

        DrawPanel(px, py, panelW, panelH, new Vector4(0.08f, 0.10f, 0.13f, 0.94f), new Vector4(1f, 1f, 1f, 0.16f));
        DrawRect(px, py, panelW, 3f, rustOrange);
        DrawTextShadow(px + 14f, py + 11f, "КАРТА АРХИПЕЛАГА", 17f, textWhite);

        // Виджет ветра (направление стрелки и скорость)
        float windSpeedMs = world.WindStrength * 12f;
        string windLabel = $"Ветер {windSpeedMs:0.0} м/с";
        float windLw = MeasureText(windLabel, 13.5f);
        float badgeX = px + panelW - windLw - 44f;
        float badgeY = py + 9f;
        DrawPanel(badgeX, badgeY, 22f, 22f, new Vector4(0.11f, 0.15f, 0.20f, 0.92f), border);
        Vector2 wFwd = world.WindDir.LengthSquared() > 0.0001f ? Vector2.Normalize(world.WindDir) : new Vector2(1f, 0f);
        Vector2 wRight = new(-wFwd.Y, wFwd.X);
        Vector2 wc = new(badgeX + 11f, badgeY + 11f);
        DrawTri(wc + wFwd * 7.5f, wc - wFwd * 5.5f + wRight * 4.5f, wc - wFwd * 5.5f - wRight * 4.5f, skyBlue);
        DrawTextShadow(badgeX + 28f, py + 12f, windLabel, 13.5f, skyBlue);

        const float worldSpan = 515f;
        if (_mapTerrainCache == null || _cachedMapTopoVersion != world.TopologyVersion)
        {
            _mapTerrainCache = new Vector4[MapGridRes * MapGridRes];
            for (int gz = 0; gz < MapGridRes; gz++)
            {
                float wz = -worldSpan + (gz + 0.5f) / MapGridRes * (2f * worldSpan);
                for (int gx = 0; gx < MapGridRes; gx++)
                {
                    float wx = -worldSpan + (gx + 0.5f) / MapGridRes * (2f * worldSpan);
                    float h = world.GetTerrainHeight(wx, wz);
                    Vector4 col;
                    if (h < -1.8f)
                    {
                        float d = Math.Clamp((h + 4.6f) / 2.8f, 0f, 1f);
                        col = Vector4.Lerp(new Vector4(0.05f, 0.11f, 0.19f, 1f), new Vector4(0.08f, 0.20f, 0.31f, 1f), d);
                    }
                    else if (h < 0.10f)
                    {
                        float d = Math.Clamp((h + 1.8f) / 1.9f, 0f, 1f);
                        col = Vector4.Lerp(new Vector4(0.11f, 0.33f, 0.42f, 1f), new Vector4(0.19f, 0.48f, 0.53f, 1f), d);
                    }
                    else if (h < 1.45f)
                    {
                        float d = Math.Clamp((h - 0.10f) / 1.35f, 0f, 1f);
                        col = Vector4.Lerp(new Vector4(0.68f, 0.60f, 0.43f, 1f), new Vector4(0.46f, 0.53f, 0.32f, 1f), d);
                    }
                    else if (h < 9.5f)
                    {
                        float d = Math.Clamp((h - 1.45f) / 8.05f, 0f, 1f);
                        col = Vector4.Lerp(new Vector4(0.24f, 0.45f, 0.22f, 1f), new Vector4(0.19f, 0.35f, 0.19f, 1f), d);
                    }
                    else if (h < 17.5f)
                    {
                        float d = Math.Clamp((h - 9.5f) / 8.0f, 0f, 1f);
                        col = Vector4.Lerp(new Vector4(0.35f, 0.37f, 0.34f, 1f), new Vector4(0.49f, 0.50f, 0.49f, 1f), d);
                    }
                    else
                    {
                        float d = Math.Clamp((h - 17.5f) / 9.0f, 0f, 1f);
                        col = Vector4.Lerp(new Vector4(0.54f, 0.56f, 0.58f, 1f), new Vector4(0.74f, 0.77f, 0.80f, 1f), d);
                    }

                    if (h >= 0.1f)
                    {
                        float contour = ((int)MathF.Floor(h * 0.4f) & 1) == 0 ? 1.03f : 0.96f;
                        col = new Vector4(MathF.Min(1f, col.X * contour), MathF.Min(1f, col.Y * contour), MathF.Min(1f, col.Z * contour), 1f);
                    }

                    _mapTerrainCache[gz * MapGridRes + gx] = col;
                }
            }
            _cachedMapTopoVersion = world.TopologyVersion;
        }

        float cellPx = mapSize / MapGridRes;
        for (int gz = 0; gz < MapGridRes; gz++)
        {
            float sy = mapY + gz * cellPx;
            for (int gx = 0; gx < MapGridRes; gx++)
            {
                float sx = mapX + gx * cellPx;
                DrawRect(sx, sy, cellPx + 0.5f, cellPx + 0.5f, _mapTerrainCache[gz * MapGridRes + gx]);
            }
        }

        // Тактическая сетка (A..F, 1..6)
        const int gridDivs = 6;
        var gridCol = new Vector4(1f, 1f, 1f, 0.09f);
        for (int i = 0; i <= gridDivs; i++)
        {
            float offset = (i / (float)gridDivs) * mapSize;
            DrawRect(mapX + offset, mapY, 1f, mapSize, gridCol);
            DrawRect(mapX, mapY + offset, mapSize, 1f, gridCol);
            if (i < gridDivs)
            {
                float cellMid = ((i + 0.5f) / gridDivs) * mapSize;
                string colLbl = ((char)('A' + i)).ToString();
                string rowLbl = (i + 1).ToString();
                DrawTextShadow(mapX + cellMid - 4f, mapY + 3f, colLbl, 11.5f, new Vector4(textDim.X, textDim.Y, textDim.Z, 0.78f));
                DrawTextShadow(mapX + 4f, mapY + cellMid - 7f, rowLbl, 11.5f, new Vector4(textDim.X, textDim.Y, textDim.Z, 0.78f));
            }
        }

        Vector2 ToMap(float wx, float wz) => new(
            mapX + Math.Clamp((wx + worldSpan) / (2f * worldSpan), 0f, 1f) * mapSize,
            mapY + Math.Clamp((wz + worldSpan) / (2f * worldSpan), 0f, 1f) * mapSize);

        // Мосты между главным островом и внешними островами
        var bridgeCol = new Vector4(0.62f, 0.44f, 0.25f, 0.96f);
        foreach (var isl in world.Islands)
        {
            float cosA = MathF.Cos(isl.Angle);
            float sinA = MathF.Sin(isl.Angle);
            var pStart = ToMap(cosA * WorldState.BridgeStartR, sinA * WorldState.BridgeStartR);
            var pEnd = ToMap(cosA * WorldState.BridgeEndR, sinA * WorldState.BridgeEndR);
            DrawSegment(pStart, pEnd, 4f, bridgeCol);
        }

        // Ящики снабжения (ещё не разлутанные)
        foreach (var c in world.Crates)
        {
            if (c.Looted) continue;
            var cp = ToMap(c.Position.X, c.Position.Z);
            DrawRect(cp.X - 2.5f, cp.Y - 2.5f, 5f, 5f, new Vector4(0f, 0f, 0f, 0.65f));
            DrawRect(cp.X - 1.75f, cp.Y - 1.75f, 3.5f, 3.5f, amber);
        }

        // Постройки и турели игрока
        foreach (var s in world.Structures)
        {
            if (s.OwnerId != 0) continue;
            var sp = ToMap(s.Position.X, s.Position.Z);
            var sCol = s.Kind == BuildKind.Turret ? skyBlue : new Vector4(0.45f, 0.82f, 1f, 0.85f);
            DrawRect(sp.X - 1.75f, sp.Y - 1.75f, 3.5f, 3.5f, sCol);
        }

        // Центральный алтарь и ориентиры главного острова
        var altarPt = ToMap(0f, 0f);
        DrawRect(altarPt.X - 4.5f, altarPt.Y - 4.5f, 9f, 9f, new Vector4(0f, 0f, 0f, 0.72f));
        DrawRect(altarPt.X - 3f, altarPt.Y - 3f, 6f, 6f, amber);
        DrawTextShadow(altarPt.X + 7f, altarPt.Y - 7f, "Алтарь", 12f, amber);

        var ridgePt = ToMap(86f, -72f);
        DrawTextShadow(ridgePt.X - 18f, ridgePt.Y - 7f, "Хребет", 11.5f, new Vector4(0.86f, 0.89f, 0.94f, 0.85f));
        var lagoonPt = ToMap(-94f, 88f);
        DrawTextShadow(lagoonPt.X - 18f, lagoonPt.Y - 6f, "Лагуна", 11.5f, new Vector4(0.55f, 0.84f, 0.94f, 0.85f));

        // Внешние острова и их владельцы
        foreach (var isl in world.Islands)
        {
            var ip = ToMap(isl.Center.X, isl.Center.Z);
            if (isl.OwnerId == 0)
            {
                DrawRect(ip.X - 5f, ip.Y - 5f, 10f, 10f, new Vector4(0f, 0f, 0f, 0.78f));
                DrawRect(ip.X - 3.5f, ip.Y - 3.5f, 7f, 7f, red);
                DrawTextShadow(ip.X + 7f, ip.Y - 7f, "База", 12f, new Vector4(1f, 0.56f, 0.52f, 0.98f));
            }
            else if (isl.OwnerId == 1)
            {
                DrawRect(ip.X - 4.5f, ip.Y - 4.5f, 9f, 9f, new Vector4(0f, 0f, 0f, 0.78f));
                DrawRect(ip.X - 3f, ip.Y - 3f, 6f, 6f, rustOrange);
                DrawTextShadow(ip.X + 7f, ip.Y - 7f, "Враг", 12f, rustOrange);
            }
            else
            {
                DrawRect(ip.X - 3f, ip.Y - 3f, 6f, 6f, new Vector4(0f, 0f, 0f, 0.65f));
                DrawRect(ip.X - 2f, ip.Y - 2f, 4f, 4f, new Vector4(0.82f, 0.86f, 0.90f, 0.78f));
            }
        }

        // Маркер игрока со стрелкой направления взгляда
        var pp = ToMap(world.PlayerPos.X, world.PlayerPos.Z);
        Vector3 fwd3 = world.LookDirection3D;
        Vector2 pFwd = new(fwd3.X, fwd3.Z);
        pFwd = pFwd.LengthSquared() > 0.0001f ? Vector2.Normalize(pFwd) : new Vector2(0f, -1f);
        Vector2 pRight = new(-pFwd.Y, pFwd.X);

        DrawTri(pp + pFwd * 10.5f, pp - pFwd * 6.5f + pRight * 7f, pp - pFwd * 6.5f - pRight * 7f, new Vector4(0f, 0f, 0f, 0.88f));
        DrawTri(pp + pFwd * 8.5f, pp - pFwd * 5f + pRight * 5.2f, pp - pFwd * 5f - pRight * 5.2f, green);

        DrawBorder(mapX, mapY, mapSize, mapSize, new Vector4(1f, 1f, 1f, 0.16f), 1f);

        // Нижняя строка координат и легенды
        float footY = mapY + mapSize + 8f;
        string coords = $"X: {(int)world.PlayerPos.X}  Z: {(int)world.PlayerPos.Z}   ·   [G] отпустить — закрыть";
        DrawTextShadow(mapX, footY, coords, 13f, textDim);

        float legX = mapX + mapSize - 170f;
        DrawRect(legX, footY + 4f, 7f, 7f, red);
        DrawTextShadow(legX + 11f, footY, "База", 12.5f, textDim);
        DrawRect(legX + 54f, footY + 4f, 7f, 7f, rustOrange);
        DrawTextShadow(legX + 65f, footY, "Враг", 12.5f, textDim);
        DrawRect(legX + 108f, footY + 4f, 7f, 7f, amber);
        DrawTextShadow(legX + 119f, footY, "Ящик", 12.5f, textDim);
    }

    private void DrawSegment(Vector2 a, Vector2 b, float thickness, Vector4 col)
    {
        if (_verts.Count + 6 > MaxVertices) return;
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 0.001f) return;
        Vector2 n = new Vector2(-d.Y, d.X) * (thickness * 0.5f / len);
        Vector2 p0 = a + n;
        Vector2 p1 = a - n;
        Vector2 p2 = b - n;
        Vector2 p3 = b + n;
        DrawTri(p0, p1, p2, col);
        DrawTri(p0, p2, p3, col);
    }

    private void DrawCompass(WorldState world, Vector4 textWhite, Vector4 textDim, Vector4 accent)
    {
        float compW = 360f;
        float cx = _w * 0.5f;
        float x0 = cx - compW * 0.5f;
        float y0 = 14f;

        DrawGradRect(x0, y0, compW * 0.5f, 24f, new Vector4(0.06f, 0.08f, 0.10f, 0.0f), new Vector4(0.06f, 0.08f, 0.10f, 0.58f));
        DrawGradRect(cx, y0, compW * 0.5f, 24f, new Vector4(0.06f, 0.08f, 0.10f, 0.58f), new Vector4(0.06f, 0.08f, 0.10f, 0.0f));
        DrawTri(new(cx, y0 + 24f), new(cx - 4f, y0 + 29f), new(cx + 4f, y0 + 29f), accent);

        Vector3 fwd = world.LookDirection3D;
        float camDeg = MathF.Atan2(fwd.X, -fwd.Z) * (180f / MathF.PI);
        if (camDeg < 0f) camDeg += 360f;

        const float fovSpan = 130f;
        for (int deg = 0; deg < 360; deg += 15)
        {
            float delta = ((deg - camDeg + 540f) % 360f) - 180f;
            if (MathF.Abs(delta) > fovSpan * 0.5f) continue;

            float sx = cx + (delta / (fovSpan * 0.5f)) * (compW * 0.46f);
            float edgeAlpha = 1f - MathF.Pow(MathF.Abs(delta) / (fovSpan * 0.5f), 2f);

            string? label = deg switch
            {
                0 => "N",
                45 => "NE",
                90 => "E",
                135 => "SE",
                180 => "S",
                225 => "SW",
                270 => "W",
                315 => "NW",
                _ => null
            };

            if (label != null)
            {
                bool cardinal = deg % 90 == 0;
                float fontSz = cardinal ? 15.5f : 13f;
                float lw = MeasureText(label, fontSz);
                var col = cardinal ? textWhite : textDim;
                col.W *= edgeAlpha;
                DrawTextShadow(sx - lw * 0.5f, y0 + (cardinal ? 2f : 4f), label, fontSz, col);
            }
            else
            {
                DrawRect(sx - 0.5f, y0 + 14f, 1.2f, 6f, new Vector4(0.8f, 0.84f, 0.90f, 0.42f * edgeAlpha));
            }
        }

        // Маркер захваченного острова на компасе
        if (world.PlayerHomeIslandId >= 0 && world.PlayerHomeIslandId < world.Islands.Count)
        {
            var home = world.Islands[world.PlayerHomeIslandId];
            float toHomeDeg = MathF.Atan2(home.Center.X - world.PlayerPos.X, -(home.Center.Z - world.PlayerPos.Z)) * (180f / MathF.PI);
            if (toHomeDeg < 0f) toHomeDeg += 360f;
            float delta = ((toHomeDeg - camDeg + 540f) % 360f) - 180f;
            if (MathF.Abs(delta) <= fovSpan * 0.48f)
            {
                float sx = cx + (delta / (fovSpan * 0.5f)) * (compW * 0.46f);
                DrawRect(sx - 3f, y0 + 18f, 6f, 6f, new Vector4(0.92f, 0.24f, 0.22f, 0.95f));
            }
        }
    }

    private void DrawContextPrompt(float cx, float y, string hint, Vector4 rustOrange, Vector4 textWhite, Vector4 red)
    {
        if (hint.StartsWith("[E] ", StringComparison.Ordinal))
        {
            string action = hint[4..];
            float aw = MeasureText(action, 15f);
            float keyW = 26f;
            float totalW = keyW + 10f + aw + 16f;
            float x0 = cx - totalW * 0.5f;

            DrawPanel(x0, y, totalW, 30f, new Vector4(0.07f, 0.09f, 0.11f, 0.84f), new Vector4(1f, 1f, 1f, 0.14f));
            DrawPanel(x0 + 4f, y + 4f, keyW, 22f, new Vector4(0.84f, 0.39f, 0.14f, 0.95f), new Vector4(1f, 0.82f, 0.60f, 0.45f));
            float ew = MeasureText("E", 14f);
            DrawTextShadow(x0 + 4f + (keyW - ew) * 0.5f, y + 6f, "E", 14f, textWhite);
            DrawTextShadow(x0 + keyW + 12f, y + 5.5f, action, 15f, textWhite);
        }
        else
        {
            float hw = MeasureText(hint, 14.5f);
            float boxW = hw + 24f;
            float x0 = cx - boxW * 0.5f;
            bool isBlocked = hint.Contains("Нужен") || hint.Contains("Чужая") || hint.Contains("уже") || hint.Contains("Нет");
            DrawPanel(x0, y, boxW, 28f, new Vector4(0.07f, 0.09f, 0.11f, 0.82f), new Vector4(1f, 1f, 1f, 0.12f));
            DrawRect(x0, y, 3f, 28f, isBlocked ? red : rustOrange);
            DrawTextShadow(x0 + 12f, y + 5f, hint, 14.5f, textWhite);
        }
    }

    private void DrawVitalsPanel(float x, float y, WorldState world)
    {
        const float w = 198f;
        const float barH = 22f;
        const float gap = 5f;
        DrawVitalBar(x, y, w, barH, world.Health / 100f, $"{(int)world.Health}", new Vector4(0.42f, 0.66f, 0.34f, 0.94f), 0);
        DrawVitalBar(x, y + barH + gap, w, barH, world.Hydration / 250f, $"{(int)world.Hydration}", new Vector4(0.26f, 0.56f, 0.78f, 0.94f), 1);
        DrawVitalBar(x, y + (barH + gap) * 2f, w, barH, world.Calories / 500f, $"{(int)world.Calories}", new Vector4(0.80f, 0.50f, 0.22f, 0.94f), 2);
    }

    private void DrawVitalBar(float x, float y, float w, float h, float pct, string val, Vector4 fillCol, int iconKind)
    {
        DrawPanel(x, y, w, h, new Vector4(0.08f, 0.10f, 0.12f, 0.82f), new Vector4(1f, 1f, 1f, 0.10f));
        float fillW = MathF.Max(2f, (w - 28f) * Math.Clamp(pct, 0f, 1f));
        DrawRect(x + 25f, y + 2f, fillW, h - 4f, fillCol);
        DrawRect(x + 25f, y + 2f, fillW, 3f, new Vector4(1f, 1f, 1f, 0.18f));

        var iconCol = new Vector4(0.92f, 0.94f, 0.96f, 0.90f);
        if (iconKind == 0)
        {
            DrawRect(x + 8f, y + 10f, 10f, 2.5f, iconCol);
            DrawRect(x + 11.75f, y + 6f, 2.5f, 10f, iconCol);
        }
        else if (iconKind == 1)
        {
            DrawTri(new(x + 13f, y + 5f), new(x + 8.5f, y + 14f), new(x + 17.5f, y + 14f), iconCol);
            DrawRect(x + 9.5f, y + 13.5f, 7f, 3.5f, iconCol);
        }
        else
        {
            DrawRect(x + 9f, y + 6f, 2f, 10f, iconCol);
            DrawRect(x + 14f, y + 6f, 2.5f, 10f, iconCol);
        }

        DrawTextShadow(x + 33f, y + 2.5f, val, 15f, new Vector4(0.96f, 0.97f, 0.99f, 0.96f));
    }

    private static string BuildCost(CraftRecipe r)
    {
        var p = new List<string>(3);
        if (r.WoodCost > 0) p.Add($"{r.WoodCost} дер.");
        if (r.StoneCost > 0) p.Add($"{r.StoneCost} кам.");
        if (r.CrystalCost > 0) p.Add($"{r.CrystalCost} крист.");
        return string.Join(" + ", p);
    }

    private static bool IsHovered(float x, float y, float w, float h, Vector2 m)
        => m.X >= x && m.X <= x + w && m.Y >= y && m.Y <= y + h;

    private void DrawSlot(
        float x, float y, float size, ItemSlot slot, string? hotkey, bool hovered, bool active,
        Vector4 bg, Vector4 hoverBg, Vector4 activeBg, Vector4 border, Vector4 textWhite, Vector4 textDim, Vector4 activeAccent)
    {
        var boxBg = active ? activeBg : (hovered ? hoverBg : bg);
        DrawPanel(x, y, size, size, boxBg, hovered ? textDim : border);
        if (active)
        {
            DrawRect(x, y, size, 2.5f, activeAccent);
            DrawRect(x, y, 2.5f, size, activeAccent);
        }

        if (!string.IsNullOrEmpty(hotkey))
            DrawTextShadow(x + 5f, y + 4f, hotkey, 13f, textDim);

        if (slot.IsEmpty) return;

        DrawItemIcon(slot.Item, x + 6f, y + 5f, size - 12f, 1f);

        var def = InventorySystem.ItemDefs[slot.Item];
        if (!def.IsTool && slot.Count > 0)
        {
            string cnt = $"x{slot.Count}";
            float cw = MeasureText(cnt, 14f);
            DrawTextShadow(x + size - cw - 5f, y + size - 19f, cnt, 14f, textWhite);
        }
    }

    private void DrawItemIcon(ItemId item, float x, float y, float s, float alpha, float tint = 1f)
    {
        if (item == ItemId.None) return;
        int atlasIdx = (int)item - 1;
        if (atlasIdx is < 0 or >= 16) return;

        int col = atlasIdx % 4;
        int row = atlasIdx / 4;
        const float pad = 0.0025f;
        float u0 = col * 0.25f + pad;
        float u1 = (col + 1) * 0.25f - pad;
        float v0 = row * 0.25f + pad;
        float v1 = (row + 1) * 0.25f - pad;

        DrawTexturedQuad(
            x, y, s, s,
            new Vector2(u0 + 2f, v0),
            new Vector2(u1 + 2f, v1),
            new Vector4(tint, tint, tint, alpha));
    }

    private void DrawPanel(float x, float y, float w, float h, Vector4 bg, Vector4 border)
    {
        DrawRect(x + 2f, y + 3f, w, h, new Vector4(0f, 0f, 0f, bg.W * 0.42f));
        DrawRect(x, y, w, h, bg);
        DrawRect(x, y, w, 1f, new Vector4(1f, 1f, 1f, MathF.Max(border.W, 0.10f)));
        DrawBorder(x, y, w, h, border, 1f);
    }

    private void DrawGradRect(float x, float y, float w, float h, Vector4 leftCol, Vector4 rightCol)
    {
        if (_verts.Count + 6 > MaxVertices) return;
        float x0 = (x / _w) * 2f - 1f;
        float x1 = ((x + w) / _w) * 2f - 1f;
        float y0 = 1f - (y / _h) * 2f;
        float y1 = 1f - ((y + h) / _h) * 2f;

        _verts.Add(new UiVertex(new Vector2(x0, y0), _font.WhiteUv, leftCol));
        _verts.Add(new UiVertex(new Vector2(x0, y1), _font.WhiteUv, leftCol));
        _verts.Add(new UiVertex(new Vector2(x1, y1), _font.WhiteUv, rightCol));
        _verts.Add(new UiVertex(new Vector2(x0, y0), _font.WhiteUv, leftCol));
        _verts.Add(new UiVertex(new Vector2(x1, y1), _font.WhiteUv, rightCol));
        _verts.Add(new UiVertex(new Vector2(x1, y0), _font.WhiteUv, rightCol));
    }

    private void DrawBorder(float x, float y, float w, float h, Vector4 border, float t = 1f)
    {
        DrawRect(x, y, w, t, border);
        DrawRect(x, y + h - t, w, t, border);
        DrawRect(x, y, t, h, border);
        DrawRect(x + w - t, y, t, h, border);
    }

    private void DrawRect(float x, float y, float w, float h, Vector4 col)
        => DrawTexturedQuad(x, y, w, h, _font.WhiteUv, _font.WhiteUv, col);

    private void DrawTri(Vector2 p0, Vector2 p1, Vector2 p2, Vector4 col)
    {
        if (_verts.Count + 3 > MaxVertices) return;
        Vector2 ToNdc(Vector2 p) => new((p.X / _w) * 2f - 1f, 1f - (p.Y / _h) * 2f);
        _verts.Add(new UiVertex(ToNdc(p0), _font.WhiteUv, col));
        _verts.Add(new UiVertex(ToNdc(p1), _font.WhiteUv, col));
        _verts.Add(new UiVertex(ToNdc(p2), _font.WhiteUv, col));
    }

    private void DrawTexturedQuad(float x, float y, float w, float h, Vector2 uvMin, Vector2 uvMax, Vector4 col)
    {
        if (_verts.Count + 6 > MaxVertices) return;

        float x0 = (x / _w) * 2f - 1f;
        float x1 = ((x + w) / _w) * 2f - 1f;
        float y0 = 1f - (y / _h) * 2f;
        float y1 = 1f - ((y + h) / _h) * 2f;

        _verts.Add(new UiVertex(new Vector2(x0, y0), new Vector2(uvMin.X, uvMin.Y), col));
        _verts.Add(new UiVertex(new Vector2(x0, y1), new Vector2(uvMin.X, uvMax.Y), col));
        _verts.Add(new UiVertex(new Vector2(x1, y1), new Vector2(uvMax.X, uvMax.Y), col));
        _verts.Add(new UiVertex(new Vector2(x0, y0), new Vector2(uvMin.X, uvMin.Y), col));
        _verts.Add(new UiVertex(new Vector2(x1, y1), new Vector2(uvMax.X, uvMax.Y), col));
        _verts.Add(new UiVertex(new Vector2(x1, y0), new Vector2(uvMax.X, uvMin.Y), col));
    }

    private float MeasureText(string text, float fontSizePx)
    {
        float scale = fontSizePx / VulkanFontAtlas.BaseFontSizePx;
        float w = 0f;
        foreach (char c in text)
        {
            if (_font.Glyphs.TryGetValue(c, out var g)) w += g.Advance * scale;
            else w += fontSizePx * 0.45f;
        }
        return w;
    }

    private void DrawTextShadow(float x, float y, string text, float fontSizePx, Vector4 col)
    {
        DrawText(x + 1f, y + 1f, text, fontSizePx, new Vector4(0f, 0f, 0f, col.W * 0.52f));
        DrawText(x, y, text, fontSizePx, col);
    }

    private void DrawText(float x, float y, string text, float fontSizePx, Vector4 col)
    {
        float scale = fontSizePx / VulkanFontAtlas.BaseFontSizePx;
        float cursor = x;
        float py = MathF.Round((y - 2f * scale) * _uiScale) / _uiScale;
        foreach (char c in text)
        {
            if (_font.Glyphs.TryGetValue(c, out var g))
            {
                if (c != ' ')
                {
                    float px = MathF.Round((cursor - 4f * scale) * _uiScale) / _uiScale;
                    DrawTexturedQuad(px, py, g.Width * scale, g.Height * scale, g.UvMin, g.UvMax, col);
                }
                cursor += g.Advance * scale;
            }
            else cursor += fontSizePx * 0.45f;
        }
    }
}
