using System.Numerics;

namespace IslandsGame.Core;

public sealed class WorldState
{
    public const float CenterRadius = 215f;
    public const float OuterOrbitRadius = 395f;
    public const float OuterIslandRadius = 62f;
    public const float BridgeStartR = 196f;
    public const float BridgeEndR = 342f;
    public const float BridgeHalfWidth = 2.25f;
    public const float EyeHeight = 1.68f;

    public static readonly BuildBlueprint[] Blueprints =
    [
        new(BuildKind.Foundation, "Фундамент", 15),
        new(BuildKind.Wall, "Стена", 10),
        new(BuildKind.Doorway, "Дверной проём", 10),
        new(BuildKind.Ceiling, "Потолок", 15),
        new(BuildKind.Stairs, "Лестница", 15),
    ];

    public int IslandCount { get; private set; } = 6;
    public int TopologyVersion { get; private set; } = 1;
    public List<Island> Islands { get; } = [];
    public List<TreeProp> Trees { get; } = [];
    public List<RockProp> SceneryRocks { get; } = [];
    public List<OreNode> OreNodes { get; } = [];
    public List<PlacedStructure> Structures { get; } = [];
    public List<BotAgent> Bots { get; } = [];
    public List<Projectile> Projectiles { get; } = [];
    public List<LootBag> LootBags { get; } = [];
    public List<LootCrate> Crates { get; } = [];
    public List<ExplosiveCharge> Bombs { get; } = [];
    public List<WorldParticle> Particles { get; } = [];

    private readonly Random _fxRng = new(1337);
    private float _waterSplashCooldown;
    private float _emberCooldown;
    private bool _wasInWater;

    public InventorySystem Inv { get; } = new();

    // Территория игрока: -1 пока не построен первый фундамент на свободном острове
    public int PlayerHomeIslandId { get; private set; } = -1;

    // UI и стройка
    public bool ShowInventory;
    public bool ShowResearch;
    public bool ShowMap;
    public bool UiOpen => ShowInventory || ShowResearch;
    public int SelectedBlueprintIdx;
    public float BuildRotation;
    public Vector3 BuildPreviewPos;
    public float BuildPreviewYaw;
    public bool BuildPreviewValid;
    public string? BuildBlockedReason;
    public int TargetedStructureIdx = -1;
    public BotAgent? TargetedBot;
    public string? TargetInfoLabel;
    public float TargetInfoHp;
    public float TargetInfoMaxHp;
    public string? ContextHint;
    public string? ToastMessage;
    public float ToastTimer;

    // Персонаж (1-е лицо)
    public Vector3 PlayerPos = new(100f, 3.5f, 4f);
    public float PlayerVelY;
    public float PlayerYaw = MathF.PI * 0.5f;
    public float CamYaw = MathF.PI * 0.5f;
    public float CamPitch = -0.05f;
    public bool InvertMouseY;
    public bool OnGround;
    public bool InWater;
    public bool IsMoving;
    public bool IsSprinting;
    public float WalkCycle;
    public float SwingTimer;
    public float SwingCooldown;
    public float BowCooldown;
    public float HitMarkerTimer;
    public float EquipTimer;
    public Vector2 LookSway;
    private ItemId _lastHeldItem = ItemId.None;
    private int _lastBeltSlot = -1;
    private float _vitalTickAccum;

    // Параметры выживания (шкалы как в Rust)
    public float Health = 100f;
    public float Hydration = 180f;
    public float Calories = 320f;

    // Физика ветра и волн
    public float WindAngle = 0.62f;
    public Vector2 WindDir = new(MathF.Cos(0.62f), MathF.Sin(0.62f));
    public float WindStrength = 0.52f;
    public float WaveHeightScale = 0.90f;
    public Vector3 WindVelocity3D => new(WindDir.X * WindStrength, 0f, WindDir.Y * WindStrength);

    public bool OverviewCamera;
    public bool ThirdPersonCamera;
    public AtmospherePreset Atmosphere = AtmospherePreset.Noon;
    public float ElapsedTime;
    public List<SoundEvent> PendingSounds { get; } = [];

    public void QueueSound(SoundEventKind kind, Vector3? worldPos = null, float gain = 1f)
    {
        if (PendingSounds.Count < 24)
            PendingSounds.Add(new SoundEvent(kind, worldPos, gain));
    }

    public WorldState() => RebuildIslands(IslandCount);

    public bool HoldingPlan => Inv.HeldItem == ItemId.BuildingPlan;
    public bool HoldingHammer => Inv.HeldItem == ItemId.Hammer;
    public bool HoldingTurret => Inv.HeldItem == ItemId.AutoTurret;
    public bool HoldingPick => Inv.HeldItem == ItemId.StonePick;
    public bool HoldingDoor => Inv.HeldItem == ItemId.WoodDoor;
    public bool HoldingBow => Inv.HeldItem == ItemId.HuntingBow;
    public bool HoldingBandage => Inv.HeldItem == ItemId.Bandage;
    public bool HoldingBomb => Inv.HeldItem == ItemId.CrystalBomb;
    public bool HoldingWorkbench => Inv.HeldItem == ItemId.ResearchBench;
    public bool HoldingRevolver => Inv.HeldItem == ItemId.Revolver;
    public bool HoldingNothing => Inv.HeldItem == ItemId.None;
    public BuildBlueprint ActiveBlueprint => Blueprints[Math.Clamp(SelectedBlueprintIdx, 0, Blueprints.Length - 1)];

    public Vector3 EyePosition => PlayerPos + new Vector3(0f, EyeHeight, 0f);

    public Vector3 LookDirection3D
    {
        get
        {
            float cosP = MathF.Cos(CamPitch);
            return Vector3.Normalize(new Vector3(
                -MathF.Sin(CamYaw) * cosP,
                MathF.Sin(CamPitch),
                -MathF.Cos(CamYaw) * cosP
            ));
        }
    }

    public static float BridgeDeckY(Island isl, float t)
    {
        float c = Math.Clamp(t, 0f, 1f);
        float cosA = MathF.Cos(isl.Angle);
        float sinA = MathF.Sin(isl.Angle);
        float hStart = MathF.Max(0.45f, GetCenterIslandHeight(cosA * BridgeStartR, sinA * BridgeStartR));
        float hEnd = MathF.Max(0.45f, GetOuterIslandHeight(cosA * BridgeEndR, sinA * BridgeEndR, isl));
        return hStart + (hEnd - hStart) * c + MathF.Sin(c * MathF.PI) * 3.8f;
    }

    public float GetWaveHeight(float x, float z)
    {
        float t = ElapsedTime;
        float along = x * WindDir.X + z * WindDir.Y;
        float cross = -x * WindDir.Y + z * WindDir.X;
        float amp = WaveHeightScale * (0.18f + WindStrength * 0.14f);
        float w1 = MathF.Sin(along * 0.024f - t * 0.42f) * 0.30f;
        float w2 = MathF.Cos(cross * 0.029f + along * 0.014f - t * 0.31f) * 0.15f;
        float w3 = MathF.Sin((x + z) * 0.042f - t * 0.54f) * 0.06f;
        return (w1 + w2 + w3) * amp;
    }

    public static float GetCenterIslandHeight(float x, float z)
    {
        float dist = MathF.Sqrt(x * x + z * z);
        float ang = MathF.Atan2(z, x);
        float coastWarp = 1f
            + MathF.Sin(ang * 2f + 0.35f) * 0.09f
            + MathF.Sin(ang * 3f + 0.40f) * 0.11f
            + MathF.Cos(ang * 5f - 0.80f) * 0.07f;
        float effR = CenterRadius * coastWarp;
        if (dist >= effR + 14f) return -4.6f;

        float norm = MathF.Max(0f, 1f - dist / (effR + 6f));
        float baseShelf = MathF.Pow(norm, 0.54f) * 14.5f;

        // Северо-восточный скальный хребет (крутая гора с кристаллами)
        float mDx = (x - 86f) * 0.82f + (z + 72f) * 0.57f;
        float mDz = -(x - 86f) * 0.57f + (z + 72f) * 0.82f;
        float mountain = MathF.Exp(-(mDx * mDx) / (58f * 58f) - (mDz * mDz) / (34f * 34f)) * 16.5f;

        // Западное лесное плато
        float wDx = x + 98f;
        float wDz = z + 42f;
        float westPlateau = MathF.Exp(-(wDx * wDx + wDz * wDz) / (64f * 64f)) * 7.2f;

        // Юго-западная лагуна / низкая бухта
        float cDx = x + 94f;
        float cDz = z - 88f;
        float lagoonCut = MathF.Exp(-(cDx * cDx + cDz * cDz) / (54f * 54f)) * 9.8f;

        // Центральное плато алтаря (удобная площадка в радиусе ~26м)
        float centerPad = MathF.Exp(-(x * x + z * z) / (28f * 28f)) * 3.8f;
        float altarFlat = Math.Clamp((dist - 14f) / 18f, 0.15f, 1f);

        float ridge = (MathF.Sin(x * 0.036f + MathF.Cos(z * 0.025f)) * 2.7f
                     + MathF.Cos(z * 0.042f - x * 0.020f) * 2.1f
                     + MathF.Sin((x - z) * 0.088f) * 0.85f) * MathF.Min(1f, norm * 1.45f) * altarFlat;

        float shoreFade = Math.Clamp(norm * 2.6f, 0f, 1f);
        return -2.8f + baseShelf + (mountain + westPlateau - lagoonCut) * shoreFade + centerPad + ridge;
    }

    public static float GetOuterIslandHeight(float x, float z, Island isl)
    {
        float dx = x - isl.Center.X;
        float dz = z - isl.Center.Z;
        float dist = MathF.Sqrt(dx * dx + dz * dz);
        float ang = MathF.Atan2(dz, dx);
        float seed = isl.Id * 1.73f;
        float coastWarp = 1f + MathF.Sin(ang * 3f + seed) * 0.15f + MathF.Cos(ang * 5f - seed * 1.3f) * 0.09f;
        float effR = isl.Radius * coastWarp;
        if (dist >= effR + 10f) return -4.4f;

        float norm = MathF.Max(0f, 1f - dist / (effR + 4.5f));
        float smooth = MathF.Min(1f, MathF.Pow(norm, 0.54f) * 1.26f);

        // У каждого внешнего острова — свой характерный холм или скальный уступ
        float peakOx = MathF.Cos(isl.Angle + 1.1f) * 22f;
        float peakOz = MathF.Sin(isl.Angle + 1.1f) * 22f;
        float ridgePeak = MathF.Exp(-((dx - peakOx) * (dx - peakOx) + (dz - peakOz) * (dz - peakOz)) / (20f * 20f)) * (3.2f + (isl.Id % 3) * 1.6f);

        float hill = (MathF.Sin(dx * 0.065f + seed) * MathF.Cos(dz * 0.065f - seed) * 1.85f
                    + MathF.Sin((dx - dz) * 0.040f + seed) * 1.35f) * MathF.Max(0f, norm - 0.14f);
        // Плавная ровная площадка в центре под аванпост
        float outpostFlat = Math.Clamp((dist - 7.5f) / 10.5f, 0f, 1f);
        return -2.7f + smooth * 7.2f + (hill + ridgePeak) * outpostFlat;
    }

    public float GetTerrainHeight(float x, float z)
    {
        float h = GetCenterIslandHeight(x, z);
        foreach (var isl in Islands)
            h = MathF.Max(h, GetOuterIslandHeight(x, z, isl));
        return h;
    }

    public float GetWalkableHeight(float x, float z, out bool onBridge, float currentY = float.MaxValue)
    {
        float h = GetTerrainHeight(x, z);
        onBridge = false;

        for (int i = 0; i < Islands.Count; i++)
        {
            float a = Islands[i].Angle;
            float dx = MathF.Cos(a);
            float dz = MathF.Sin(a);
            float along = x * dx + z * dz;
            float perp = MathF.Abs(-x * dz + z * dx);

            if (along >= BridgeStartR - 0.5f && along <= BridgeEndR + 0.5f && perp <= BridgeHalfWidth)
            {
                float t = (along - BridgeStartR) / (BridgeEndR - BridgeStartR);
                float deckY = BridgeDeckY(Islands[i], t);
                if (currentY >= deckY - 0.78f && deckY > h)
                {
                    h = deckY;
                    onBridge = true;
                }
            }
        }

        // Платформа аванпоста
        foreach (var isl in Islands)
        {
            float baseY = GetOuterIslandHeight(isl.Center.X, isl.Center.Z, isl);
            float dx = x - isl.Center.X;
            float dz = z - isl.Center.Z;
            float c = MathF.Cos(-isl.Angle);
            float s = MathF.Sin(-isl.Angle);
            float lx = dx * c - dz * s;
            float lz = dx * s + dz * c;
            if (MathF.Abs(lx) <= 3.15f && MathF.Abs(lz) <= 3.15f)
                h = MathF.Max(h, baseY + 0.36f);
        }

        // Постамент алтаря в центре
        float centerDistSq = x * x + z * z;
        if (centerDistSq <= 5.2f * 5.2f)
        {
            float cy = GetCenterIslandHeight(0f, 0f) - 0.25f;
            h = MathF.Max(h, cy + 1.10f);
        }

        foreach (var st in Structures)
        {
            if (st.Kind is not (BuildKind.Foundation or BuildKind.Ceiling or BuildKind.Stairs or BuildKind.Workbench)) continue;
            float dx = x - st.Position.X;
            float dz = z - st.Position.Z;
            float c = MathF.Cos(st.Yaw);
            float s = MathF.Sin(st.Yaw);
            float lx = dx * c - dz * s;
            float lz = dx * s + dz * c;

            if (st.Kind == BuildKind.Workbench)
            {
                if (MathF.Abs(lx) <= 0.88f && MathF.Abs(lz) <= 0.48f)
                {
                    float topY = st.Position.Y + 0.98f;
                    if (currentY >= topY - 0.78f)
                        h = MathF.Max(h, topY);
                }
                continue;
            }

            if (MathF.Abs(lx) > 1.85f || MathF.Abs(lz) > 1.85f) continue;

            if (st.Kind == BuildKind.Foundation)
            {
                float topY = st.Position.Y + 0.45f;
                if (currentY >= topY - 0.78f)
                    h = MathF.Max(h, topY);
            }
            else if (st.Kind == BuildKind.Ceiling)
            {
                float topY = st.Position.Y + 0.24f;
                if (currentY >= topY - 0.78f)
                    h = MathF.Max(h, topY);
            }
            else if (st.Kind == BuildKind.Stairs)
            {
                float prog = Math.Clamp((lz + 1.80f) / 3.60f, 0f, 1f);
                float rampY = st.Position.Y + prog * 2.70f;
                if (currentY >= rampY - 0.85f)
                    h = MathF.Max(h, rampY);
            }
        }

        return h;
    }

    public void ResolveHorizontalCollisions(ref Vector3 pos, float radius = 0.42f)
    {
        static void PushCircle(ref Vector3 p, float cx, float cz, float minDist)
        {
            float dx = p.X - cx;
            float dz = p.Z - cz;
            float dSq = dx * dx + dz * dz;
            if (dSq >= minDist * minDist) return;
            float d = MathF.Sqrt(dSq);
            if (d < 0.0001f)
            {
                p.X += minDist;
                return;
            }
            float push = minDist - d;
            p.X += (dx / d) * push;
            p.Z += (dz / d) * push;
        }

        static void PushObb(ref Vector3 p, float cx, float cz, float yaw, float halfX, float halfZ, float r)
        {
            float c = MathF.Cos(yaw);
            float s = MathF.Sin(yaw);
            float dx = p.X - cx;
            float dz = p.Z - cz;
            float lx = dx * c - dz * s;
            float lz = dx * s + dz * c;

            float ex = halfX + r;
            float ez = halfZ + r;
            if (MathF.Abs(lx) >= ex || MathF.Abs(lz) >= ez) return;

            float penX = ex - MathF.Abs(lx);
            float penZ = ez - MathF.Abs(lz);
            if (penX < penZ)
                lx = lx >= 0f ? ex : -ex;
            else
                lz = lz >= 0f ? ez : -ez;

            p.X = cx + lx * c + lz * s;
            p.Z = cz - lx * s + lz * c;
        }

        for (int iter = 0; iter < 2; iter++)
        {
            // Колонна центрального алтаря
            float altarBaseY = GetCenterIslandHeight(0f, 0f) - 0.25f;
            if (pos.Y < altarBaseY + 7.9f)
                PushCircle(ref pos, 0f, 0f, 1.25f + radius);

            // Опоры крыши аванпостов
            foreach (var isl in Islands)
            {
                float baseY = GetOuterIslandHeight(isl.Center.X, isl.Center.Z, isl);
                if (pos.Y < baseY + 2.9f)
                {
                    PushCircle(ref pos, isl.Center.X - 2.6f, isl.Center.Z - 2.6f, 0.20f + radius);
                    PushCircle(ref pos, isl.Center.X + 2.6f, isl.Center.Z + 2.6f, 0.20f + radius);
                }
            }

            // Деревья и пни
            foreach (var tr in Trees)
            {
                if (tr.Cooldown > 0f)
                {
                    if (pos.Y < tr.Position.Y + 0.85f * tr.Scale)
                        PushCircle(ref pos, tr.Position.X, tr.Position.Z, 0.42f * tr.Scale + radius);
                }
                else
                {
                    if (pos.Y < tr.Position.Y + 5.4f * tr.Scale)
                        PushCircle(ref pos, tr.Position.X, tr.Position.Z, 0.36f * tr.Scale + radius);
                }
            }

            // Рудные жилы и кристаллы
            foreach (var node in OreNodes)
            {
                if (node.Collected) continue;
                if (pos.Y < node.Position.Y + 1.6f)
                    PushCircle(ref pos, node.Position.X, node.Position.Z, 1.15f + radius);
            }

            // Прибрежные валуны и скалы
            foreach (var r in SceneryRocks)
            {
                float topY = r.Position.Y + r.Scale.Y * 0.72f;
                if (pos.Y < topY)
                {
                    float rr = MathF.Max(r.Scale.X, r.Scale.Z) * 0.65f;
                    PushCircle(ref pos, r.Position.X, r.Position.Z, rr + radius);
                }
            }

            // Ящики с лутом
            foreach (var cr in Crates)
            {
                if (pos.Y < cr.Position.Y + 0.85f && pos.Y + 1.75f > cr.Position.Y)
                    PushObb(ref pos, cr.Position.X, cr.Position.Z, cr.Yaw, 0.55f, 0.38f, radius);
            }

            // Построенные игроком и соперником конструкции
            foreach (var st in Structures)
            {
                switch (st.Kind)
                {
                    case BuildKind.Foundation:
                        if (pos.Y < st.Position.Y - 0.10f)
                            PushObb(ref pos, st.Position.X, st.Position.Z, st.Yaw, 1.80f, 1.80f, radius);
                        break;

                    case BuildKind.Wall:
                        if (pos.Y < st.Position.Y + 2.65f && pos.Y + 1.75f > st.Position.Y)
                            PushObb(ref pos, st.Position.X, st.Position.Z, st.Yaw, 1.80f, 0.17f, radius);
                        break;

                    case BuildKind.Doorway:
                        if (pos.Y < st.Position.Y + 2.65f && pos.Y + 1.75f > st.Position.Y)
                        {
                            float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                            PushObb(ref pos, st.Position.X - 1.22f * c, st.Position.Z + 1.22f * s, st.Yaw, 0.58f, 0.17f, radius);
                            PushObb(ref pos, st.Position.X + 1.22f * c, st.Position.Z - 1.22f * s, st.Yaw, 0.58f, 0.17f, radius);
                        }
                        break;

                    case BuildKind.Door:
                        if (pos.Y < st.Position.Y + 2.15f && pos.Y + 1.75f > st.Position.Y)
                        {
                            if (!st.IsOpen)
                            {
                                PushObb(ref pos, st.Position.X, st.Position.Z, st.Yaw, 0.65f, 0.10f, radius);
                            }
                            else
                            {
                                float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                                float hx = st.Position.X - 0.64f * c;
                                float hz = st.Position.Z + 0.64f * s;
                                float doorYaw = st.Yaw + 1.48f;
                                float pcx = hx + 0.64f * MathF.Cos(doorYaw);
                                float pcz = hz - 0.64f * MathF.Sin(doorYaw);
                                PushObb(ref pos, pcx, pcz, doorYaw, 0.65f, 0.10f, radius);
                            }
                        }
                        break;

                    case BuildKind.Turret:
                        if (pos.Y < st.Position.Y + 1.85f && pos.Y + 1.75f > st.Position.Y)
                            PushCircle(ref pos, st.Position.X, st.Position.Z, 0.56f + radius);
                        break;

                    case BuildKind.Workbench:
                        if (pos.Y < st.Position.Y + 0.88f && pos.Y + 1.75f > st.Position.Y)
                            PushObb(ref pos, st.Position.X, st.Position.Z, st.Yaw, 0.88f, 0.48f, radius);
                        break;
                }
            }
        }
    }

    public static Vector3 GetIslandFlagPosition(Island isl)
    {
        float cosA = MathF.Cos(isl.Angle);
        float sinA = MathF.Sin(isl.Angle);
        float r = BridgeEndR + 2.8f;
        float side = 3.2f;
        float fx = cosA * r - sinA * side;
        float fz = sinA * r + cosA * side;
        float fy = GetOuterIslandHeight(fx, fz, isl);
        return new Vector3(fx, fy, fz);
    }

    public Island? FindIslandAt(float x, float z)
    {
        foreach (var isl in Islands)
        {
            float dx = x - isl.Center.X;
            float dz = z - isl.Center.Z;
            if (MathF.Sqrt(dx * dx + dz * dz) <= isl.Radius + 4f && GetOuterIslandHeight(x, z, isl) > 0.25f)
                return isl;
        }
        return null;
    }

    private PlacedStructure? FindSupportingFloor(float x, float z, float targetY, float maxVertDiff = 1.85f)
    {
        PlacedStructure? best = null;
        float bestDiff = maxVertDiff;
        foreach (var st in Structures)
        {
            if (st.Kind is not (BuildKind.Foundation or BuildKind.Ceiling)) continue;
            float dx = x - st.Position.X;
            float dz = z - st.Position.Z;
            float c = MathF.Cos(st.Yaw);
            float s = MathF.Sin(st.Yaw);
            float lx = dx * c - dz * s;
            float lz = dx * s + dz * c;
            if (MathF.Abs(lx) > 1.84f || MathF.Abs(lz) > 1.84f) continue;

            float topY = st.Position.Y + (st.Kind == BuildKind.Foundation ? 0.45f : 0.24f);
            float diff = MathF.Abs(topY - targetY);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = st;
            }
        }
        return best;
    }

    public void ShowToast(string msg)
    {
        ToastMessage = msg;
        ToastTimer = 2.8f;
    }

    public void RebuildIslands(int count)
    {
        IslandCount = count;
        Islands.Clear();
        Trees.Clear();
        SceneryRocks.Clear();
        OreNodes.Clear();
        Structures.Clear();
        Crates.Clear();
        Bombs.Clear();
        PlayerHomeIslandId = -1;

        for (int i = 0; i < count; i++)
        {
            float a = (float)i / count * MathF.Tau;
            int owner = i == count / 2 ? 1 : -1;
            Islands.Add(new Island
            {
                Id = i,
                Angle = a,
                Center = new Vector3(MathF.Cos(a) * OuterOrbitRadius, 0f, MathF.Sin(a) * OuterOrbitRadius),
                Radius = OuterIslandRadius,
                OwnerId = owner
            });
        }

        for (int i = 0; i < 64; i++)
        {
            float a = i / 64f * MathF.Tau + 0.18f;
            float r = 24f + (i % 9) * 19.5f;
            float nx = MathF.Cos(a) * r;
            float nz = MathF.Sin(a) * r;
            float ny = GetCenterIslandHeight(nx, nz);
            if (ny > 1.2f)
            {
                OreNodes.Add(new OreNode
                {
                    Position = new Vector3(nx, ny, nz),
                    IsCrystal = i % 3 == 0 || (nx > 35f && nz < -20f)
                });
            }
        }

        foreach (var isl in Islands)
        {
            for (int k = 0; k < 7; k++)
            {
                float a = isl.Angle + (k - 3) * 0.90f + 0.45f;
                float r = 20f + (k % 4) * 9.5f;
                float nx = isl.Center.X + MathF.Cos(a) * r;
                float nz = isl.Center.Z + MathF.Sin(a) * r;
                float ny = GetOuterIslandHeight(nx, nz, isl);
                if (ny > 0.8f)
                {
                    OreNodes.Add(new OreNode
                    {
                        Position = new Vector3(nx, ny, nz),
                        IsCrystal = k == 6
                    });
                }
            }
        }

        // Густые сосновые рощи (реже на высокой скальной горе) и прибрежные валуны на расширенном центре
        for (int i = 0; i < 320; i++)
        {
            float a = i / 320f * MathF.Tau + (i % 7) * 0.17f;
            float r = 24f + (i * 29) % 168;
            float tx = MathF.Cos(a) * r;
            float tz = MathF.Sin(a) * r;
            float ty = GetCenterIslandHeight(tx, tz);
            if (ty > 1.3f && ty < 19.5f)
            {
                Trees.Add(new TreeProp
                {
                    Position = new Vector3(tx, ty - 0.18f, tz),
                    Scale = 0.95f + (i % 5) * 0.16f,
                    YawDeg = i * 41f
                });
            }
        }

        for (int i = 0; i < 86; i++)
        {
            float a = i / 86f * MathF.Tau + 0.37f;
            float r = 20f + (i * 23) % 176;
            float rx = MathF.Cos(a) * r;
            float rz = MathF.Sin(a) * r;
            float ry = GetCenterIslandHeight(rx, rz);
            if (ry > -0.3f)
            {
                float sc = 1.5f + (i % 5) * 0.85f;
                SceneryRocks.Add(new RockProp(new Vector3(rx, ry + sc * 0.15f, rz), new Vector3(sc * 1.25f, sc * 0.78f, sc), i * 1.13f));
            }
        }

        // Ящики снабжения на центральном острове (у алтаря, в долине и на перевале)
        Vector2[] crateOffsets =
        [
            new(11f, 6f), new(-12f, 5f), new(4f, -12f),
            new(78f, -58f), new(-84f, 76f), new(-94f, -34f),
            new(54f, 66f), new(-26f, -92f), new(118f, -14f), new(-116f, 18f)
        ];
        for (int c = 0; c < crateOffsets.Length; c++)
        {
            float cx = crateOffsets[c].X;
            float cz = crateOffsets[c].Y;
            float cy = GetCenterIslandHeight(cx, cz);
            if (cy > 0.6f)
            {
                Crates.Add(new LootCrate
                {
                    Position = new Vector3(cx, cy, cz),
                    Yaw = c * 0.85f,
                    IsRivalChest = false
                });
            }
        }

        // Общий Верстак изучений на центральном острове у алтаря
        float wbX = 9.0f;
        float wbZ = -6.5f;
        Structures.Add(new PlacedStructure
        {
            Kind = BuildKind.Workbench,
            Tier = BuildTier.Wood,
            IslandId = -1,
            OwnerId = 2,
            Position = new Vector3(wbX, GetCenterIslandHeight(wbX, wbZ), wbZ),
            Yaw = -0.6f,
            Health = 500f,
            MaxHealth = 500f
        });

        // Деревья и прибрежные валуны на расширенных внешних островах
        for (int idx = 0; idx < Islands.Count; idx++)
        {
            var isl = Islands[idx];
            for (int k = 0; k < 24; k++)
            {
                float a = isl.Angle + k / 24f * MathF.Tau + 0.45f;
                float r = 15.5f + (k % 5) * 8.6f;
                float tx = isl.Center.X + MathF.Cos(a) * r;
                float tz = isl.Center.Z + MathF.Sin(a) * r;
                float ty = GetOuterIslandHeight(tx, tz, isl);
                if (ty > 1.1f)
                {
                    Trees.Add(new TreeProp
                    {
                        Position = new Vector3(tx, ty - 0.18f, tz),
                        Scale = 0.96f + (k % 4) * 0.15f,
                        YawDeg = k * 55f + idx * 17f
                    });
                }
            }

            for (int k = 0; k < 14; k++)
            {
                float a = isl.Angle + k / 14f * MathF.Tau + 0.22f;
                float r = 30f + (k % 4) * 7.8f;
                float rx = isl.Center.X + MathF.Cos(a) * r;
                float rz = isl.Center.Z + MathF.Sin(a) * r;
                float ry = GetOuterIslandHeight(rx, rz, isl);
                if (ry > -0.4f)
                {
                    float sc = 1.2f + (k % 4) * 0.65f;
                    SceneryRocks.Add(new RockProp(new Vector3(rx, ry + sc * 0.12f, rz), new Vector3(sc * 1.3f, sc * 0.72f, sc), k * 0.9f + idx));
                }
            }
        }

        BotSystem.SpawnRivalBaseAndBots(this);

        var spawn = Islands[0];
        PlayerPos = new Vector3(
            spawn.Center.X - 6.5f,
            GetOuterIslandHeight(spawn.Center.X - 6.5f, spawn.Center.Z + 5.5f, spawn) + 0.2f,
            spawn.Center.Z + 5.5f
        );
        PlayerVelY = 0f;
        CamYaw = MathF.PI * 0.5f;
        CamPitch = -0.04f;
        TopologyVersion++;
    }

    public void Update(float dt, InputState input)
    {
        ElapsedTime += dt;
        UpdateWindAndWaves(dt);
        UpdateParticles(dt);
        if (ToastTimer > 0f)
        {
            ToastTimer = MathF.Max(0f, ToastTimer - dt);
            if (ToastTimer <= 0f) ToastMessage = null;
        }
        if (SwingTimer > 0f) SwingTimer = MathF.Max(0f, SwingTimer - dt);
        if (SwingCooldown > 0f) SwingCooldown = MathF.Max(0f, SwingCooldown - dt);
        if (BowCooldown > 0f) BowCooldown = MathF.Max(0f, BowCooldown - dt);
        if (HitMarkerTimer > 0f) HitMarkerTimer = MathF.Max(0f, HitMarkerTimer - dt);
        if (EquipTimer > 0f) EquipTimer = MathF.Max(0f, EquipTimer - dt);
        if (_waterSplashCooldown > 0f) _waterSplashCooldown = MathF.Max(0f, _waterSplashCooldown - dt);

        if (input.SetIslandCount is int cnt && cnt != IslandCount) RebuildIslands(cnt);
        if (input.SetAtmosphere is AtmospherePreset atm) Atmosphere = atm;
        if (input.ToggleOverview) OverviewCamera = !OverviewCamera;
        if (input.ToggleThirdPerson) ThirdPersonCamera = !ThirdPersonCamera;
        if (input.ToggleInvertY) InvertMouseY = !InvertMouseY;
        if (input.ToggleInventory)
        {
            if (ShowResearch) ShowResearch = false;
            ShowInventory = !ShowInventory;
            Inv.CancelDrag();
        }
        ShowMap = !UiOpen && input.MapHeld;
        if (input.RotateBuild) BuildRotation += MathF.PI * 0.25f;

        if (input.SelectBeltSlot is int slot && slot >= 0 && slot < InventorySystem.BeltSize)
            Inv.ActiveBeltSlot = slot;

        if (Inv.HeldItem != _lastHeldItem || Inv.ActiveBeltSlot != _lastBeltSlot)
        {
            _lastHeldItem = Inv.HeldItem;
            _lastBeltSlot = Inv.ActiveBeltSlot;
            EquipTimer = 0.24f;
        }

        if (HoldingPlan && (input.MouseRightPressed || input.CycleBuildShape))
        {
            SelectedBlueprintIdx = (SelectedBlueprintIdx + 1) % Blueprints.Length;
            ShowToast($"Чертёж: {ActiveBlueprint.Name}");
        }

        if (Inv.UpdateCraftQueue(dt) is { } crafted)
        {
            ShowToast($"Скрафчено: {InventorySystem.ItemDefs[crafted.Item].Name}");
            QueueSound(SoundEventKind.Notify);
        }

        foreach (var tr in Trees)
        {
            if (tr.HitShake > 0f) tr.HitShake = MathF.Max(0f, tr.HitShake - dt * 5f);
            if (tr.Cooldown > 0f)
            {
                tr.Cooldown = MathF.Max(0f, tr.Cooldown - dt);
                if (tr.Cooldown <= 0f) tr.Health = tr.MaxHealth;
            }
        }
        foreach (var node in OreNodes)
        {
            if (node.HitShake > 0f) node.HitShake = MathF.Max(0f, node.HitShake - dt * 5f);
            if (node.Collected)
            {
                node.RespawnTimer -= dt;
                if (node.RespawnTimer <= 0f)
                {
                    node.Collected = false;
                    node.Health = node.MaxHealth;
                }
            }
        }
        foreach (var cr in Crates)
        {
            if (cr.Looted)
            {
                cr.RespawnTimer -= dt;
                if (cr.RespawnTimer <= 0f) cr.Looted = false;
            }
        }

        // Обзор мышкой (1-е лицо) и инерция рук
        float swayDecay = MathF.Exp(-12f * dt);
        LookSway *= swayDecay;
        if (!UiOpen)
        {
            float pitchSign = InvertMouseY ? 1f : -1f;
            CamYaw -= input.LookDelta.X * 0.0036f;
            CamPitch = Math.Clamp(CamPitch + input.LookDelta.Y * 0.0032f * pitchSign, -1.35f, 1.35f);
            PlayerYaw = CamYaw + MathF.PI;
            LookSway = new Vector2(
                Math.Clamp(LookSway.X + input.LookDelta.X * 0.0012f, -0.045f, 0.045f),
                Math.Clamp(LookSway.Y + input.LookDelta.Y * 0.0010f * pitchSign, -0.035f, 0.035f));
        }

        var forward = new Vector3(-MathF.Sin(CamYaw), 0f, -MathF.Cos(CamYaw));
        var right = new Vector3(MathF.Cos(CamYaw), 0f, -MathF.Sin(CamYaw));
        var moveDir = UiOpen ? Vector3.Zero : forward * input.Move.Y + right * input.Move.X;

        IsMoving = moveDir.LengthSquared() > 0.001f;
        IsSprinting = IsMoving && input.Sprint;
        if (IsMoving)
        {
            moveDir = Vector3.Normalize(moveDir);
            float baseSpeed = input.Sprint ? 7.4f : 4.6f;
            float speed = InWater ? baseSpeed * 0.62f : baseSpeed;
            PlayerPos.X += moveDir.X * speed * dt;
            PlayerPos.Z += moveDir.Z * speed * dt;
            WalkCycle += dt * (speed * 1.35f);
        }
        else
        {
            WalkCycle = 0f;
        }

        ResolveHorizontalCollisions(ref PlayerPos, 0.42f);

        // Мягкая динамика жажды/сытости и согревание у костра
        UpdateSurvivalVitals(dt, input.Sprint && IsMoving);

        if (!UiOpen && input.Jump && OnGround && !InWater)
        {
            PlayerVelY = 7.8f;
            OnGround = false;
            QueueSound(SoundEventKind.Jump);
        }

        bool primaryAction = !UiOpen && input.MouseLeftPressed;
        bool swingAction = !UiOpen && (input.MouseLeftPressed || input.MouseLeftDown);

        // Клавиша [E]: взаимодействие строго по прицелу (или закрытие верстака)
        if (!ShowInventory && input.Gather)
        {
            if (ShowResearch) ShowResearch = false;
            else HandleInteract();
        }

        // ЛКМ с киркой или пустыми руками — удар по ботам, фарм дерева/руды или урон чужим постройкам
        if ((HoldingPick || HoldingNothing) && swingAction && SwingCooldown <= 0f)
        {
            SwingTimer = 0.36f;
            SwingCooldown = 0.40f;
            float dmg = HoldingPick ? 25f : 10f;
            if (!TryMeleeAttackBot(HoldingPick ? 34f : 12f))
            {
                if (!TryHitResourceNode(dmg, HoldingPick))
                {
                    if (!TryDamageEnemyStructure(HoldingPick ? 24f : 8f))
                        QueueSound(HoldingPick ? SoundEventKind.StoneHit : SoundEventKind.Punch, gain: 0.45f);
                }
            }
            else
            {
                QueueSound(SoundEventKind.Punch);
            }
        }

        // Охотничий лук и Револьвер (ЛКМ / G)
        if (!UiOpen && HoldingBow && primaryAction && BowCooldown <= 0f)
        {
            BowCooldown = 0.50f;
            SwingTimer = 0.25f;
            Vector3 dir = LookDirection3D;
            Projectiles.Add(new Projectile
            {
                Position = EyePosition + dir * 0.65f,
                Velocity = dir * 48f + new Vector3(0f, 1.8f, 0f),
                OwnerId = 0,
                Damage = 36f,
                Life = 3.0f,
                IsArrow = true
            });
            QueueSound(SoundEventKind.BowShoot);
        }
        else if (!UiOpen && HoldingRevolver && primaryAction && BowCooldown <= 0f)
        {
            BowCooldown = 0.28f;
            SwingTimer = 0.22f;
            Vector3 dir = LookDirection3D;
            Vector3 muzzlePos = EyePosition + dir * 0.72f + Vector3.Cross(dir, Vector3.UnitY) * 0.18f - Vector3.UnitY * 0.08f;
            Projectiles.Add(new Projectile
            {
                Position = EyePosition + dir * 0.65f,
                Velocity = dir * 88f,
                OwnerId = 0,
                Damage = 34f,
                Life = 2.0f,
                IsArrow = false
            });
            QueueSound(SoundEventKind.RevolverShoot);
            SpawnParticle(muzzlePos, dir * 1.5f, new Vector3(1.0f, 0.82f, 0.34f), 0.22f, 0.03f, 0.09f, 0f, 4f, true, ParticleMeshKind.Sphere);
            SpawnParticleBurst(muzzlePos, 4, dir * 3.5f, 1.4f, 0.5f, 1.8f, new Vector3(0.66f, 0.68f, 0.72f), 0.07f, 0.13f, 0.28f, 0.48f, -1.2f, 3.2f, false, ParticleMeshKind.Sphere, 2.2f);
        }

        // Кристальная бомба (ЛКМ / G) — установка заряда для рейда базы
        if (!UiOpen && HoldingBomb && primaryAction)
        {
            if (Inv.Consume(ItemId.CrystalBomb, 1))
            {
                Vector3 dropPos = RaycastBuildGroundPoint(4.2f);
                Bombs.Add(new ExplosiveCharge { Position = dropPos + new Vector3(0f, 0.16f, 0f), FuseTimer = 2.5f });
                SwingTimer = 0.25f;
                QueueSound(SoundEventKind.BuildPlace, dropPos);
                ShowToast("Бомба установлена! Отойдите (2.5с)");
            }
        }

        // Бинт (ЛКМ / G -> лечение +35 HP)
        if (!UiOpen && HoldingBandage && primaryAction)
        {
            if (Health < 100f)
            {
                if (Inv.Consume(ItemId.Bandage, 1))
                {
                    Health = MathF.Min(100f, Health + 35f);
                    SwingTimer = 0.30f;
                    QueueSound(SoundEventKind.BandageUse);
                    SpawnParticleBurst(PlayerPos + new Vector3(0f, 1.1f, 0f), 10, new Vector3(0f, 1.6f, 0f), 1.4f, 0.6f, 1.8f, new Vector3(0.32f, 0.96f, 0.45f), 0.07f, 0.12f, 0.45f, 0.75f, -1.5f, 1.8f, true, ParticleMeshKind.Crystal, 0.1f);
                    ShowToast("Использован бинт (+35 HP)");
                }
            }
            else
            {
                ShowToast("Здоровье уже 100 HP");
            }
        }

        UpdateBuildPreviewAndTarget();

        if (!UiOpen && primaryAction)
        {
            if (HoldingPlan)
            {
                if (BuildPreviewValid)
                {
                    var bp = ActiveBlueprint;
                    var isl = FindIslandAt(BuildPreviewPos.X, BuildPreviewPos.Z)!;
                    if (Inv.Consume(ItemId.Wood, bp.TwigWoodCost))
                    {
                        if (PlayerHomeIslandId == -1)
                        {
                            PlayerHomeIslandId = isl.Id;
                            isl.OwnerId = 0;
                            ShowToast("Остров захвачен! Поставлен красный флажок у лестницы");
                            QueueSound(SoundEventKind.Notify);
                        }
                        else
                        {
                            QueueSound(SoundEventKind.WoodHit);
                        }
                        Structures.Add(new PlacedStructure
                        {
                            Kind = bp.Kind,
                            Tier = BuildTier.Twig,
                            IslandId = isl.Id,
                            OwnerId = 0,
                            Position = BuildPreviewPos,
                            Yaw = BuildPreviewYaw,
                            Health = 25f,
                            MaxHealth = 25f
                        });
                    }
                }
                else if (!string.IsNullOrEmpty(BuildBlockedReason))
                {
                    ShowToast(BuildBlockedReason);
                }
            }
            else if (HoldingDoor)
            {
                if (BuildPreviewValid)
                {
                    var isl = FindIslandAt(BuildPreviewPos.X, BuildPreviewPos.Z)!;
                    if (Inv.Consume(ItemId.WoodDoor, 1))
                    {
                        Structures.Add(new PlacedStructure
                        {
                            Kind = BuildKind.Door,
                            Tier = BuildTier.Wood,
                            IslandId = isl.Id,
                            OwnerId = 0,
                            Position = BuildPreviewPos,
                            Yaw = BuildPreviewYaw,
                            Health = 150f,
                            MaxHealth = 150f
                        });
                        QueueSound(SoundEventKind.BuildPlace, BuildPreviewPos);
                        ShowToast("Дверь установлена ([E] открыть/закрыть)");
                    }
                }
                else if (!string.IsNullOrEmpty(BuildBlockedReason))
                {
                    ShowToast(BuildBlockedReason);
                }
            }
            else if (HoldingTurret)
            {
                if (BuildPreviewValid)
                {
                    var isl = FindIslandAt(BuildPreviewPos.X, BuildPreviewPos.Z)!;
                    if (Inv.Consume(ItemId.AutoTurret, 1))
                    {
                        Structures.Add(new PlacedStructure
                        {
                            Kind = BuildKind.Turret,
                            Tier = BuildTier.Stone,
                            IslandId = isl.Id,
                            OwnerId = 0,
                            Position = BuildPreviewPos,
                            Yaw = BuildPreviewYaw,
                            AimYaw = BuildPreviewYaw,
                            Health = 500f,
                            MaxHealth = 500f
                        });
                        QueueSound(SoundEventKind.StoneHit, BuildPreviewPos);
                        ShowToast("Авто-турель установлена! Охраняет вашу базу");
                    }
                }
                else if (!string.IsNullOrEmpty(BuildBlockedReason))
                {
                    ShowToast(BuildBlockedReason);
                }
            }
            else if (HoldingWorkbench)
            {
                if (BuildPreviewValid)
                {
                    var isl = FindIslandAt(BuildPreviewPos.X, BuildPreviewPos.Z)!;
                    if (Inv.Consume(ItemId.ResearchBench, 1))
                    {
                        Structures.Add(new PlacedStructure
                        {
                            Kind = BuildKind.Workbench,
                            Tier = BuildTier.Wood,
                            IslandId = isl.Id,
                            OwnerId = 0,
                            Position = BuildPreviewPos,
                            Yaw = BuildPreviewYaw,
                            Health = 250f,
                            MaxHealth = 250f
                        });
                        QueueSound(SoundEventKind.BuildPlace, BuildPreviewPos);
                        ShowToast("Верстак установлен ([E] открыть)");
                    }
                }
                else if (!string.IsNullOrEmpty(BuildBlockedReason))
                {
                    ShowToast(BuildBlockedReason);
                }
            }
            else if (HoldingHammer && TargetedStructureIdx >= 0 && TargetedStructureIdx < Structures.Count)
            {
                var st = Structures[TargetedStructureIdx];
                if (st.OwnerId != 0)
                {
                    ShowToast("Чужая постройка! Её нельзя улучшить");
                }
                else if (st.Health < st.MaxHealth - 1f)
                {
                    bool repaired = false;
                    if (st.Tier == BuildTier.Stone)
                    {
                        if (Inv.Consume(ItemId.Stone, 5)) repaired = true;
                        else ShowToast("Нужно 5 Камня для ремонта");
                    }
                    else
                    {
                        if (Inv.Consume(ItemId.Wood, 5)) repaired = true;
                        else ShowToast("Нужно 5 Дерева для ремонта");
                    }
                    if (repaired)
                    {
                        st.Health = MathF.Min(st.MaxHealth, st.Health + 80f);
                        ShowToast($"Отремонтировано ({(int)st.Health}/{(int)st.MaxHealth})");
                        QueueSound(SoundEventKind.StoneHit);
                        SwingTimer = 0.25f;
                    }
                }
                else if (st.Kind != BuildKind.Turret && st.Kind != BuildKind.Door && st.Kind != BuildKind.Workbench)
                {
                    if (st.Tier == BuildTier.Twig)
                    {
                        if (Inv.Consume(ItemId.Wood, 25))
                        {
                            st.Tier = BuildTier.Wood;
                            st.MaxHealth = st.Health = 250f;
                            ShowToast("Улучшено до Дерева (-25 дер.)");
                            QueueSound(SoundEventKind.WoodHit);
                        }
                        else ShowToast("Нужно 25 Дерева");
                    }
                    else if (st.Tier == BuildTier.Wood)
                    {
                        if (Inv.Consume(ItemId.Stone, 35))
                        {
                            st.Tier = BuildTier.Stone;
                            st.MaxHealth = st.Health = 500f;
                            ShowToast("Улучшено до Камня (-35 кам.)");
                            QueueSound(SoundEventKind.StoneHit);
                        }
                        else ShowToast("Нужно 35 Камня");
                    }
                    SwingTimer = 0.25f;
                }
            }
        }
        else if (!UiOpen && input.DemolishBuild && HoldingHammer && TargetedStructureIdx >= 0)
        {
            var st = Structures[TargetedStructureIdx];
            if (st.OwnerId != 0)
            {
                ShowToast("Чужую постройку нельзя разобрать киянкой");
            }
            else
            {
                if (st.Kind == BuildKind.Turret)
                {
                    Inv.Give(ItemId.Stone, 20);
                    Inv.Give(ItemId.Crystal, 1);
                }
                else if (st.Kind == BuildKind.Door)
                {
                    Inv.Give(ItemId.Wood, 18);
                }
                else if (st.Kind == BuildKind.Workbench)
                {
                    Inv.Give(ItemId.Wood, 20);
                    Inv.Give(ItemId.Stone, 12);
                }
                else
                {
                    int woodBack = st.Tier == BuildTier.Twig ? 5 : (st.Tier == BuildTier.Wood ? 15 : 5);
                    int stoneBack = st.Tier == BuildTier.Stone ? 18 : 0;
                    if (woodBack > 0) Inv.Give(ItemId.Wood, woodBack);
                    if (stoneBack > 0) Inv.Give(ItemId.Stone, stoneBack);
                }
                Structures.RemoveAt(TargetedStructureIdx);
                TargetedStructureIdx = -1;
                ShowToast("Постройка разобрана (возврат 50%)");
            }
        }

        UpdateBombs(dt);
        BotSystem.UpdateAll(this, dt);

        UpdateContextHint();

        // Гравитация, плавучесть волн и столкновение с потолком при прыжке
        float waveY = GetWaveHeight(PlayerPos.X, PlayerPos.Z);
        float ground = GetWalkableHeight(PlayerPos.X, PlayerPos.Z, out bool onBridge, PlayerPos.Y);
        bool overDeepWater = !onBridge && ground < waveY - 0.55f;
        InWater = overDeepWater && PlayerPos.Y <= waveY - 0.15f;

        if (InWater)
        {
            float targetFloatY = waveY - 0.88f;
            float submersion = targetFloatY - PlayerPos.Y;
            PlayerVelY += submersion * 22f * dt;
            PlayerVelY -= 4.5f * dt;
            PlayerVelY *= MathF.Exp(-5.2f * dt);

            if (!UiOpen && input.Jump)
                PlayerVelY = MathF.Max(PlayerVelY, 4.2f);

            // Дрейф волн и ветра в океане
            float drift = WindStrength * 1.15f;
            PlayerPos.X += WindDir.X * drift * dt;
            PlayerPos.Z += WindDir.Y * drift * dt;
        }
        else
        {
            PlayerVelY -= 22f * dt;
            if (!OnGround && WindStrength > 0.75f)
            {
                PlayerPos.X += WindDir.X * (WindStrength - 0.65f) * 1.4f * dt;
                PlayerPos.Z += WindDir.Y * (WindStrength - 0.65f) * 1.4f * dt;
            }
        }

        float nextY = PlayerPos.Y + PlayerVelY * dt;

        if (PlayerVelY > 0f)
        {
            foreach (var st in Structures)
            {
                if (st.Kind != BuildKind.Ceiling) continue;
                float dx = PlayerPos.X - st.Position.X;
                float dz = PlayerPos.Z - st.Position.Z;
                float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                float lx = dx * c - dz * s, lz = dx * s + dz * c;
                if (MathF.Abs(lx) <= 1.82f && MathF.Abs(lz) <= 1.82f)
                {
                    float ceilingBottom = st.Position.Y;
                    if (PlayerPos.Y + 1.82f <= ceilingBottom + 0.15f && nextY + 1.82f > ceilingBottom)
                    {
                        nextY = ceilingBottom - 1.82f;
                        PlayerVelY = 0f;
                    }
                }
            }
        }

        PlayerPos.Y = nextY;

        bool wasGrounded = OnGround;
        if (PlayerPos.Y <= ground)
        {
            if (!wasGrounded && PlayerVelY < -6.5f)
                QueueSound(SoundEventKind.Land, gain: Math.Clamp(-PlayerVelY / 14f, 0.35f, 1.0f));
            PlayerPos.Y = ground;
            PlayerVelY = 0f;
            OnGround = true;
            InWater = false;
        }
        else if (!InWater && PlayerPos.Y > ground + 0.08f)
        {
            OnGround = false;
        }
        else if (InWater)
        {
            OnGround = false;
        }

        if (InWater && !_wasInWater)
        {
            QueueSound(SoundEventKind.Splash, PlayerPos);
            SpawnParticleBurst(new Vector3(PlayerPos.X, waveY + 0.08f, PlayerPos.Z), 14, new Vector3(0f, 3.6f, 0f), 2.8f, 1.4f, 4.2f,
                new Vector3(0.76f, 0.92f, 1.0f), 0.09f, 0.17f, 0.35f, 0.62f, 14f, 1.2f, false, ParticleMeshKind.Sphere, 0.2f);
        }
        else if (InWater && IsMoving && _waterSplashCooldown <= 0f)
        {
            _waterSplashCooldown = 0.22f;
            QueueSound(SoundEventKind.Splash, PlayerPos, gain: 0.42f);
            SpawnParticleBurst(new Vector3(PlayerPos.X, waveY + 0.05f, PlayerPos.Z), 4, new Vector3(0f, 2.1f, 0f), 1.8f, 0.8f, 2.3f,
                new Vector3(0.80f, 0.94f, 1.0f), 0.06f, 0.11f, 0.24f, 0.44f, 12f, 1.4f, false, ParticleMeshKind.Sphere, 0.15f);
        }
        _wasInWater = InWater;

        float dist = MathF.Sqrt(PlayerPos.X * PlayerPos.X + PlayerPos.Z * PlayerPos.Z);
        if (dist > 560f)
        {
            PlayerPos.X *= 560f / dist;
            PlayerPos.Z *= 560f / dist;
        }
    }

    public void SpawnParticle(
        Vector3 pos, Vector3 vel, Vector3 color, float scale, float endScale, float life,
        float gravity, float drag, bool emissive, ParticleMeshKind kind)
    {
        if (Particles.Count >= 360)
            Particles.RemoveAt(0);
        Particles.Add(new WorldParticle
        {
            Position = pos,
            Velocity = vel,
            Color = color,
            Scale = scale,
            EndScale = endScale,
            Life = life,
            MaxLife = MathF.Max(0.01f, life),
            Gravity = gravity,
            Drag = drag,
            Emissive = emissive,
            Kind = kind
        });
    }

    public void SpawnParticleBurst(
        Vector3 pos, int count, Vector3 baseVel, float spread, float speedMin, float speedMax,
        Vector3 color, float scaleMin, float scaleMax, float lifeMin, float lifeMax,
        float gravity, float drag, bool emissive, ParticleMeshKind kind, float endScaleMult = 0.15f)
    {
        for (int i = 0; i < count; i++)
        {
            float a = _fxRng.NextSingle() * MathF.Tau;
            float elev = (_fxRng.NextSingle() - 0.15f) * spread;
            float sp = speedMin + _fxRng.NextSingle() * (speedMax - speedMin);
            var dir = new Vector3(MathF.Cos(a) * sp, elev, MathF.Sin(a) * sp);
            float sc = scaleMin + _fxRng.NextSingle() * (scaleMax - scaleMin);
            float lf = lifeMin + _fxRng.NextSingle() * (lifeMax - lifeMin);
            float tint = 0.86f + _fxRng.NextSingle() * 0.26f;
            SpawnParticle(pos, baseVel + dir, color * tint, sc, sc * endScaleMult, lf, gravity, drag, emissive, kind);
        }
    }

    private void UpdateParticles(float dt)
    {
        for (int i = Particles.Count - 1; i >= 0; i--)
        {
            var p = Particles[i];
            p.Life -= dt;
            if (p.Life <= 0f)
            {
                Particles.RemoveAt(i);
                continue;
            }
            p.Velocity.Y -= p.Gravity * dt;
            if (p.Drag > 0f)
                p.Velocity *= MathF.Exp(-p.Drag * dt);
            if (p.Gravity <= 0.5f)
                p.Velocity += WindVelocity3D * (1.25f * dt);
            p.Position += p.Velocity * dt;
        }

        _emberCooldown -= dt;
        if (_emberCooldown <= 0f)
        {
            _emberCooldown = 0.16f;
            foreach (var isl in Islands)
            {
                float fx = isl.Center.X + 4.4f;
                float fz = isl.Center.Z - 2.0f;
                float dx = PlayerPos.X - fx;
                float dz = PlayerPos.Z - fz;
                if (dx * dx + dz * dz < 48f * 48f)
                {
                    float fy = GetOuterIslandHeight(fx, fz, isl) + 0.55f;
                    SpawnParticle(
                        new Vector3(fx + (_fxRng.NextSingle() - 0.5f) * 0.35f, fy, fz + (_fxRng.NextSingle() - 0.5f) * 0.35f),
                        new Vector3((_fxRng.NextSingle() - 0.5f) * 0.4f, 1.2f + _fxRng.NextSingle() * 1.1f, (_fxRng.NextSingle() - 0.5f) * 0.4f),
                        new Vector3(1.0f, 0.58f, 0.14f), 0.055f, 0.01f, 0.75f, -0.4f, 1.5f, true, ParticleMeshKind.Crystal);
                }
            }
        }
    }

    private void UpdateWindAndWaves(float dt)
    {
        WindAngle += MathF.Sin(ElapsedTime * 0.07f) * 0.018f * dt;
        WindDir = new Vector2(MathF.Cos(WindAngle), MathF.Sin(WindAngle));

        float baseStrength = Atmosphere switch
        {
            AtmospherePreset.Storm => 1.15f,
            AtmospherePreset.Golden => 0.62f,
            _ => 0.44f
        };
        float gust = MathF.Sin(ElapsedTime * 0.18f) * 0.10f + MathF.Cos(ElapsedTime * 0.34f) * 0.05f;
        float targetStrength = Math.Clamp(baseStrength + gust * (Atmosphere == AtmospherePreset.Storm ? 1.4f : 0.6f), 0.18f, 1.60f);
        float targetWave = Atmosphere switch
        {
            AtmospherePreset.Storm => 1.65f,
            AtmospherePreset.Golden => 1.05f,
            _ => 0.85f
        };

        float blend = 1f - MathF.Exp(-0.9f * dt);
        WindStrength += (targetStrength - WindStrength) * blend;
        WaveHeightScale += (targetWave - WaveHeightScale) * blend;
    }

    private void UpdateBombs(float dt)
    {
        for (int i = Bombs.Count - 1; i >= 0; i--)
        {
            var b = Bombs[i];
            b.FuseTimer -= dt;
            if (b.FuseTimer > 0f)
            {
                if (_fxRng.NextSingle() < dt * 10f)
                {
                    SpawnParticle(b.Position + new Vector3(0f, 0.32f, 0f),
                        new Vector3((_fxRng.NextSingle() - 0.5f) * 1.6f, 2.2f + _fxRng.NextSingle(), (_fxRng.NextSingle() - 0.5f) * 1.6f),
                        new Vector3(0.28f, 0.90f, 1.0f), 0.06f, 0.01f, 0.30f, 8f, 1.5f, true, ParticleMeshKind.Crystal);
                }
                continue;
            }

            // Взрыв: ударная сфера, кристальные осколки и дым
            SpawnParticle(b.Position + new Vector3(0f, 0.35f, 0f), Vector3.Zero, new Vector3(0.28f, 0.88f, 1.0f), 0.6f, 5.2f, 0.32f, 0f, 0f, true, ParticleMeshKind.Sphere);
            SpawnParticleBurst(b.Position + new Vector3(0f, 0.4f, 0f), 22, new Vector3(0f, 5.5f, 0f), 6.0f, 5.0f, 14.0f, new Vector3(0.32f, 0.90f, 1.0f), 0.14f, 0.28f, 0.45f, 0.85f, 18f, 1.2f, true, ParticleMeshKind.Crystal, 0.1f);
            SpawnParticleBurst(b.Position + new Vector3(0f, 0.5f, 0f), 12, new Vector3(0f, 3.2f, 0f), 3.0f, 1.8f, 4.5f, new Vector3(0.22f, 0.23f, 0.26f), 0.38f, 0.65f, 0.70f, 1.25f, -1.0f, 2.5f, false, ParticleMeshKind.Sphere, 2.1f);

            for (int s = Structures.Count - 1; s >= 0; s--)
            {
                var st = Structures[s];
                float d = Vector3.Distance(st.Position + new Vector3(0f, 0.8f, 0f), b.Position);
                if (d <= 4.8f)
                {
                    st.Health -= 280f;
                    if (st.Health <= 0f)
                        Structures.RemoveAt(s);
                }
            }
            TargetedStructureIdx = -1;

            foreach (var bot in Bots)
            {
                if (bot.Dead) continue;
                if (Vector3.Distance(bot.Position + new Vector3(0f, 1.0f, 0f), b.Position) <= 5.2f)
                    BotSystem.DamageBot(this, bot, 110f);
            }

            if (Vector3.Distance(PlayerPos, b.Position) < 4.5f)
                BotSystem.DamagePlayer(this, 25f, "Задело взрывной волной (-25 HP)");
            else
                ShowToast("Кристальная бомба взорвалась!");

            QueueSound(SoundEventKind.Explosion, b.Position);
            Bombs.RemoveAt(i);
        }
    }

    private void UpdateSurvivalVitals(float dt, bool sprinting)
    {
        float drain = sprinting ? 0.55f : 0.14f;
        Hydration = MathF.Max(10f, Hydration - drain * dt);
        Calories = MathF.Max(15f, Calories - drain * 1.15f * dt);

        _vitalTickAccum += dt;
        if (_vitalTickAccum >= 0.5f)
        {
            _vitalTickAccum = 0f;
            foreach (var isl in Islands)
            {
                var fire = new Vector3(isl.Center.X + 4.4f, isl.Center.Y, isl.Center.Z - 2.0f);
                float dx = PlayerPos.X - fire.X;
                float dz = PlayerPos.Z - fire.Z;
                if (dx * dx + dz * dz < 14f)
                {
                    Health = MathF.Min(100f, Health + 2.5f);
                    Hydration = MathF.Min(250f, Hydration + 3.0f);
                    Calories = MathF.Min(500f, Calories + 4.0f);
                    break;
                }
            }
        }
    }

    private enum InteractKind { None, LootBag, Crate, Door, Workbench }

    private readonly record struct AimedInteractable(InteractKind Kind, int Index, string Prompt);

    private AimedInteractable FindAimedInteractable()
    {
        Vector3 eye = EyePosition;
        Vector3 dir = LookDirection3D;
        var best = new AimedInteractable(InteractKind.None, -1, "");
        float bestScore = float.MaxValue;

        void Consider(InteractKind kind, int idx, string prompt, Vector3 center, float maxDist, float hitRadius, float minDot)
        {
            Vector3 to = center - eye;
            float d = to.Length();
            if (d > maxDist || d < 0.1f) return;
            float dot = Vector3.Dot(dir, to / d);
            if (dot < minDot) return;
            float rayDist = RayPointDistance(eye, dir, center, 0.15f, maxDist);
            if (rayDist > hitRadius) return;
            float score = (rayDist / hitRadius) + d * 0.04f;
            if (score < bestScore)
            {
                bestScore = score;
                best = new AimedInteractable(kind, idx, prompt);
            }
        }

        for (int i = 0; i < LootBags.Count; i++)
            Consider(InteractKind.LootBag, i, "[E] Обыскать", LootBags[i].Position + new Vector3(0f, 0.35f, 0f), 4.2f, 0.72f, 0.88f);

        for (int i = 0; i < Crates.Count; i++)
        {
            var cr = Crates[i];
            if (cr.Looted) continue;
            string label = cr.IsRivalChest ? "[E] Ограбить сундук" : "[E] Открыть ящик";
            Consider(InteractKind.Crate, i, label, cr.Position + new Vector3(0f, 0.45f, 0f), 4.2f, 0.82f, 0.86f);
        }

        for (int i = 0; i < Structures.Count; i++)
        {
            var st = Structures[i];
            if (st.Kind == BuildKind.Door)
            {
                string label = st.IsOpen ? "[E] Закрыть дверь" : "[E] Открыть дверь";
                Consider(InteractKind.Door, i, label, st.Position + new Vector3(0f, 1.15f, 0f), 4.2f, 1.05f, 0.82f);
            }
            else if (st.Kind == BuildKind.Workbench)
            {
                Consider(InteractKind.Workbench, i, "[E] Верстак", st.Position + new Vector3(0f, 0.58f, 0f), 4.5f, 0.95f, 0.84f);
            }
        }

        return best;
    }

    private void HandleInteract()
    {
        var aimed = FindAimedInteractable();
        switch (aimed.Kind)
        {
            case InteractKind.LootBag:
            {
                var bag = LootBags[aimed.Index];
                if (bag.Wood > 0) Inv.Give(ItemId.Wood, bag.Wood);
                if (bag.Stone > 0) Inv.Give(ItemId.Stone, bag.Stone);
                if (bag.Crystal > 0) Inv.Give(ItemId.Crystal, bag.Crystal);
                if (bag.Scrap > 0) Inv.Give(ItemId.Scrap, bag.Scrap);
                ShowToast($"+{bag.Wood} дер. +{bag.Stone} кам. +{bag.Crystal} крист. +{bag.Scrap} лом");
                QueueSound(SoundEventKind.Notify);
                LootBags.RemoveAt(aimed.Index);
                break;
            }
            case InteractKind.Crate:
            {
                var cr = Crates[aimed.Index];
                cr.Looted = true;
                cr.RespawnTimer = cr.IsRivalChest ? 75f : 45f;
                int wood = cr.IsRivalChest ? 120 : 45;
                int stone = cr.IsRivalChest ? 100 : 35;
                int crystal = cr.IsRivalChest ? 5 : 2;
                int scrap = cr.IsRivalChest ? 40 : 18;
                Inv.Give(ItemId.Wood, wood);
                Inv.Give(ItemId.Stone, stone);
                Inv.Give(ItemId.Crystal, crystal);
                Inv.Give(ItemId.Scrap, scrap);
                Inv.Give(ItemId.Bandage, cr.IsRivalChest ? 3 : 1);
                if (cr.IsRivalChest) Inv.Give(ItemId.FuelCan, 1);
                ShowToast(cr.IsRivalChest
                    ? $"Ограблен сундук базы! +{scrap} лом +Топливо +{crystal} крист."
                    : $"Ящик: +{wood} дер. +{stone} кам. +{scrap} лом");
                QueueSound(SoundEventKind.Notify);
                break;
            }
            case InteractKind.Door:
            {
                var st = Structures[aimed.Index];
                st.IsOpen = !st.IsOpen;
                QueueSound(SoundEventKind.DoorToggle, st.Position);
                ShowToast(st.IsOpen ? "Дверь открыта" : "Дверь закрыта");
                break;
            }
            case InteractKind.Workbench:
            {
                ShowInventory = false;
                ShowResearch = true;
                break;
            }
        }
    }

    private bool TryMeleeAttackBot(float dmg)
    {
        Vector3 eye = EyePosition;
        Vector3 dir = LookDirection3D;
        foreach (var bot in Bots)
        {
            if (bot.Dead) continue;
            Vector3 center = bot.Position + new Vector3(0f, 1.05f, 0f);
            float d = Vector3.Distance(eye, center);
            if (d <= 4.2f && Vector3.Dot(dir, Vector3.Normalize(center - eye)) > 0.68f)
            {
                BotSystem.DamageBot(this, bot, dmg);
                return true;
            }
        }
        return false;
    }

    private (OreNode? node, TreeProp? tree, float dot) FindAimedResource(float maxDist)
    {
        Vector3 eye = EyePosition;
        Vector3 dir = LookDirection3D;
        OreNode? bestOre = null;
        TreeProp? bestTree = null;
        float bestDot = 0.85f;

        foreach (var node in OreNodes)
        {
            if (node.Collected) continue;
            Vector3 pt = node.Position + new Vector3(0f, 0.7f, 0f);
            float d = Vector3.Distance(eye, pt);
            if (d > maxDist) continue;
            float dot = Vector3.Dot(dir, Vector3.Normalize(pt - eye));
            if (dot > bestDot)
            {
                bestDot = dot;
                bestOre = node;
                bestTree = null;
            }
        }

        foreach (var tr in Trees)
        {
            if (tr.Cooldown > 0f) continue;
            float aimY = Math.Clamp(eye.Y, tr.Position.Y + 0.4f, tr.Position.Y + 3.4f * tr.Scale);
            Vector3 pt = new(tr.Position.X, aimY, tr.Position.Z);
            float d = Vector3.Distance(eye, pt);
            if (d > maxDist) continue;
            float dot = Vector3.Dot(dir, Vector3.Normalize(pt - eye));
            if (dot > bestDot)
            {
                bestDot = dot;
                bestTree = tr;
                bestOre = null;
            }
        }

        return (bestOre, bestTree, bestDot);
    }

    private bool TryHitResourceNode(float dmg, bool isPick)
    {
        var (ore, tree, dot) = FindAimedResource(4.5f);
        bool crit = dot > 0.965f;
        float mult = crit ? 1.5f : 1f;

        if (ore != null)
        {
            ore.HitShake = 1f;
            ore.Health -= dmg * (crit ? 1.25f : 1f);
            bool broken = ore.Health <= 0f;

            Vector3 hitPos = ore.Position + new Vector3(0f, 0.78f, 0f);
            SpawnParticleBurst(hitPos, broken ? 16 : 8, new Vector3(0f, 2.5f, 0f), 3.4f, 1.8f, 4.8f,
                ore.IsCrystal ? new Vector3(0.28f, 0.88f, 1.0f) : new Vector3(0.52f, 0.54f, 0.58f),
                0.08f, 0.15f, 0.30f, 0.58f, 14f, 1.0f, ore.IsCrystal, ore.IsCrystal ? ParticleMeshKind.Crystal : ParticleMeshKind.Cube, 0.25f);

            if (ore.IsCrystal)
            {
                int amt = (int)MathF.Round((isPick ? 2 : 1) * mult) + (broken ? 3 : 0);
                Inv.Give(ItemId.Crystal, amt);
                ShowToast($"+{amt} Кристалл");
            }
            else
            {
                int amt = (int)MathF.Round((isPick ? 18 : 6) * mult) + (broken ? 25 : 0);
                Inv.Give(ItemId.Stone, amt);
                ShowToast($"+{amt} Камень");
            }

            HitMarkerTimer = 0.11f;
            QueueSound(SoundEventKind.StoneHit);
            if (broken)
            {
                ore.Collected = true;
                ore.RespawnTimer = 25f;
                ore.Health = ore.MaxHealth;
            }
            return true;
        }

        if (tree != null)
        {
            tree.HitShake = 1f;
            tree.Health -= dmg * (crit ? 1.25f : 1f);
            bool felled = tree.Health <= 0f;

            Vector3 hitPos = tree.Position + new Vector3(0f, 1.45f, 0f);
            SpawnParticleBurst(hitPos, felled ? 14 : 7, new Vector3(0f, 2.2f, 0f), 3.0f, 1.5f, 4.2f,
                new Vector3(0.52f, 0.34f, 0.18f), 0.07f, 0.14f, 0.35f, 0.65f, 14f, 1.0f, false, ParticleMeshKind.Cube, 0.3f);
            SpawnParticleBurst(hitPos + new Vector3(0f, 1.2f, 0f), felled ? 10 : 4, new Vector3(0f, 1.2f, 0f), 2.5f, 1.0f, 3.2f,
                new Vector3(0.16f, 0.38f, 0.18f), 0.09f, 0.16f, 0.45f, 0.85f, 6f, 2.0f, false, ParticleMeshKind.Cube, 0.25f);

            int amt = (int)MathF.Round((isPick ? 18 : 6) * mult) + (felled ? 25 : 0);
            Inv.Give(ItemId.Wood, amt);
            ShowToast(felled ? $"+{amt} Дерево (срублено!)" : $"+{amt} Дерево");
            HitMarkerTimer = 0.11f;
            QueueSound(SoundEventKind.WoodHit);

            if (felled)
            {
                tree.Cooldown = 12f;
                tree.Health = tree.MaxHealth;
            }
            return true;
        }

        return false;
    }

    private bool TryDamageEnemyStructure(float dmg)
    {
        Vector3 eye = EyePosition;
        Vector3 dir = LookDirection3D;
        int bestIdx = -1;
        float bestScore = float.MaxValue;

        for (int i = 0; i < Structures.Count; i++)
        {
            var st = Structures[i];
            if (st.OwnerId == 0) continue;
            Vector3 center = st.Position + new Vector3(0f, st.Kind == BuildKind.Foundation ? 0.25f : 1.1f, 0f);
            float d = Vector3.Distance(eye, center);
            if (d > 4.6f) continue;
            float dot = Vector3.Dot(dir, Vector3.Normalize(center - eye));
            if (dot < 0.78f) continue;
            float score = d * (1.2f - dot);
            if (score < bestScore) { bestScore = score; bestIdx = i; }
        }

        if (bestIdx >= 0)
        {
            var st = Structures[bestIdx];
            st.Health -= dmg;
            HitMarkerTimer = 0.12f;
            QueueSound(st.Tier == BuildTier.Stone ? SoundEventKind.StoneHit : SoundEventKind.WoodHit);
            if (st.Health <= 0f)
            {
                Structures.RemoveAt(bestIdx);
                ShowToast("Чужая постройка разрушена!");
            }
            return true;
        }
        return false;
    }

    private static bool RayIntersectObb(
        Vector3 origin, Vector3 dir, Vector3 boxCenter, float yaw, Vector3 halfExtents, float maxT,
        out float hitT, out Vector3 hitNormal)
    {
        hitT = maxT;
        hitNormal = Vector3.UnitY;

        float c = MathF.Cos(yaw);
        float s = MathF.Sin(yaw);

        Vector3 d = origin - boxCenter;
        Vector3 lo = new(d.X * c - d.Z * s, d.Y, d.X * s + d.Z * c);
        Vector3 ld = new(dir.X * c - dir.Z * s, dir.Y, dir.X * s + dir.Z * c);

        float tMin = 0.25f;
        float tMax = maxT;
        Vector3 localN = Vector3.UnitY;

        static bool Slab(float o, float v, float half, ref float t0, ref float t1, Vector3 axisN, ref Vector3 bestN)
        {
            if (MathF.Abs(v) < 1e-6f)
                return o >= -half && o <= half;
            float inv = 1f / v;
            float s1 = (-half - o) * inv;
            float s2 = (half - o) * inv;
            Vector3 n = axisN;
            if (s1 > s2)
            {
                (s1, s2) = (s2, s1);
            }
            else
            {
                n = -axisN;
            }
            if (s1 > t0)
            {
                t0 = s1;
                bestN = n;
            }
            if (s2 < t1) t1 = s2;
            return t0 <= t1;
        }

        if (!Slab(lo.X, ld.X, halfExtents.X, ref tMin, ref tMax, Vector3.UnitX, ref localN)) return false;
        if (!Slab(lo.Y, ld.Y, halfExtents.Y, ref tMin, ref tMax, Vector3.UnitY, ref localN)) return false;
        if (!Slab(lo.Z, ld.Z, halfExtents.Z, ref tMin, ref tMax, Vector3.UnitZ, ref localN)) return false;

        if (tMin >= maxT) return false;
        hitT = tMin;
        hitNormal = new Vector3(localN.X * c + localN.Z * s, localN.Y, -localN.X * s + localN.Z * c);
        return true;
    }

    private (Vector3 point, Vector3 normal, PlacedStructure? hitStruct) RaycastBuildSurface(float maxDist)
    {
        Vector3 eye = EyePosition;
        Vector3 dir = LookDirection3D;

        float bestT = maxDist;
        Vector3 bestN = Vector3.UnitY;
        PlacedStructure? bestStruct = null;

        void TestObb(PlacedStructure st, Vector3 center, float yaw, Vector3 halfExt)
        {
            if (RayIntersectObb(eye, dir, center, yaw, halfExt, bestT, out float t, out var n) && t < bestT)
            {
                bestT = t;
                bestN = n;
                bestStruct = st;
            }
        }

        foreach (var st in Structures)
        {
            switch (st.Kind)
            {
                case BuildKind.Foundation:
                    TestObb(st, new Vector3(st.Position.X, st.Position.Y + 0.05f, st.Position.Z), st.Yaw, new Vector3(1.80f, 0.40f, 1.80f));
                    break;
                case BuildKind.Ceiling:
                    TestObb(st, new Vector3(st.Position.X, st.Position.Y + 0.12f, st.Position.Z), st.Yaw, new Vector3(1.80f, 0.12f, 1.80f));
                    break;
                case BuildKind.Wall:
                    TestObb(st, new Vector3(st.Position.X, st.Position.Y + 1.35f, st.Position.Z), st.Yaw, new Vector3(1.80f, 1.35f, 0.14f));
                    break;
                case BuildKind.Doorway:
                {
                    float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                    TestObb(st, new Vector3(st.Position.X - 1.22f * c, st.Position.Y + 1.35f, st.Position.Z + 1.22f * s), st.Yaw, new Vector3(0.58f, 1.35f, 0.14f));
                    TestObb(st, new Vector3(st.Position.X + 1.22f * c, st.Position.Y + 1.35f, st.Position.Z - 1.22f * s), st.Yaw, new Vector3(0.58f, 1.35f, 0.14f));
                    TestObb(st, new Vector3(st.Position.X, st.Position.Y + 2.45f, st.Position.Z), st.Yaw, new Vector3(0.64f, 0.30f, 0.14f));
                    break;
                }
                case BuildKind.Door:
                    if (!st.IsOpen)
                        TestObb(st, new Vector3(st.Position.X, st.Position.Y + 1.07f, st.Position.Z), st.Yaw, new Vector3(0.64f, 1.07f, 0.08f));
                    break;
                case BuildKind.Workbench:
                    TestObb(st, new Vector3(st.Position.X, st.Position.Y + 0.49f, st.Position.Z), st.Yaw, new Vector3(0.88f, 0.49f, 0.48f));
                    break;
                case BuildKind.Turret:
                    TestObb(st, new Vector3(st.Position.X, st.Position.Y + 0.85f, st.Position.Z), st.Yaw, new Vector3(0.50f, 0.85f, 0.50f));
                    break;
            }
        }

        // Проверяем рельеф и мосты только ближе уже найденной конструкции
        float prevT = 0.8f;
        for (float t = 1.0f; t <= bestT; t += 0.20f)
        {
            Vector3 p = eye + dir * t;
            float h = GetTerrainHeight(p.X, p.Z);
            for (int i = 0; i < Islands.Count; i++)
            {
                float a = Islands[i].Angle;
                float cosA = MathF.Cos(a), sinA = MathF.Sin(a);
                float along = p.X * cosA + p.Z * sinA;
                float perp = MathF.Abs(-p.X * sinA + p.Z * cosA);
                if (along >= BridgeStartR - 0.5f && along <= BridgeEndR + 0.5f && perp <= BridgeHalfWidth)
                {
                    float bt = (along - BridgeStartR) / (BridgeEndR - BridgeStartR);
                    h = MathF.Max(h, BridgeDeckY(Islands[i], bt));
                }
            }
            if (p.Y <= h)
            {
                float exactT = Math.Clamp((prevT + t) * 0.5f, 0.8f, bestT);
                Vector3 hp = eye + dir * exactT;
                hp.Y = h;
                return (hp, Vector3.UnitY, null);
            }
            prevT = t;
        }

        if (bestStruct != null)
            return (eye + dir * bestT, bestN, bestStruct);

        Vector3 flatDir = Vector3.Normalize(new Vector3(dir.X, 0f, dir.Z));
        Vector3 fallback = PlayerPos + flatDir * MathF.Min(maxDist, 4.5f);
        fallback.Y = GetWalkableHeight(fallback.X, fallback.Z, out _, PlayerPos.Y + 0.5f);
        return (fallback, Vector3.UnitY, null);
    }

    private Vector3 RaycastBuildGroundPoint(float maxDist)
        => RaycastBuildSurface(maxDist).point;

    private static bool ObbOverlap2D(
        Vector2 c1, float yaw1, float hx1, float hz1,
        Vector2 c2, float yaw2, float hx2, float hz2)
    {
        Vector2 d = c2 - c1;
        Vector2 u1 = new(MathF.Cos(yaw1), -MathF.Sin(yaw1));
        Vector2 v1 = new(MathF.Sin(yaw1), MathF.Cos(yaw1));
        Vector2 u2 = new(MathF.Cos(yaw2), -MathF.Sin(yaw2));
        Vector2 v2 = new(MathF.Sin(yaw2), MathF.Cos(yaw2));

        static bool Separated(Vector2 axis, Vector2 diff, Vector2 aU, Vector2 aV, float aHx, float aHz, Vector2 bU, Vector2 bV, float bHx, float bHz)
        {
            float dist = MathF.Abs(Vector2.Dot(diff, axis));
            float rA = aHx * MathF.Abs(Vector2.Dot(aU, axis)) + aHz * MathF.Abs(Vector2.Dot(aV, axis));
            float rB = bHx * MathF.Abs(Vector2.Dot(bU, axis)) + bHz * MathF.Abs(Vector2.Dot(bV, axis));
            return dist >= rA + rB;
        }

        if (Separated(u1, d, u1, v1, hx1, hz1, u2, v2, hx2, hz2)) return false;
        if (Separated(v1, d, u1, v1, hx1, hz1, u2, v2, hx2, hz2)) return false;
        if (Separated(u2, d, u1, v1, hx1, hz1, u2, v2, hx2, hz2)) return false;
        if (Separated(v2, d, u1, v1, hx1, hz1, u2, v2, hx2, hz2)) return false;
        return true;
    }

    private bool HasPlacementOverlap(Vector3 pos, float yaw, BuildKind kind)
    {
        if (kind is BuildKind.Workbench or BuildKind.Turret)
        {
            float hx = kind == BuildKind.Workbench ? 0.82f : 0.48f;
            float hz = kind == BuildKind.Workbench ? 0.44f : 0.48f;
            float hTop = pos.Y + (kind == BuildKind.Workbench ? 0.96f : 1.72f);
            var c1 = new Vector2(pos.X, pos.Z);

            foreach (var st in Structures)
            {
                switch (st.Kind)
                {
                    case BuildKind.Wall:
                        if (pos.Y < st.Position.Y + 2.65f && hTop > st.Position.Y + 0.04f &&
                            ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X, st.Position.Z), st.Yaw, 1.78f, 0.14f))
                            return true;
                        break;

                    case BuildKind.Doorway:
                        if (pos.Y < st.Position.Y + 2.65f && hTop > st.Position.Y + 0.04f)
                        {
                            float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                            if (ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X - 1.22f * c, st.Position.Z + 1.22f * s), st.Yaw, 0.56f, 0.14f))
                                return true;
                            if (ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X + 1.22f * c, st.Position.Z - 1.22f * s), st.Yaw, 0.56f, 0.14f))
                                return true;
                        }
                        break;

                    case BuildKind.Door:
                        if (pos.Y < st.Position.Y + 2.15f && hTop > st.Position.Y + 0.04f &&
                            ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X, st.Position.Z), st.Yaw, 0.64f, 0.22f))
                            return true;
                        break;

                    case BuildKind.Workbench:
                        if (pos.Y < st.Position.Y + 1.00f && hTop > st.Position.Y - 0.05f &&
                            ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X, st.Position.Z), st.Yaw, 0.84f, 0.46f))
                            return true;
                        break;

                    case BuildKind.Turret:
                        if (pos.Y < st.Position.Y + 1.75f && hTop > st.Position.Y - 0.05f &&
                            ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X, st.Position.Z), st.Yaw, 0.48f, 0.48f))
                            return true;
                        break;

                    case BuildKind.Stairs:
                        if (pos.Y < st.Position.Y + 2.55f && hTop > st.Position.Y + 0.08f &&
                            ObbOverlap2D(c1, yaw, hx, hz, new Vector2(st.Position.X, st.Position.Z), st.Yaw, 1.55f, 1.55f))
                            return true;
                        break;
                }
            }

            foreach (var tr in Trees)
            {
                float r = tr.Cooldown > 0f ? 0.42f * tr.Scale : 0.40f * tr.Scale;
                if (ObbOverlap2D(c1, yaw, hx, hz, new Vector2(tr.Position.X, tr.Position.Z), 0f, r, r))
                    return true;
            }
            foreach (var ore in OreNodes)
            {
                if (ore.Collected) continue;
                if (ObbOverlap2D(c1, yaw, hx, hz, new Vector2(ore.Position.X, ore.Position.Z), 0f, 1.05f, 1.05f))
                    return true;
            }
            return false;
        }

        return false;
    }

    private static float RayPointDistance(Vector3 origin, Vector3 dir, Vector3 pt, float minProj = 1.0f, float maxProj = 9.0f)
    {
        Vector3 toPt = pt - origin;
        float proj = Vector3.Dot(toPt, dir);
        if (proj < minProj || proj > maxProj) return float.MaxValue;
        return Vector3.Distance(origin + dir * proj, pt);
    }

    private bool HasNearbyWallSupport(Vector3 tileCenter, float floorTopY)
    {
        foreach (var st in Structures)
        {
            if (st.OwnerId != 0) continue;
            if (st.Kind is not (BuildKind.Wall or BuildKind.Doorway)) continue;
            if (MathF.Abs(st.Position.Y - floorTopY) > 0.35f) continue;
            float dx = st.Position.X - tileCenter.X;
            float dz = st.Position.Z - tileCenter.Z;
            if (dx * dx + dz * dz <= 2.15f * 2.15f) return true;
        }
        return false;
    }

    private bool HasDuplicateStructure(Vector3 pos, BuildKind kind)
    {
        foreach (var st in Structures)
        {
            if (Vector3.Distance(st.Position, pos) >= 0.45f) continue;
            if (st.Kind == kind) return true;
            if ((kind is BuildKind.Wall or BuildKind.Doorway) && (st.Kind is BuildKind.Wall or BuildKind.Doorway)) return true;
        }
        return false;
    }

    private void UpdateBuildPreviewAndTarget()
    {
        Vector3 eye = EyePosition;
        Vector3 dir = LookDirection3D;
        var (rawTarget, rawNormal, hitStruct) = RaycastBuildSurface(7.5f);
        BuildKind previewKind = HoldingTurret
            ? BuildKind.Turret
            : (HoldingDoor
                ? BuildKind.Door
                : (HoldingWorkbench ? BuildKind.Workbench : ActiveBlueprint.Kind));
        float px = rawTarget.X;
        float pz = rawTarget.Z;
        float py = rawTarget.Y;
        float yaw = BuildRotation;
        bool snappedToFoundation = false;
        bool snappedToDoorway = false;
        bool ceilingSupported = false;

        if (HoldingPlan && previewKind == BuildKind.Foundation)
        {
            float bestDist = 5.4f;
            foreach (var f in Structures)
            {
                if (f.Kind != BuildKind.Foundation || f.OwnerId != 0) continue;
                float c = MathF.Cos(f.Yaw), s = MathF.Sin(f.Yaw);
                ReadOnlySpan<(float ox, float oz)> dirs = [(3.6f, 0f), (-3.6f, 0f), (0f, 3.6f), (0f, -3.6f)];
                foreach (var (ox, oz) in dirs)
                {
                    float sx = f.Position.X + ox * c + oz * s;
                    float sz = f.Position.Z - ox * s + oz * c;
                    float d = MathF.Sqrt((rawTarget.X - sx) * (rawTarget.X - sx) + (rawTarget.Z - sz) * (rawTarget.Z - sz));
                    if (d < bestDist)
                    {
                        bestDist = d;
                        px = sx;
                        pz = sz;
                        py = MathF.Max(f.Position.Y, GetTerrainHeight(sx, sz));
                        yaw = f.Yaw;
                    }
                }
            }
        }
        else if (HoldingPlan && previewKind is BuildKind.Wall or BuildKind.Doorway)
        {
            float bestRay = 2.6f;
            foreach (var f in Structures)
            {
                if (f.OwnerId != 0 || f.Kind is not (BuildKind.Foundation or BuildKind.Ceiling)) continue;
                float floorTop = f.Position.Y + (f.Kind == BuildKind.Foundation ? 0.44f : 0.24f);
                float c = MathF.Cos(f.Yaw), s = MathF.Sin(f.Yaw);
                ReadOnlySpan<(float ox, float oz, float edgeYaw)> edges =
                [
                    (0f, 1.8f, 0f),
                    (0f, -1.8f, MathF.PI),
                    (1.8f, 0f, MathF.PI * 0.5f),
                    (-1.8f, 0f, -MathF.PI * 0.5f)
                ];
                foreach (var (ox, oz, ey) in edges)
                {
                    float sx = f.Position.X + ox * c + oz * s;
                    float sz = f.Position.Z - ox * s + oz * c;
                    float rd = RayPointDistance(eye, dir, new Vector3(sx, floorTop + 1.35f, sz));
                    if (rd < bestRay)
                    {
                        bestRay = rd;
                        px = sx;
                        pz = sz;
                        py = floorTop;
                        yaw = f.Yaw + ey;
                        snappedToFoundation = true;
                    }
                }
            }
        }
        else if (HoldingPlan && previewKind == BuildKind.Ceiling)
        {
            float bestRay = 2.8f;
            foreach (var f in Structures)
            {
                if (f.OwnerId != 0) continue;
                if (f.Kind is BuildKind.Foundation or BuildKind.Ceiling)
                {
                    float floorTop = f.Position.Y + (f.Kind == BuildKind.Foundation ? 0.44f : 0.24f);
                    float ceilY = floorTop + 2.70f;
                    float rd = RayPointDistance(eye, dir, new Vector3(f.Position.X, ceilY, f.Position.Z));
                    if (rd < bestRay && HasNearbyWallSupport(f.Position, floorTop))
                    {
                        bestRay = rd;
                        px = f.Position.X;
                        pz = f.Position.Z;
                        py = ceilY;
                        yaw = f.Yaw;
                        snappedToFoundation = true;
                        ceilingSupported = true;
                    }
                }

                if (f.Kind == BuildKind.Ceiling)
                {
                    float c = MathF.Cos(f.Yaw), s = MathF.Sin(f.Yaw);
                    ReadOnlySpan<(float ox, float oz)> dirs = [(3.6f, 0f), (-3.6f, 0f), (0f, 3.6f), (0f, -3.6f)];
                    foreach (var (ox, oz) in dirs)
                    {
                        float sx = f.Position.X + ox * c + oz * s;
                        float sz = f.Position.Z - ox * s + oz * c;
                        float rd = RayPointDistance(eye, dir, new Vector3(sx, f.Position.Y, sz));
                        if (rd < bestRay)
                        {
                            bestRay = rd;
                            px = sx;
                            pz = sz;
                            py = f.Position.Y;
                            yaw = f.Yaw;
                            snappedToFoundation = true;
                            ceilingSupported = true;
                        }
                    }
                }
            }
        }
        else if (HoldingPlan && previewKind == BuildKind.Stairs)
        {
            float bestRay = 3.0f;
            foreach (var f in Structures)
            {
                if (f.OwnerId != 0 || f.Kind is not (BuildKind.Foundation or BuildKind.Ceiling)) continue;
                float floorTop = f.Position.Y + (f.Kind == BuildKind.Foundation ? 0.45f : 0.24f);
                float rd = RayPointDistance(eye, dir, new Vector3(f.Position.X, floorTop + 1.1f, f.Position.Z));
                if (rd < bestRay)
                {
                    bestRay = rd;
                    px = f.Position.X;
                    pz = f.Position.Z;
                    py = floorTop;
                    float stepRot = MathF.Round(BuildRotation / (MathF.PI * 0.5f)) * (MathF.PI * 0.5f);
                    yaw = f.Yaw + stepRot;
                    snappedToFoundation = true;
                }
            }
        }
        else if (HoldingDoor)
        {
            float bestDist = 4.6f;
            foreach (var dw in Structures)
            {
                if (dw.Kind != BuildKind.Doorway || dw.OwnerId != 0) continue;
                float d = MathF.Sqrt((rawTarget.X - dw.Position.X) * (rawTarget.X - dw.Position.X) + (rawTarget.Z - dw.Position.Z) * (rawTarget.Z - dw.Position.Z));
                if (d < bestDist)
                {
                    bestDist = d;
                    px = dw.Position.X;
                    pz = dw.Position.Z;
                    py = dw.Position.Y;
                    yaw = dw.Yaw;
                    snappedToDoorway = true;
                    snappedToFoundation = true;
                }
            }
        }
        else if (HoldingTurret || HoldingWorkbench)
        {
            // При попадании луча в стену/косяк дома мягко сдвигаем точку вдоль нормали внутрь комнаты
            if (hitStruct != null && MathF.Abs(rawNormal.Y) < 0.45f)
            {
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                float hx = HoldingWorkbench ? 0.84f : 0.50f;
                float hz = HoldingWorkbench ? 0.46f : 0.50f;
                float projN = MathF.Abs(rawNormal.X * c - rawNormal.Z * s) * hx + MathF.Abs(rawNormal.X * s + rawNormal.Z * c) * hz;
                float pushBack = projN + 0.08f;
                px += rawNormal.X * pushBack;
                pz += rawNormal.Z * pushBack;
            }

            if (hitStruct is { OwnerId: 0, Kind: BuildKind.Foundation or BuildKind.Ceiling } directFloor &&
                MathF.Abs(rawNormal.Y) > 0.65f)
            {
                py = directFloor.Position.Y + (directFloor.Kind == BuildKind.Foundation ? 0.45f : 0.24f);
                snappedToFoundation = true;
            }
            else if (FindSupportingFloor(px, pz, rawTarget.Y) is { } f && f.OwnerId == 0)
            {
                py = f.Position.Y + (f.Kind == BuildKind.Foundation ? 0.45f : 0.24f);
                snappedToFoundation = true;
            }
        }

        BuildPreviewPos = new Vector3(px, py, pz);
        BuildPreviewYaw = yaw;
        BuildBlockedReason = null;

        var targetIsl = FindIslandAt(px, pz);
        if (targetIsl == null)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Нужен свой остров";
        }
        else if (targetIsl.OwnerId > 0)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Чужая территория";
        }
        else if (PlayerHomeIslandId != -1 && targetIsl.Id != PlayerHomeIslandId)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Свой остров уже выбран";
        }
        else if (HoldingDoor && !snappedToDoorway)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Нужен дверной проём";
        }
        else if (HoldingPlan && previewKind == BuildKind.Ceiling && !ceilingSupported)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Нужна стена под потолок";
        }
        else if (previewKind != BuildKind.Foundation && !snappedToFoundation)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Нужен фундамент";
        }
        else if (HasDuplicateStructure(BuildPreviewPos, previewKind))
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Здесь уже построено";
        }
        else if (HasPlacementOverlap(BuildPreviewPos, yaw, previewKind))
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Мешает стена или объект";
        }
        else if (HoldingPlan && Inv.WoodCount < ActiveBlueprint.TwigWoodCost)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = $"Нужно {ActiveBlueprint.TwigWoodCost} дер.";
        }
        else if (HoldingTurret && Inv.Belt[Inv.ActiveBeltSlot].Count <= 0)
        {
            BuildPreviewValid = false;
            BuildBlockedReason = "Нет турели";
        }
        else
        {
            BuildPreviewValid = true;
        }

        // Прицел на постройку (для Киянки) и на бота
        TargetedStructureIdx = -1;
        if (HoldingHammer)
        {
            float bestScore = float.MaxValue;
            for (int i = 0; i < Structures.Count; i++)
            {
                var st = Structures[i];
                Vector3 center = st.Position + new Vector3(0f, 0.8f, 0f);
                float d = Vector3.Distance(eye, center);
                if (d > 8.0f) continue;
                Vector3 toObj = Vector3.Normalize(center - eye);
                float dot = Vector3.Dot(dir, toObj);
                if (dot < 0.72f) continue;
                float score = d * (1.2f - dot);
                if (score < bestScore)
                {
                    bestScore = score;
                    TargetedStructureIdx = i;
                }
            }
        }

        TargetedBot = null;
        float bestBotDist = 28f;
        foreach (var bot in Bots)
        {
            if (bot.Dead) continue;
            Vector3 center = bot.Position + new Vector3(0f, 1.1f, 0f);
            float d = Vector3.Distance(eye, center);
            if (d > bestBotDist) continue;
            float dot = Vector3.Dot(dir, Vector3.Normalize(center - eye));
            if (dot > 0.96f)
            {
                bestBotDist = d;
                TargetedBot = bot;
            }
        }

        // Обновление полоски HP цели под прицелом (дерево / руда / чужая постройка)
        TargetInfoLabel = null;
        TargetInfoHp = 0f;
        TargetInfoMaxHp = 0f;
        if (TargetedBot == null && !UiOpen)
        {
            var (aimOre, aimTree, _) = FindAimedResource(4.5f);
            if (aimOre != null)
            {
                TargetInfoLabel = aimOre.IsCrystal ? "Кристальная жила" : "Каменная жила";
                TargetInfoHp = aimOre.Health;
                TargetInfoMaxHp = aimOre.MaxHealth;
            }
            else if (aimTree != null)
            {
                TargetInfoLabel = "Сосна";
                TargetInfoHp = aimTree.Health;
                TargetInfoMaxHp = aimTree.MaxHealth;
            }
            else
            {
                for (int i = 0; i < Structures.Count; i++)
                {
                    var st = Structures[i];
                    if (st.OwnerId == 0 && st.Health >= st.MaxHealth) continue;
                    if (st.OwnerId == 2) continue;
                    Vector3 center = st.Position + new Vector3(0f, 0.9f, 0f);
                    float d = Vector3.Distance(eye, center);
                    if (d > 6.5f) continue;
                    if (Vector3.Dot(dir, Vector3.Normalize(center - eye)) > 0.88f)
                    {
                        TargetInfoLabel = st.OwnerId != 0 ? "Чужая постройка" : "Прочность";
                        TargetInfoHp = st.Health;
                        TargetInfoMaxHp = st.MaxHealth;
                        break;
                    }
                }
            }
        }
    }

    private void UpdateContextHint()
    {
        ContextHint = null;
        var aimed = FindAimedInteractable();
        if (aimed.Kind != InteractKind.None)
        {
            ContextHint = aimed.Prompt;
            return;
        }

        if ((HoldingPlan || HoldingDoor || HoldingTurret || HoldingWorkbench) && !BuildPreviewValid)
        {
            ContextHint = BuildBlockedReason;
        }
        else if (HoldingHammer && TargetedStructureIdx >= 0)
        {
            var st = Structures[TargetedStructureIdx];
            if (st.OwnerId != 0)
                ContextHint = st.Kind == BuildKind.Workbench ? "Общий верстак" : "Чужая постройка";
            else if (st.Health < st.MaxHealth - 1f)
                ContextHint = $"Ремонт (5 рес.) · {(int)st.Health}/{(int)st.MaxHealth}";
            else if (st.Kind is BuildKind.Turret or BuildKind.Door or BuildKind.Workbench)
                ContextHint = st.Kind == BuildKind.Turret ? "Турель · [X] Снять" : (st.Kind == BuildKind.Door ? "Дверь · [X] Снять" : "Верстак · [X] Снять");
            else if (st.Tier == BuildTier.Twig)
                ContextHint = "Каркас · 25 дер. -> Дерево";
            else if (st.Tier == BuildTier.Wood)
                ContextHint = "Дерево · 35 кам. -> Камень";
            else
                ContextHint = "Камень";
        }
    }
}
