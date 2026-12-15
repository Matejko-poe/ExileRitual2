using System.Runtime.InteropServices;
using GameOffsets2.Native;

namespace ExileRitual;

public static class RitualOffsets
{
    // ServerData -> the league context object every encounter hangs off
    public const int ServerDataToContext = 0x60;

    // context -> RitualStateOffsets, 0 when no ritual is running
    public const int ContextToRitual = 0x88C8;

    // InventoryItemView -> the reward's server inventory item id, the offer record key. 0 is never valid
    public const int ItemElementToOfferKey = 0x748;

    // sentinel in RitualOfferRecord.BaseCost meaning the favour is not purchasable aka you deferred it
    public const ushort CostDeferred = 0xFFFF;

    // RitualWindow -> the defer mode on/off toggle button
    public const int WindowToDeferToggle = 0x318;

    // RitualWindow -> the status line, holds the client's own reason text when an action is refused
    public const int WindowToStatusText = 0x340;

    // RitualWindow -> the reroll button. Child 0 is the rerolls-left badge, tooltip carries the cost
    public const int WindowToReroll = 0x358;

    // RitualWindow -> confirm defer in defer mode, offer to the king out of it
    public const int WindowToPrimaryAction = 0x390;

    // VendorInventory -> nonzero byte while defer mode is on
    public const int InventoryToDeferMode = 0x7C8;

    // RitualWindow -> the audience progress bar
    public const int WindowToDeferBar = 0x380;

    // audience bar element -> its fill as a 0..1 float; times the 30000 goal is the tribute offered so far
    public const int DeferBarToFill = 0x308;

    // context -> the offered tribute pool, separate from the ritual state
    public const int ContextToOfferedPool = 0x1B0;

    // offered pool -> tribute offered to the king so far, counts toward the audience goal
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
