using System.Numerics;

namespace IslandsGame.Core;

public enum AtmospherePreset { Noon = 0, Golden = 1, Storm = 2 }

public enum ItemId
{
    None = 0,
    Wood = 1,
    Stone = 2,
    Crystal = 3,
    StonePick = 4,
    BuildingPlan = 5,
    Hammer = 6,
    AutoTurret = 7,
    WoodDoor = 8,
    HuntingBow = 9,
    Bandage = 10,
    CrystalBomb = 11,
    ResearchBench = 12,
    BoatMotor = 13,
    FuelCan = 14,
    Revolver = 15,
    Scrap = 16
}

public enum BuildKind
{
    Foundation = 0,
    Wall = 1,
    Doorway = 2,
    Ceiling = 3,
    Turret = 4,
    Door = 5,
    Stairs = 6,
    Workbench = 7
}

public enum BuildTier
{
    Twig = 0,
    Wood = 1,
    Stone = 2
}

public readonly record struct ItemDef(
    ItemId Id,
    string Name,
    string ShortTag,
    int MaxStack,
    bool IsTool,
    Vector4 IconColor
);

public readonly record struct CraftRecipe(
    ItemId Output,
    int OutputCount,
    string Name,
    int WoodCost,
    int StoneCost,
    int CrystalCost,
    float CraftSeconds
);

public readonly record struct BuildBlueprint(
    BuildKind Kind,
    string Name,
    int TwigWoodCost
);

public readonly record struct ResearchEntry(
    ItemId Target,
    string Name,
    int ScrapCost,
    string Hint
);

public struct ItemSlot
{
    public ItemId Item;
    public int Count;
    public readonly bool IsEmpty => Item == ItemId.None || Count <= 0;
}

public sealed class CraftQueueEntry
{
    public required CraftRecipe Recipe;
    public float Remaining;
}

public sealed class Island
{
    public int Id;
    public Vector3 Center;
    public float Radius;
    public float Angle;
    /// <summary>-1 = свободен, 0 = твой остров (красный флаг), 1 = занят другим игроком</summary>
    public int OwnerId = -1;
}

public sealed class TreeProp
{
    public Vector3 Position;
    public float Scale;
    public float YawDeg;
    public float Cooldown;
    public float Health = 100f;
    public float MaxHealth = 100f;
    public float HitShake;
}

public record struct RockProp(Vector3 Position, Vector3 Scale, float YawRad);

public sealed class OreNode
{
    public Vector3 Position;
    public bool IsCrystal;
    public bool Collected;
    public float RespawnTimer;
    public float Health = 100f;
    public float MaxHealth = 100f;
    public float HitShake;
}

public sealed class PlacedStructure
{
    public BuildKind Kind;
    public BuildTier Tier;
    public int IslandId;
    public int OwnerId; // 0 = игрок, 1 = соперник
    public Vector3 Position;
    public float Yaw;
    public float Health;
    public float MaxHealth;
    public bool IsOpen;
    public float AimYaw;
    public float FireCooldown;
}

public sealed class BotAgent
{
    public int Id;
    public int HomeIslandId;
    public Vector3 Position;
    public float Yaw;
    public float Health = 100f;
    public float MaxHealth = 100f;
    public float WalkCycle;
    public float AttackCooldown;
    public float SwingTimer;
    public bool Dead;
    public float RespawnTimer;
    public float HitFlash;
}

public sealed class Projectile
{
    public Vector3 Position;
    public Vector3 Velocity;
    public int OwnerId; // 0 = игрок/турель игрока, 1 = враг
    public float Damage;
    public float Life;
    public bool IsArrow;
}

public sealed class LootBag
{
    public Vector3 Position;
    public int Wood;
    public int Stone;
    public int Crystal;
    public int Scrap;
    public float Life = 90f;
}

public sealed class LootCrate
{
    public Vector3 Position;
    public float Yaw;
    public bool IsRivalChest;
    public bool Looted;
    public float RespawnTimer;
}

public sealed class ExplosiveCharge
{
    public Vector3 Position;
    public float FuseTimer = 2.5f;
}

public enum ParticleMeshKind
{
    Sphere = 0,
    Cube = 1,
    Crystal = 2
}

public enum SoundEventKind
{
    Punch = 0,
    WoodHit = 1,
    StoneHit = 2,
    Notify = 3,
    BowShoot = 4,
    RevolverShoot = 5,
    TurretShoot = 6,
    Explosion = 7,
    Splash = 8,
    Jump = 9,
    Land = 10,
    DoorToggle = 11,
    BuildPlace = 12,
    BandageUse = 13,
    Footstep = 14
}

public readonly record struct SoundEvent(SoundEventKind Kind, Vector3? WorldPos = null, float Gain = 1f);

public sealed class WorldParticle
{
    public Vector3 Position;
    public Vector3 Velocity;
    public Vector3 Color;
    public float Scale;
    public float EndScale;
    public float Life;
    public float MaxLife;
    public float Gravity;
    public float Drag;
    public bool Emissive;
    public ParticleMeshKind Kind;
}

public record struct InputState(
    Vector2 Move,
    Vector2 LookDelta,
    Vector2 MousePos,
    bool MouseLeftDown,
    bool MouseLeftPressed,
    bool MouseLeftReleased,
    bool MouseRightPressed,
    bool Jump,
    bool Sprint,
    bool Gather,
    bool ToggleOverview,
    bool ToggleThirdPerson,
    bool ToggleInvertY,
    bool ToggleInventory,
    bool MapHeld,
    bool RotateBuild,
    bool DemolishBuild,
    bool CycleBuildShape,
    int? SelectBeltSlot,
    int? SetIslandCount,
    AtmospherePreset? SetAtmosphere
);
