using System.Numerics;

namespace IslandsGame.Core;

public sealed class InventorySystem
{
    public const int InventorySize = 24;
    public const int BeltSize = 6;

    public static readonly Dictionary<ItemId, ItemDef> ItemDefs = new()
    {
        [ItemId.None] = new(ItemId.None, "Пусто", "", 0, false, Vector4.Zero),
        [ItemId.Wood] = new(ItemId.Wood, "Дерево", "ДЕР", 1000, false, new(0.56f, 0.36f, 0.20f, 1f)),
        [ItemId.Stone] = new(ItemId.Stone, "Камень", "КАМ", 1000, false, new(0.46f, 0.50f, 0.56f, 1f)),
        [ItemId.Crystal] = new(ItemId.Crystal, "Кристалл", "КРИС", 100, false, new(0.16f, 0.62f, 0.88f, 1f)),
        [ItemId.StonePick] = new(ItemId.StonePick, "Каменная кирка", "КИРК", 1, true, new(0.46f, 0.52f, 0.58f, 1f)),
        [ItemId.BuildingPlan] = new(ItemId.BuildingPlan, "План стройки", "ПЛАН", 1, true, new(0.22f, 0.48f, 0.78f, 1f)),
        [ItemId.Hammer] = new(ItemId.Hammer, "Киянка", "КИЯН", 1, true, new(0.76f, 0.40f, 0.18f, 1f)),
        [ItemId.AutoTurret] = new(ItemId.AutoTurret, "Авто-турель", "ТУР", 5, false, new(0.24f, 0.56f, 0.38f, 1f)),
        [ItemId.WoodDoor] = new(ItemId.WoodDoor, "Деревянная дверь", "ДВЕР", 4, false, new(0.64f, 0.40f, 0.22f, 1f)),
        [ItemId.HuntingBow] = new(ItemId.HuntingBow, "Охотничий лук", "ЛУК", 1, true, new(0.70f, 0.50f, 0.24f, 1f)),
        [ItemId.Bandage] = new(ItemId.Bandage, "Бинт", "БИНТ", 10, false, new(0.84f, 0.86f, 0.88f, 1f)),
        [ItemId.CrystalBomb] = new(ItemId.CrystalBomb, "Кристальная бомба", "БОМБ", 5, false, new(0.24f, 0.84f, 0.98f, 1f)),
        [ItemId.ResearchBench] = new(ItemId.ResearchBench, "Верстак", "ВЕРС", 2, false, new(0.55f, 0.42f, 0.26f, 1f)),
        [ItemId.BoatMotor] = new(ItemId.BoatMotor, "Лодочный мотор", "МОТ", 2, false, new(0.32f, 0.48f, 0.62f, 1f)),
        [ItemId.FuelCan] = new(ItemId.FuelCan, "Канистра топлива", "ТОПЛ", 5, false, new(0.78f, 0.22f, 0.20f, 1f)),
        [ItemId.Revolver] = new(ItemId.Revolver, "Револьвер", "РЕВ", 1, true, new(0.45f, 0.46f, 0.50f, 1f)),
        [ItemId.Scrap] = new(ItemId.Scrap, "Металлолом", "ЛОМ", 500, false, new(0.58f, 0.52f, 0.44f, 1f)),
    };

    public static readonly CraftRecipe[] CraftRecipes =
    [
        new(ItemId.BuildingPlan, 1, "План строительства", 20, 0, 0, 1.2f),
        new(ItemId.Hammer, 1, "Киянка", 50, 0, 0, 1.5f),
        new(ItemId.StonePick, 1, "Каменная кирка", 30, 20, 0, 1.8f),
        new(ItemId.WoodDoor, 1, "Деревянная дверь", 35, 0, 0, 1.4f),
        new(ItemId.HuntingBow, 1, "Охотничий лук", 45, 15, 0, 2.0f),
        new(ItemId.Bandage, 1, "Бинт (+35 HP)", 15, 0, 0, 1.0f),
        new(ItemId.ResearchBench, 1, "Верстак", 40, 25, 0, 2.0f),
        new(ItemId.Revolver, 1, "Револьвер", 20, 35, 1, 2.4f),
        new(ItemId.AutoTurret, 1, "Авто-турель", 0, 40, 2, 2.5f),
        new(ItemId.CrystalBomb, 1, "Кристальная бомба", 25, 35, 1, 2.2f),
        new(ItemId.FuelCan, 1, "Канистра топлива", 15, 25, 1, 2.0f),
        new(ItemId.BoatMotor, 1, "Лодочный мотор", 30, 60, 3, 3.2f),
    ];

    public static readonly ResearchEntry[] ResearchTree =
    [
        new(ItemId.Revolver, "Револьвер", 25, "Огнестрел средней дистанции"),
        new(ItemId.AutoTurret, "Авто-турель", 30, "Охраняет базу и отстреливает врагов"),
        new(ItemId.CrystalBomb, "Кристальная бомба", 35, "Взрывчатка против стен и дверей"),
        new(ItemId.FuelCan, "Канистра топлива", 20, "Топливо для лодки побега"),
        new(ItemId.BoatMotor, "Лодочный мотор", 45, "Двигатель для побега с острова"),
    ];

    public ItemSlot[] Inventory { get; } = new ItemSlot[InventorySize];
    public ItemSlot[] Belt { get; } = new ItemSlot[BeltSize];
    public int ActiveBeltSlot { get; set; }
    public List<CraftQueueEntry> CraftQueue { get; } = [];
    public HashSet<ItemId> UnlockedResearch { get; } = [];

    // Состояние перетаскивания мышкой (зажал и перетянул)
    public (bool IsBelt, int Index)? DragSource;

    public ItemId HeldItem => Belt[ActiveBeltSlot].Item;
    public int WoodCount => GetTotalCount(ItemId.Wood);
    public int StoneCount => GetTotalCount(ItemId.Stone);
    public int CrystalCount => GetTotalCount(ItemId.Crystal);
    public int ScrapCount => GetTotalCount(ItemId.Scrap);

    public InventorySystem() => ResetStarterLoot();

    public void ResetStarterLoot()
    {
        Array.Clear(Inventory);
        Array.Clear(Belt);
        CraftQueue.Clear();
        UnlockedResearch.Clear();
        ActiveBeltSlot = 0;
        DragSource = null;

        Belt[0] = new ItemSlot { Item = ItemId.StonePick, Count = 1 };
        Belt[1] = new ItemSlot { Item = ItemId.Bandage, Count = 2 };
        Inventory[0] = new ItemSlot { Item = ItemId.Wood, Count = 140 };
        Inventory[1] = new ItemSlot { Item = ItemId.Stone, Count = 60 };
        Inventory[2] = new ItemSlot { Item = ItemId.Crystal, Count = 2 };
        Inventory[3] = new ItemSlot { Item = ItemId.Scrap, Count = 20 };
    }

    public static bool RequiresResearch(ItemId item)
    {
        for (int i = 0; i < ResearchTree.Length; i++)
            if (ResearchTree[i].Target == item) return true;
        return false;
    }

    public bool IsUnlocked(ItemId item)
        => !RequiresResearch(item) || UnlockedResearch.Contains(item);

    public bool TryResearch(int researchIdx, out string message)
    {
        if (researchIdx < 0 || researchIdx >= ResearchTree.Length)
        {
            message = "";
            return false;
        }
        var entry = ResearchTree[researchIdx];
        if (UnlockedResearch.Contains(entry.Target))
        {
            message = $"{entry.Name} уже открыто";
            return false;
        }
        if (ScrapCount < entry.ScrapCost)
        {
            message = $"Нужно {entry.ScrapCost} лома";
            return false;
        }
        Consume(ItemId.Scrap, entry.ScrapCost);
        UnlockedResearch.Add(entry.Target);
        message = $"Открыто: {entry.Name}";
        return true;
    }

    public int GetTotalCount(ItemId id)
    {
        if (id == ItemId.None) return 0;
        int sum = 0;
        for (int i = 0; i < Belt.Length; i++)
            if (Belt[i].Item == id) sum += Belt[i].Count;
        for (int i = 0; i < Inventory.Length; i++)
            if (Inventory[i].Item == id) sum += Inventory[i].Count;
        return sum;
    }

    public bool CanAfford(CraftRecipe r)
        => IsUnlocked(r.Output) && WoodCount >= r.WoodCost && StoneCount >= r.StoneCost && CrystalCount >= r.CrystalCost;

    public bool Consume(ItemId id, int amount)
    {
        if (amount <= 0) return true;
        if (GetTotalCount(id) < amount) return false;

        int rem = amount;
        for (int i = 0; i < Inventory.Length && rem > 0; i++)
        {
            if (Inventory[i].Item != id) continue;
            int take = Math.Min(rem, Inventory[i].Count);
            Inventory[i].Count -= take;
            rem -= take;
            if (Inventory[i].Count <= 0) Inventory[i] = default;
        }
        for (int i = 0; i < Belt.Length && rem > 0; i++)
        {
            if (Belt[i].Item != id) continue;
            int take = Math.Min(rem, Belt[i].Count);
            Belt[i].Count -= take;
            rem -= take;
            if (Belt[i].Count <= 0) Belt[i] = default;
        }
        return true;
    }

    public bool Give(ItemId id, int amount, bool preferBelt = false)
    {
        if (id == ItemId.None || amount <= 0) return false;
        int maxStack = ItemDefs[id].MaxStack;
        int rem = amount;

        void FillExisting(ItemSlot[] arr)
        {
            for (int i = 0; i < arr.Length && rem > 0; i++)
            {
                if (arr[i].Item == id && arr[i].Count < maxStack)
                {
                    int add = Math.Min(rem, maxStack - arr[i].Count);
                    arr[i].Count += add;
                    rem -= add;
                }
            }
        }

        void FillEmpty(ItemSlot[] arr)
        {
            for (int i = 0; i < arr.Length && rem > 0; i++)
            {
                if (arr[i].IsEmpty)
                {
                    int add = Math.Min(rem, maxStack);
                    arr[i] = new ItemSlot { Item = id, Count = add };
                    rem -= add;
                }
            }
        }

        if (preferBelt)
        {
            FillExisting(Belt);
            FillExisting(Inventory);
            FillEmpty(Belt);
            FillEmpty(Inventory);
        }
        else
        {
            FillExisting(Inventory);
            FillExisting(Belt);
            FillEmpty(Inventory);
            FillEmpty(Belt);
        }

        return rem < amount;
    }

    public bool StartCraft(int recipeIdx, out string message)
    {
        if (recipeIdx < 0 || recipeIdx >= CraftRecipes.Length)
        {
            message = "";
            return false;
        }
        var rec = CraftRecipes[recipeIdx];
        if (!IsUnlocked(rec.Output))
        {
            message = "Не изучено";
            return false;
        }
        if (WoodCount < rec.WoodCost || StoneCount < rec.StoneCost || CrystalCount < rec.CrystalCost)
        {
            message = $"Не хватает ресурсов для: {rec.Name}";
            return false;
        }

        Consume(ItemId.Wood, rec.WoodCost);
        Consume(ItemId.Stone, rec.StoneCost);
        Consume(ItemId.Crystal, rec.CrystalCost);
        CraftQueue.Add(new CraftQueueEntry { Recipe = rec, Remaining = rec.CraftSeconds });
        message = $"Крафт: {rec.Name}";
        return true;
    }

    public ItemSlot? UpdateCraftQueue(float dt)
    {
        if (CraftQueue.Count == 0) return null;
        var head = CraftQueue[0];
        head.Remaining -= dt;
        if (head.Remaining > 0f) return null;

        CraftQueue.RemoveAt(0);
        Give(head.Recipe.Output, head.Recipe.OutputCount, preferBelt: true);
        return new ItemSlot { Item = head.Recipe.Output, Count = head.Recipe.OutputCount };
    }

    public void BeginDrag(bool isBelt, int index)
    {
        var slot = isBelt ? Belt[index] : Inventory[index];
        if (!slot.IsEmpty)
            DragSource = (isBelt, index);
    }

    public void DropOnSlot(bool targetBelt, int targetIdx)
    {
        if (DragSource is not { } src) return;
        DragSource = null;

        if (src.IsBelt == targetBelt && src.Index == targetIdx)
            return;

        ref ItemSlot a = ref (src.IsBelt ? ref Belt[src.Index] : ref Inventory[src.Index]);
        ref ItemSlot b = ref (targetBelt ? ref Belt[targetIdx] : ref Inventory[targetIdx]);

        if (!a.IsEmpty && a.Item == b.Item)
        {
            int max = ItemDefs[a.Item].MaxStack;
            int move = Math.Min(a.Count, max - b.Count);
            if (move > 0)
            {
                b.Count += move;
                a.Count -= move;
                if (a.Count <= 0) a = default;
                return;
            }
        }
        (a, b) = (b, a);
    }

    public void CancelDrag() => DragSource = null;
}
