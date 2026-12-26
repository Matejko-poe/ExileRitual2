using System.Drawing;
using System.Windows.Forms;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace ExileRitual;

public class ExileRitualSettings : ISettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(false);

    public bool ShowTributePanel = true;
    public bool ShowFavourPanel = true;
    public bool ShowDeferredPanel = true;
    public bool ShowStatusBanner = true;
    public bool ShowAudienceBar = true;
    public float BannerScale = 1.4f;
    public bool ShowCostStamps = true;
    public bool ShowHighlights = true;
    public bool ShowColumnHeaders = true;
    public bool ShowTotalDeferCost = true;
    public bool SortByValue = true;

    public bool ShowColName = true;
    public bool ShowColCost = true;
    public bool ShowColState = true;
    public bool ShowColValue = true;

    public bool AnchorFavourPanel = true;
    public bool AnchorDeferredPanel = true;

    public int TributeX = -1;
    public int TributeY = -1;
    public float TributeScale = 2f;

    public int PanelX = 1200;
    public int PanelY = 400;
    public int PanelW = 420;
    public float PanelScale = 1f;

    public int DeferredX = 1200;
    public int DeferredY = 900;
    public int DeferredW = 520;
    public float DeferredScale = 1f;

    public bool ShowMapIcons = true;

    public string RitualIconSheet = "Game";
    public int RitualIconIndex = (int)MapIconsIndex.RitualRune;
    public int RitualIconSize = 24;
    public Color RitualIconTint = Color.White;

    public string RitualDoneIconSheet = "Game";
    public int RitualDoneIconIndex = (int)MapIconsIndex.RitualRuneFinished;
    public int RitualDoneIconSize = 24;
    public Color RitualDoneIconTint = Color.White;

    public float CostScale = 1.2f;
    public int HighlightThickness = 2;

    public Color Background = Color.FromArgb(160, 0, 0, 0);
    public Color Border = Color.FromArgb(120, 120, 220, 255);
    public Color CostColor = Color.FromArgb(255, 255, 220, 90);
    public Color CostColorUnaffordable = Color.FromArgb(255, 235, 80, 80);
    public Color HighlightColor = Color.FromArgb(255, 90, 220, 120);
    public Color TributeBackground = Color.FromArgb(160, 0, 0, 0);
    public Color TributeBorder = Color.FromArgb(120, 120, 220, 255);
    public Color TributeTextColor = Color.FromArgb(255, 255, 255, 255);

    public float TributeBorderThickness = 1f;
    public float TributeRounding = 4f;

    public float MinDeferValue = 75f;
    public float MinBuyValue = 75f;
    public bool PatientDevotion = true;

    public AutomationSettings Automation = new AutomationSettings();

    public float ExaltedPerChaos = 10f;
    public float ExaltedPerDivine = 300f;
}

public enum RitualInputMode
{
    Humanized,
    Instant,
}

public enum RitualFinishAction
{
    Stop,
    OfferToKing,
}

public class AutomationSettings
{
    public HotkeyNodeV2 AutoDeferKey = new HotkeyNodeV2(Keys.F6);
    public RitualInputMode InputMode = RitualInputMode.Instant;
    public int InstantDelayMin = 75;
    public int InstantDelayMax = 225;
    public bool AllowRerolls = false;
    public bool SaveTributeForRerolls = false;
    public bool UseOfferedTribute = true;
    public float ReservePercent = 75f;
    public int RerollBaseCost = 1000;
    public RitualFinishAction OnFinish = RitualFinishAction.Stop;
    public bool PlayStopItemSound = true;
    public float StopItemSoundVolume = 1f;
    public int MaxCycles = 20;
    public string StopItems = "Mageblood\nHeadhunter\nKalandra's Touch";
    public float HumanizerSpeed = 100f;
}

