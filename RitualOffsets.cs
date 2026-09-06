using System.Runtime.InteropServices;
using GameOffsets2.Native;

namespace ExileRitual;

public static class RitualOffsets
{
    public const int ServerDataToContext = 0x60;
    public const int ContextToRitual = 0x8550;
    public const int ItemElementToOfferKey = 0x748;
    public const ushort CostDeferred = 0xFFFF;
    public const int WindowToDeferToggle = 0x318;
    public const int WindowToStatusText = 0x340;
    public const int WindowToReroll = 0x358;
    public const int WindowToPrimaryAction = 0x390;
    public const int InventoryToDeferMode = 0x7C8;
    public const int WindowToDeferBar = 0x380;
    public const int ContextToOfferedPool = 0x1B0;
    public const int OfferedPoolToTribute = 0x3A50;
}

public enum RitualPrepaidState : byte
{
    None = 0,
    Prepaid = 1,
    PriceIncreasing = 2,
    LastChance = 3,
}

[StructLayout(LayoutKind.Explicit, Pack = 1)]
public struct RitualStateOffsets
{
    [FieldOffset(0x00)] public StdVector Offers;
    [FieldOffset(0x18)] public int Tribute;
}

[StructLayout(LayoutKind.Sequential, Pack = 1, Size = 0xC)]
public struct RitualOfferRecord
{
    public int Key;
    public ushort Cost;
    public ushort BaseCost;
    public byte PrepaidState;
    public byte Selected;
}
