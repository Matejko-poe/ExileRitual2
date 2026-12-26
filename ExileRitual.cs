using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.PoEMemory.Models;
using ExileCore2.Shared;
using ExileCore2.Shared.Cache;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Helpers;
using ExileImGui2;
using GameOffsets2.Native;
using Humanizer;
using Newtonsoft.Json;

namespace ExileRitual;

public readonly record struct FavourRow(
    int Slot, int Key, string Name, Color Colour, int Cost, int BaseCost, RitualPrepaidState PrepaidState,
    int Fee, double Value, bool Flagged, bool CanDefer, bool Selected, bool Offered);

public class DeferredFavour
{
    public string Name { get; set; }
    public int Cost { get; set; }
    public int BaseCost { get; set; }
    public double Value { get; set; }
    public int Defers { get; set; }
    [JsonIgnore] public int Key { get; set; }
}

public class DeferredLedger
{
    public string League { get; set; }
    public List<DeferredFavour> Favours { get; set; } = new List<DeferredFavour>();
}

public partial class ExileRitual : BaseSettingsPlugin<ExileRitualSettings>
{
    private const int MaxTribute = 100000;
    private const int MaxOffers = 256;
    private const float MaxPanelHeight = 2000f;
    private const float AnchorGap = 20f;
    private const string TreasureSound = "exileritual_treasure";

    private string _offer;
    private (string Name, Color Colour, double Raw, bool Ready)[] _favours;
    private readonly Overlay _overlay = new Overlay();

    private FavourRow[] _rows = Array.Empty<FavourRow>();
    private List<NormalInventoryItem> _items;
    private static readonly Dictionary<int, RitualOfferRecord> NoOffers = new();
    private int _tribute;
    private long _ritualStateAddress;
    private int _maxDeferSpend;
    private int _cycle;
    private bool _armed;
    private bool _autoEnded;
    private string _autoStatus = "";
    private string _autoPhase = "";
    private SyncTask<bool> _autoTask;

    private readonly HumanizerConfig _humanCfg = new HumanizerConfig();
    private readonly Random _rng = new Random();
    private HumanInput _human;
    private float _humanSpeed;

    public override bool Initialise()
    {
        GameController.SoundController.PreloadSound(
            TreasureSound, Path.Join(DirectoryFullName, "assets", "treasure.wav"));

        Input.RegisterKey(Settings.Automation.AutoDeferKey.Value);
        Settings.Automation.AutoDeferKey.OnValueChanged =
            () => Input.RegisterKey(Settings.Automation.AutoDeferKey.Value);
        _rerollStatus = new TimeCache<string>(RerollStatus, 250);
        _altars = new TimeCache<(Vector2 Grid, bool Done)[]>(ScanAltars, 1000);
        LoadDeferred();
        LoadStats();
        Graphics.InitImage(MapIconsFile);
        return true;
    }

    private void Arm()
    {
        if (_autoTask != null)
            return;

        _armed = true;
        _autoEnded = false;
        _autoStatus = "started";
        _autoPhase = "STARTED";
        _autoTask = AutoDeferRoutine();
    }

    public override void Tick()
    {
        ApplyHumanizer();

        if (Settings.Automation.AutoDeferKey.PressedOnce())
        {
            if (_armed)
            {
                _armed = false;
                _autoEnded = true;
                _autoStatus = "stopped: manual";
                _autoPhase = "STOPPED";
            }
            else
            {
                Arm();
            }
        }

        if (_armed && Input.GetKeyState(Keys.Escape))
        {
            _armed = false;
            _autoEnded = true;
            _autoStatus = "stopped: escape";
            _autoPhase = "STOPPED";
        }

        var ritual = Ritual();
        _tribute = ritual?.Tribute ?? 0;

        var rows = Array.Empty<FavourRow>();
        _items = null;
        try
        {
            var window = ritual != null ? GameController.IngameState.IngameUi.RitualWindow : null;
            if (window is not { IsVisible: true })
            {
                _offer = null;
            }
            else if (window.Items is { Count: > 0 } items)
            {
                _items = items;
                rows = Rows(items, Offers(ritual.Value.Offers) ?? NoOffers);
            }
        }
        catch (Exception e)
        {
            LogReadFailure($"row build failed - {e.Message}");
            rows = Array.Empty<FavourRow>();
            _items = null;
        }

        _rows = rows;
        _autoStatus = AutoStatus();
        TraceAuto();

        if (_items != null && !_ritualOpen)
        {
            RefreshRates();
            RefreshMapDeferCost();
        }

        _ritualOpen = _items != null;

        if (_items == null)
        {
            ForgetKeys();
        }
        else if (_rows.Length > 0)
        {
            TrackDeferred();
            TrackSeen();
        }

        FlushStats();

        if (_deferredDirty && !_armed && DateTime.UtcNow - _deferredSaved >= TimeSpan.FromSeconds(2))
            SaveDeferred();

        if (_autoTask != null)
            TaskUtils.RunOrRestart(ref _autoTask, () => null);
    }

    public override void Render()
    {
        DrawMapIcons();
        _overlay.Locked = true;
        _overlay.MoveHeld = Input.GetKeyState(Keys.ShiftKey);

        DrawTributePanel(_tribute);

        if (_items != null)
            DrawAnnotations(_items, _rows, _tribute);

        DrawFavourPanel(_rows, _tribute);
        DrawDeferredPanel();
        DrawAudienceBar();
        var bannerTop = DrawStatusBanner();
        DrawArmButton(bannerTop);
    }

    public override void AreaChange(AreaInstance area)
    {
        _armed = false;
        _autoEnded = false;
        _autoPhase = "";
        _maxDeferSpend = 0;
        _cycle = 0;
        _ritualStateAddress = 0;
        _readFailureLogged = false;
        _items = null;
        ForgetKeys();
        _altars = new TimeCache<(Vector2 Grid, bool Done)[]>(ScanAltars, 1000);
        _mapDeferCost = 0;
        RefreshRates();
        ScopeLedgerToLeague();

        if (_deferredDirty)
            SaveDeferred();
        if (_statsDirty)
            SaveStats();
    }

    #region ritual memory

    private bool _readFailureLogged;

    private string _lastTrace = "";

    // One log line per automation phase or status change, with the tribute at that moment, so a run can be replayed from the HUD log.
    private void TraceAuto()
    {
        if (!_armed && !_autoEnded)
            return;

        var line = $"{_autoPhase} | {_autoStatus} | cycle {_cycle} | tribute {_tribute:N0} | defer mode {DeferMode()}";
        if (line == _lastTrace)
            return;

        _lastTrace = line;
        LogMessage($"[ExileRitual] auto: {line}");
    }

    private void LogReadFailure(string what)
    {
        if (_readFailureLogged)
            return;

        _readFailureLogged = true;
        LogError($"ExileRitual: {what}. Offsets may be stale after a game patch.");
    }

    private long Context()
    {
        var serverData = GameController?.IngameState?.ServerData?.Address ?? 0;
        return serverData == 0
            ? 0
            : GameController.Memory.Read<long>(serverData + RitualOffsets.ServerDataToContext);
    }

    private RitualStateOffsets? Ritual()
    {
        try
        {
            var context = Context();
            if (context == 0)
                return null;

            var mem = GameController.Memory;

            var ritual = mem.Read<long>(context + RitualOffsets.ContextToRitual);
            if (ritual == 0)
            {
                _ritualStateAddress = 0;
                return null;
            }

            if (ritual != _ritualStateAddress)
            {
                _ritualStateAddress = ritual;
                if (!_armed)
                {
                    _maxDeferSpend = 0;
                    _cycle = 0;
                }
            }

            var state = mem.Read<RitualStateOffsets>(ritual);
            if (state.Tribute < 0 || state.Tribute > MaxTribute)
                LogReadFailure($"tribute {state.Tribute} outside 0-{MaxTribute}");

            return state;
        }
        catch (Exception e)
        {
            LogReadFailure($"ritual state read failed - {e.Message}");
            return null;
        }
    }

    private const int AudienceGoal = 30000;

    private int OfferedTribute() => GameController?.IngameState?.ServerData?.RitualTributeOffered ?? 0;

    private const ushort RoyalLenience = 17452;
    private const int OfferedDeferralMultiplier = 6;

    private bool CanDeferWithOfferedTribute()
    {
        try
        {
            return GameController?.IngameState?.ServerData?.AtlasPassiveSkillIds?.Contains(RoyalLenience) == true;
        }
        catch
        {
            return false;
        }
    }

    private int OfferedHeadroom() =>
        CanDeferWithOfferedTribute() ? OfferedTribute() / OfferedDeferralMultiplier : 0;

    private Dictionary<int, RitualOfferRecord> Offers(StdVector offers)
    {
        try
        {
            if (offers.First == 0 || offers.Last <= offers.First ||
                offers.TotalElements(Unsafe.SizeOf<RitualOfferRecord>()) > MaxOffers)
                return null;

            var records = GameController.Memory.ReadStdVector<RitualOfferRecord>(offers);
            var lookup = new Dictionary<int, RitualOfferRecord>(records.Length);
            foreach (var record in records)
                lookup[record.Key] = record;

            return lookup;
        }
        catch (Exception e)
        {
            LogReadFailure($"offer vector read failed - {e.Message}");
            return null;
        }
    }

    #endregion

    #region deferral

    private const double DeferralFloorRate = 0.06;
    private const double DeferralFeeRate = 0.10;

    private int _mapDeferCost;

    private void RefreshMapDeferCost()
    {
        _mapDeferCost = 0;
        try
        {
            var stats = GameController?.IngameState?.Data?.MapStatsVisible;
            if (stats == null)
                return;

            if (stats.TryGetValue(GameStat.MapRitualOfferedAndDeferRewardsTributeCostPct, out var offered))
                _mapDeferCost += offered;
            if (stats.TryGetValue(GameStat.MapRitualDeferRewardTributeCostPct, out var defer))
                _mapDeferCost += defer;
        }
        catch
        {
        }
    }

    private int DeferReduction()
    {
        var reduction = Settings.PatientDevotion ? -50 : 0;
        reduction += _mapDeferCost;
        return reduction;
    }

    private float DeferMultiplier() => Math.Clamp(1f + DeferReduction() / 100f, 0f, 10f);

    private int DeferFee(int baseCost, float multiplier) =>
        (int)Math.Ceiling(baseCost * DeferralFeeRate * multiplier);

    #endregion

    #region deferred tracker

    private List<DeferredFavour> _deferred = new List<DeferredFavour>();
    private readonly Dictionary<int, FavourRow> _lastPurchasable = new Dictionary<int, FavourRow>();
    private readonly HashSet<int> _flipsCounted = new HashSet<int>();
    private HashSet<int> _lastKeys = new HashSet<int>();
    private int _lastRows;
    private string _ledgerLeague;
    private bool _deferredDirty;
    private DateTime _deferredSaved = DateTime.MinValue;

    private string DeferredPath => Path.Join(ConfigDirectory, "deferred.json");

    private void LoadDeferred()
    {
        try
        {
            if (!File.Exists(DeferredPath))
                return;

            var ledger = JsonConvert.DeserializeObject<DeferredLedger>(File.ReadAllText(DeferredPath));
            if (ledger == null)
                return;

            _ledgerLeague = ledger.League;
            _deferred = ledger.Favours ?? new List<DeferredFavour>();
            _deferred.RemoveAll(d => string.IsNullOrEmpty(d.Name) || d.Name == "?");
        }
        catch
        {
            _deferred = new List<DeferredFavour>();
        }
    }

    private void SaveDeferred()
    {
        _deferredDirty = false;
        _deferredSaved = DateTime.UtcNow;
        try
        {
            File.WriteAllText(DeferredPath,
                JsonConvert.SerializeObject(new DeferredLedger { League = _ledgerLeague, Favours = _deferred }));
        }
        catch
        {
        }
    }

    private void ScopeLedgerToLeague()
    {
        var league = GameController?.IngameState?.ServerData?.League;
        if (string.IsNullOrEmpty(league) || league == _ledgerLeague)
            return;

        if (_ledgerLeague != null)
            _deferred.Clear();

        _ledgerLeague = league;
        _deferredDirty = true;
    }

    private DeferredFavour LedgerEntry(int key, string name, int baseCost, int cost) =>
        (key != 0 ? _deferred.FirstOrDefault(d => d.Key == key) : null)
        ?? _deferred.Where(d => d.Key == 0 && d.Name == name &&
                                (baseCost == 0 || d.BaseCost == 0 || d.BaseCost == baseCost))
            .OrderBy(d => d.BaseCost == 0)
            .ThenBy(d => Math.Abs(d.Cost - cost))
            .FirstOrDefault();

    private void ForgetKeys()
    {
        _lastPurchasable.Clear();
        _flipsCounted.Clear();
        _lastKeys.Clear();
        _lastRows = 0;
        foreach (var d in _deferred)
            d.Key = 0;
    }

    private void TrackDeferred()
    {
        var keys = _rows.Where(r => r.Key != 0).Select(r => r.Key).ToHashSet();

        if (_lastKeys.Count > 0 && keys.Count > 0 && !keys.Overlaps(_lastKeys))
            ForgetKeys();

        foreach (var row in _rows)
        {
            if (_favours == null || row.Slot < 0 || row.Slot >= _favours.Length || !_favours[row.Slot].Ready)
                continue;

            if (!row.Offered)
            {
                if (row.Key != 0 && _deferred.RemoveAll(d => d.Key == row.Key) > 0)
                    _deferredDirty = true;

                continue;
            }

            var justDeferred = row.Cost < 0;
            var source = row;

            if (justDeferred)
            {
                if (!_lastPurchasable.TryGetValue(row.Key, out source))
                {
                    var known = LedgerEntry(row.Key, row.Name, 0, 0);
                    if (known == null)
                    {
                        known = new DeferredFavour
                        {
                            Name = row.Name,
                            Cost = 0,
                            Defers = 1,
                        };
                        _deferred.Add(known);
                        _deferredDirty = true;
                    }

                    _deferredDirty |= known.Value != row.Value || known.Name != row.Name;
                    known.Name = row.Name;
                    known.Value = row.Value;
                    known.Key = row.Key;
                    continue;
                }
            }
            else
            {
                _lastPurchasable[row.Key] = row;
                _flipsCounted.Remove(row.Key);

                if (row.PrepaidState == RitualPrepaidState.None && row.Cost >= row.BaseCost)
                    continue;
            }

            var entry = LedgerEntry(row.Key, row.Name, source.BaseCost, source.Cost);

            if (entry == null)
            {
                var step = Math.Max(1, (int)Math.Ceiling(source.BaseCost * DeferralFloorRate));
                var seed = Math.Max(0, (source.BaseCost - source.Cost) / step);
                entry = new DeferredFavour
                {
                    Name = row.Name,
                    Defers = justDeferred ? seed + 1 : Math.Max(1, seed),
                };
                _deferred.Add(entry);
                _deferredDirty = true;
                if (justDeferred)
                    _flipsCounted.Add(row.Key);
            }
            else if (justDeferred && _flipsCounted.Add(row.Key))
            {
                entry.Defers++;
                _deferredDirty = true;
            }

            _deferredDirty |= entry.Cost != source.Cost || entry.BaseCost != source.BaseCost ||
                              entry.Value != source.Value || entry.Name != row.Name;

            entry.Name = row.Name;
            entry.Cost = source.Cost;
            entry.BaseCost = source.BaseCost;
            entry.Value = source.Value;
            entry.Key = row.Key;
        }

        if (_lastRows - _rows.Length == 1)
        {
            var gone = _lastKeys.Where(k => !keys.Contains(k)).ToArray();
            if (gone.Length == 1 && _deferred.RemoveAll(d => d.Key == gone[0]) > 0)
                _deferredDirty = true;
        }

        _lastRows = _rows.Length;
        _lastKeys = keys;
    }

    #endregion

    #region automation

    private Element Button(int offset)
    {
        try
        {
            var window = GameController.IngameState.IngameUi.RitualWindow;
            return window is { IsVisible: true } ? window.ReadObjectAt<Element>(offset) : null;
        }
        catch
        {
            return null;
        }
    }

    private bool? DeferMode()
    {
        try
        {
            var inventory = GameController.IngameState.IngameUi.RitualWindow?.InventoryElement;
            var label = Button(RitualOffsets.WindowToPrimaryAction)?.Children?.FirstOrDefault()?.Text;
            if (inventory == null || label == null)
                return null;

            var flag = GameController.Memory.Read<byte>(inventory.Address + RitualOffsets.InventoryToDeferMode);
            if (flag == 1 && label.Equals("defer item", StringComparison.OrdinalIgnoreCase))
                return true;
            if (flag == 0 && label.Equals("offer tribute to the king", StringComparison.OrdinalIgnoreCase))
                return false;

            return null;
        }
        catch
        {
            return null;
        }
    }

    private int RerollsLeft()
    {
        var badge = Button(RitualOffsets.WindowToReroll)?.Children?.FirstOrDefault();
        return int.TryParse(badge?.Text, out var left) ? left : 0;
    }

    private static readonly Regex RerollCostPattern = new(@"Cost:\s*([\d,]+)");

    private int RerollCost()
    {
        var tip = Button(RitualOffsets.WindowToReroll)?.Tooltip?.Text ?? "";
        var quoted = RerollCostPattern.Match(tip);
        return quoted.Success &&
               int.TryParse(quoted.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture,
                   out var cost)
            ? cost
            : Settings.Automation.RerollBaseCost;
    }

    private int Reserve(int deferSpend = 0) =>
        (int)Math.Ceiling(Math.Max(_maxDeferSpend, deferSpend) * Settings.Automation.ReservePercent / 100f);

    private static bool GateOpen(int tribute, int rerolls, int reroll, int reserve) =>
        rerolls > 0 && tribute >= reroll + reserve;

    private string StatusText() =>
        Button(RitualOffsets.WindowToStatusText)?.Children?.FirstOrDefault()?.Text ?? "";

    private TimeCache<string> _rerollStatus;

    private string RerollStatus()
    {
        var rerolls = RerollsLeft();
        var reroll = RerollCost();
        var reserve = Reserve();
        var verdict = GateOpen(_tribute, rerolls, reroll, reserve) ? "can reroll" : "cannot reroll";
        return $"{rerolls} rerolls left  reroll {reroll:N0} + reserve {reserve:N0} - {verdict}";
    }

    private string AutoStatus()
    {
        if (_armed || _autoEnded)
            return _autoStatus;

        return GameController.IngameState.IngameUi.RitualWindow is { IsVisible: true }
            ? _rerollStatus.Value
            : "";
    }

    private const int ActionTimeoutMs = 3000;
    private const int ActionAttempts = 3;

    private void ApplyHumanizer()
    {
        var speed = Settings.Automation.HumanizerSpeed;
        if (speed <= 0f) speed = 100f;
        if (speed == _humanSpeed && _human != null)
            return;

        _humanSpeed = speed;
        var factor = 150f / speed;

        _humanCfg.MaxStep = 60f * speed / 150f;
        _humanCfg.StepDelayMin = 1;
        _humanCfg.StepDelayMax = 1;
        _humanCfg.PreClickSettleMin = (int)MathF.Round(4f * factor);
        _humanCfg.PreClickSettleMax = (int)MathF.Round(12f * factor);
        _humanCfg.ClickDwellMin = (int)MathF.Round(8f * factor);
        _humanCfg.ClickDwellMax = (int)MathF.Round(20f * factor);
        _humanCfg.PostClickSettleMin = (int)MathF.Round(4f * factor);
        _humanCfg.PostClickSettleMax = (int)MathF.Round(12f * factor);
        _humanCfg.ReactionMin = (int)MathF.Round(20f * factor);
        _humanCfg.ReactionMax = (int)MathF.Round(50f * factor);
        _human ??= new HumanInput(_humanCfg, _rng);
    }

    private async SyncTask<bool> ClickAt(Vector2 point, bool ctrl = false)
    {
        if (Settings.Automation.InputMode == RitualInputMode.Humanized)
        {
            await _human.MoveTo(point);
            return await WithControl(ctrl, () => _human.Click(MouseButtons.Left));
        }

        var min = Settings.Automation.InstantDelayMin;
        var max = Math.Max(min, Settings.Automation.InstantDelayMax);
        Input.SetCursorPos(point);
        await HumanInput.Wait(_rng.Next(min, max + 1));
        var result = await WithControl(ctrl, () =>
        {
            Input.Click(MouseButtons.Left);
            return SyncTask.FromResult(true);
        });
        await HumanInput.Wait(_rng.Next(min, max + 1));
        return result;
    }

    private static async SyncTask<bool> WithControl(bool ctrl, Func<SyncTask<bool>> click)
    {
        if (!ctrl)
            return await click();

        Input.KeyDown(Keys.ControlKey);
        try
        {
            return await click();
        }
        finally
        {
            Input.KeyUp(Keys.ControlKey);
        }
    }

    private async SyncTask<bool> ClickElement(int offset)
    {
        var element = Button(offset);
        if (element == null)
            return false;

        await ClickAt(element.GetClientRect().Center);
        return true;
    }

    private async SyncTask<bool> WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (_armed && DateTime.UtcNow < until)
        {
            if (condition())
                return true;
            await TaskUtils.NextFrame();
        }

        return false;
    }

    private NormalInventoryItem ItemFor(int key)
    {
        try
        {
            var items = GameController.IngameState.IngameUi.RitualWindow?.Items;
            if (key == 0 || items == null)
                return null;

            foreach (var item in items)
                if (GameController.Memory.Read<int>(item.Address + RitualOffsets.ItemElementToOfferKey) == key)
                    return item;

            return null;
        }
        catch
        {
            return null;
        }
    }

    private bool Floored(FavourRow row) =>
        row.Cost >= 0 && !row.CanDefer && row.Value >= Settings.MinBuyValue && Settings.MinBuyValue > 0;

    private bool WindowLive() =>
        GameController.IngameState.IngameUi.RitualWindow is { IsVisible: true, Items: { Count: > 0 } };

    private string StopItem()
    {
        var names = Settings.Automation.StopItems.Split(
            '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0)
            return null;

        foreach (var row in _rows)
            if (names.Any(n => row.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                return row.Name;

        return null;
    }

    private bool Stop(string why)
    {
        if (!_armed)
            return false;

        _armed = false;
        _autoEnded = true;
        _autoPhase = "STOPPED";
        var message = StatusText();
        _autoStatus = message.Length > 0 ? $"stopped: {why} ({message})" : $"stopped: {why}";
        return false;
    }

    private async SyncTask<bool> SetDeferMode(bool on)
    {
        _autoPhase = "DEFER MODE";
        for (var attempt = 0; attempt < ActionAttempts; attempt++)
        {
            var mode = DeferMode();
            if (mode == on)
                return true;

            if (mode == null || !_armed)
                return false;

            if (!await ClickElement(RitualOffsets.WindowToDeferToggle))
                return false;

            if (await WaitUntil(() => WindowLive() && DeferMode() == on, ActionTimeoutMs))
                return true;
        }

        return false;
    }

    private (float Top, float Left) SlotOrder(int slot)
    {
        if (_items == null || slot < 0 || slot >= _items.Count || _items[slot] == null)
            return (float.MaxValue, float.MaxValue);

        var rect = _items[slot].GetClientRectCache;
        return (rect.Top, rect.Left);
    }

    private async SyncTask<bool> SelectFlagged()
    {
        _autoPhase = "SELECTING";
        foreach (var row in _rows.Where(r => r.Flagged && !r.Selected).OrderBy(r => SlotOrder(r.Slot)).ToArray())
        {
            if (!_armed)
                return false;

            var item = ItemFor(row.Key);
            if (item == null)
                continue;

            await ClickAt(item.GetClientRect().Center);
            if (!await WaitUntil(() => _rows.Any(r => r.Key == row.Key && r.Selected), ActionTimeoutMs))
                return false;

        }

        return true;
    }

    private async SyncTask<bool> ConfirmDefer()
    {
        _autoPhase = "DEFERRING";
        if (!_rows.Any(r => r.Selected))
            return true;

        var selected = _rows.Where(r => r.Selected).ToArray();
        if (DeferMode() != true)
            return false;

        if (!await ClickElement(RitualOffsets.WindowToPrimaryAction))
            return false;

        if (!await WaitUntil(
                () => WindowLive() && _rows.Length > 0 && !_rows.Any(r => r.Selected), ActionTimeoutMs))
            return false;

        RecordDeferred(selected);
        return true;
    }

    private static int DeferCost(FavourRow[] rows) => rows.Where(r => r.Flagged).Sum(r => r.Fee);

    private bool KingAvailable() => Button(RitualOffsets.WindowToPrimaryAction) is { IsVisible: true };

    private bool FinalCycle()
    {
        if (!Settings.Automation.AllowRerolls || _cycle >= Settings.Automation.MaxCycles || RerollsLeft() == 0)
            return true;

        // Only the part of the defer that tribute pays: Royal Lenience headroom covers the rest.
        var defer = DeferCost(_rows);
        if (Settings.Automation.UseOfferedTribute)
            defer = Math.Max(0, defer - OfferedHeadroom());

        return !GateOpen(_tribute - defer, RerollsLeft(), RerollCost(), Reserve(defer));
    }

    // Set when Buy declined an item because the live price is above the live tribute (prices rise after each
    // purchase), as opposed to a click that did not land.
    private bool _buySkipped;

    private async SyncTask<bool> Buy(FavourRow row)
    {
        _buySkipped = false;
        for (var attempt = 0; attempt < ActionAttempts; attempt++)
        {
            if (!_armed)
                return false;

            var live = _rows.Where(r => r.Key == row.Key).Cast<FavourRow?>().FirstOrDefault();
            if (live == null || live.Value.Cost < 0)
                return true; // already gone

            if (live.Value.Cost > _tribute)
            {
                _buySkipped = true;
                return false;
            }

            var item = ItemFor(row.Key);
            if (item == null)
                return false;

            var paid = live.Value;
            await ClickAt(item.GetClientRect().Center, ctrl: true);
            if (await WaitUntil(() => WindowLive() && !_rows.Any(r => r.Key == row.Key && r.Cost >= 0), ActionTimeoutMs))
            {
                RecordBought(paid);
                return true;
            }
        }

        return false;
    }

    private async SyncTask<bool> Spend(int owed)
    {
        _autoPhase = "SPENDING";
        owed = Math.Max(0, owed - (Settings.Automation.UseOfferedTribute ? OfferedHeadroom() : 0));
        var budget = _tribute;
        if (Settings.MinBuyValue > 0 && !_rows.Any(r => r.Cost >= 0 && r.Value >= Settings.MinBuyValue))
            LogMessage($"[ExileRitual] spend: nothing worth {Settings.MinBuyValue:N1}ex or more, best on screen {_rows.Select(r => r.Value).DefaultIfEmpty(0).Max():N1}ex");

        foreach (var row in _rows
                     .Where(r => r.Cost >= 0 && r.Value >= Settings.MinBuyValue && Settings.MinBuyValue > 0)
                     .OrderByDescending(r => r.Value).ThenBy(r => r.Cost).ToArray())
        {
            if (!_armed)
                return false;

            var fee = owed > 0 && row.Flagged ? row.Fee : 0;
            LogMessage($"[ExileRitual] spend: {row.Name} worth {row.Value:N0}ex costs {row.Cost:N0}, tribute {_tribute:N0}, owed {owed:N0} -> {(row.Cost + owed - fee > _tribute ? "too expensive" : "buying")}");
            var liveCost = _rows.Where(r => r.Key == row.Key).Select(r => r.Cost).DefaultIfEmpty(-1).First();
            if (liveCost < 0 || liveCost + owed - fee > _tribute)
                continue;

            if (!await Buy(row))
            {
                if (_buySkipped)
                    continue;
                return false;
            }

            budget -= row.Cost;
            owed = Math.Max(0, owed - fee);
        }

        return true;
    }

    private async SyncTask<bool> BuyFloored()
    {
        _autoPhase = "BUYING";
        foreach (var row in _rows.Where(Floored).ToArray())
        {
            if (!_armed)
                return false;

            if (row.Cost > _tribute)
                continue;

            if (!await Buy(row))
            {
                if (_buySkipped)
                    continue;
                return false;
            }
        }

        return true;
    }

    private async SyncTask<bool> Reroll()
    {
        _autoPhase = "REROLLING";
        var before = _rows.Select(r => r.Key).OrderBy(k => k).ToArray();
        bool Changed() => WindowLive() && _rows.Length > 0 &&
                          !_rows.Select(r => r.Key).OrderBy(k => k).SequenceEqual(before);

        for (var attempt = 1; attempt <= ActionAttempts; attempt++)
        {
            if (!_armed)
                return false;

            // A late reroll from the previous attempt must not be paid for twice.
            if (Changed())
                return true;

            // Logged because a click that never reaches the game leaves no other trace.
            var point = Button(RitualOffsets.WindowToReroll)?.GetClientRect().Center;
            LogMessage($"[ExileRitual] reroll: attempt {attempt} at {point}, game focused={GameController.Window.IsForeground()}, overlay has mouse={ImGui.GetIO().WantCaptureMouse}");
            if (!await ClickElement(RitualOffsets.WindowToReroll))
                return false;

            if (await WaitUntil(Changed, ActionTimeoutMs))
                return true;
        }

        return false;
    }

    private async SyncTask<bool> FinishRun()
    {
        _autoPhase = "DONE";
        var offerToKing = Settings.Automation.OnFinish == RitualFinishAction.OfferToKing;
        var deferOn = DeferMode() == false;
        var kingVisible = KingAvailable();
        var offeredBefore = OfferedTribute();
        var tributeBefore = _tribute;
        LogMessage($"[ExileRitual] finish: offerToKing={offerToKing} deferMode={deferOn} kingButton={kingVisible} tribute={tributeBefore:N0} offered={offeredBefore:N0}");

        if (offerToKing && deferOn && kingVisible)
        {
            var clicked = await ClickElement(RitualOffsets.WindowToPrimaryAction);
            await WaitUntil(() => OfferedTribute() != offeredBefore || _tribute != tributeBefore, 2000);
            LogMessage($"[ExileRitual] finish: clicked={clicked} tribute {tributeBefore:N0} -> {_tribute:N0}, offered {offeredBefore:N0} -> {OfferedTribute():N0}, window open={WindowLive()}");
        }

        _armed = false;
        _autoEnded = true;
        _autoStatus = $"done after {_cycle} cycles - {_tribute:N0} tribute left";

        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    // Clicking the overlay's own button can leave the HUD holding focus or the mouse, and clicks sent
    // then never reach the game. A hotkey start passes straight through.
    private async SyncTask<bool> HandBackToGame()
    {
        await WaitUntil(() => !Input.GetKeyState(Keys.LButton), ActionTimeoutMs);

        var focused = GameController.Window.IsForeground();
        LogMessage($"[ExileRitual] start: game focused={focused}, overlay has mouse={ImGui.GetIO().WantCaptureMouse}");
        if (!focused)
            SetForegroundWindow(GameController.Window.Process.MainWindowHandle);

        await WaitUntil(() => GameController.Window.IsForeground() && !ImGui.GetIO().WantCaptureMouse, 1000);
        await HumanInput.Wait(150);
        return true;
    }

    private async SyncTask<bool> AutoDeferRoutine()
    {
        _cycle = 0;
        await HandBackToGame();
        while (_armed && _cycle < Settings.Automation.MaxCycles)
        {
            _cycle++;
            if (GameController.IngameState.IngameUi.RitualWindow is not { IsVisible: true })
                return Stop("ritual window closed");

            var watched = StopItem();
            if (watched != null)
            {
                if (Settings.Automation.PlayStopItemSound)
                    GameController.SoundController.PlaySound(TreasureSound, Settings.Automation.StopItemSoundVolume);

                return Stop($"{watched} is on offer");
            }

            if (!await SetDeferMode(false))
                return Stop("defer mode did not turn off");

            // Buy before deferring: what is affordable now is bought now, keeping only the fees of the
            // flagged favours that are out of reach. Optionally held back until the last screen.
            if ((!Settings.Automation.SaveTributeForRerolls || FinalCycle()) && !await Spend(DeferCost(_rows)))
                return Stop("a surplus purchase did not land");

            var before = _tribute;

            if (_rows.Any(r => r.Flagged || r.Selected))
            {
                if (!await SetDeferMode(true))
                    return Stop("defer mode did not turn on");
                if (!await SelectFlagged())
                    return Stop("could not select every flagged favour");
                if (!await ConfirmDefer())
                    return Stop("the defer did not confirm");

                _maxDeferSpend = Math.Max(_maxDeferSpend, before - _tribute);

                if (!await SetDeferMode(false))
                    return Stop("defer mode did not turn off");
            }

            if (!await BuyFloored())
                return Stop("a purchase did not land");

            _autoStatus = $"cycle {_cycle} - {_tribute:N0} tribute, reserve {Reserve():N0}";

            // A reroll that does not land stops the run: spending or offering now would use up
            // tribute that the remaining rerolls need.
            if (Settings.Automation.AllowRerolls
                && GateOpen(_tribute, RerollsLeft(), RerollCost(), Reserve()))
            {
                if (!await Reroll())
                    return Stop("the reroll did not land");

                continue;
            }

            if (!await Spend(0))
                return Stop("a surplus purchase did not land");

            return await FinishRun();
        }

        return Stop("reached the cycle limit");
    }

    #endregion

    #region annotations

    private void DrawAnnotations(List<NormalInventoryItem> items, FavourRow[] rows, int tribute)
    {
        var deferring = DeferMode() == true;

        using (Graphics.SetTextScale(Settings.CostScale))
        {
            foreach (var row in rows)
            {
                if (row.Slot < 0 || row.Slot >= items.Count || items[row.Slot] == null)
                    continue;

                var rect = items[row.Slot].GetClientRectCache;

                if (Settings.ShowHighlights && row.Flagged)
                    Graphics.DrawFrame(rect, Settings.HighlightColor, Settings.HighlightThickness);

                if (!Settings.ShowCostStamps || row.Cost < 0 || (deferring && !row.CanDefer))
                    continue;

                var stamp = deferring ? row.Fee : row.Cost;
                var text = stamp.ToString("N0");
                var pos = new Vector2(rect.Center.X, rect.Bottom - Graphics.MeasureText(text).Y);

                Graphics.DrawTextWithBackground(text, pos, CostColour(stamp, tribute),
                    FontAlign.Center, Settings.Background);
            }
        }
    }

    private Color CostColour(int cost, int tribute) =>
        cost >= 0 && cost <= tribute ? Settings.CostColor : Settings.CostColorUnaffordable;

    #endregion

    #region panels

    private void DrawAudienceBar()
    {
        if (!Settings.ShowAudienceBar)
            return;

        var bar = Button(RitualOffsets.WindowToDeferBar);
        if (bar is not { IsVisible: true })
            return;

        var offered = OfferedTribute();
        if (offered <= 0)
            return;

        var remaining = AudienceGoal - offered;
        var text = remaining > 0
            ? $"{offered:N0} / {AudienceGoal:N0} offered - {remaining:N0} to an audience"
            : $"{offered:N0} / {AudienceGoal:N0} offered - audience reached";
        using (Graphics.SetTextScale(Settings.CostScale))
        {
            var rect = bar.GetClientRectCache;
            var pos = new Vector2(rect.Center.X, rect.Bottom - Graphics.MeasureText(text).Y * 1.8f);
            Graphics.DrawTextWithBackground(text, pos, Settings.CostColor, FontAlign.Center, Settings.Background);
        }
    }

    private (float Left, float Right, float Top)? AnchorRect()
    {
        var window = GameController.IngameState.IngameUi.RitualWindow;
        if (window is not { IsVisible: true })
            return null;

        var inventory = window.InventoryElement;
        if (inventory == null)
            return null;

        var rect = inventory.GetClientRectCache;
        return (rect.Left - AnchorGap, rect.Right + AnchorGap, rect.Top);
    }

    private Vector2 TributeAuto(Vector2 panel)
    {
        var window = GameController.Window.GetWindowRectangleTimeCache;
        return new Vector2(
            window.X + (window.Width - panel.X) / 2f,
            window.Y + window.Height - panel.Y - 42f);
    }

    private void DrawTributePanel(int tribute)
    {
        if (!Settings.ShowTributePanel || tribute <= 0)
        {
            _overlay.Release("tribute");
            return;
        }

        var dl = ImGui.GetForegroundDrawList();
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * Settings.TributeScale;
        var text = tribute.ToString("N0");
        var pad = size * 0.3f;
        var height = size + pad * 2f;
        var width = font.CalcTextSizeA(size, float.MaxValue, 0f, text).X + pad * 2f;
        var panel = new Vector2(width, height);

        var origin = Settings.TributeX < 0 || Settings.TributeY < 0
            ? TributeAuto(panel)
            : new Vector2(Settings.TributeX, Settings.TributeY);

        int noW = 0, noH = 0;
        var (hovered, edge, active) = _overlay.Handle("tribute", ref origin, panel,
            ref Settings.TributeX, ref Settings.TributeY, ref noW, 0, 4000,
            ref noH, 0, 0, Overlay.ResizeEdge.None);

        if (active || (_overlay.Movable && hovered))
            Overlay.ClickBlocker("tribute", origin, panel);

        Overlay.Chrome(dl, origin, origin + panel, Settings.TributeBackground, Settings.TributeBorder,
            Settings.TributeBorderThickness, Settings.TributeRounding);
        RichText.Outlined(dl, font, size, origin + new Vector2(pad, pad), text, Settings.TributeTextColor);

        if (_overlay.Movable)
            Overlay.DragHint(origin, origin + panel, active, hovered, edge);
    }

    private void DrawFavourPanel(FavourRow[] rows, int tribute)
    {
        if (!Settings.ShowFavourPanel || rows.Length == 0)
        {
            _overlay.Release("favours");
            return;
        }

        var dl = ImGui.GetForegroundDrawList();
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * Settings.PanelScale;
        var line = size * 1.25f;
        var pad = size * 0.4f;
        var gap = size * 0.75f;

        var headerHeight = Settings.ShowColumnHeaders ? line + pad : 0f;
        var footerHeight = Settings.ShowTotalDeferCost ? pad + line * 2f : 0f;
        var autoHeight = _autoStatus.Length > 0 ? line : 0f;
        var contentHeight = pad + headerHeight + rows.Length * line + footerHeight + autoHeight + pad;
        var screenHeight = GameController.Window?.GetWindowRectangle().Height ?? 0f;
        var height = Math.Min(contentHeight, screenHeight > 0f ? screenHeight : MaxPanelHeight);

        var anchor = Settings.AnchorFavourPanel ? AnchorRect() : null;
        var origin = anchor is { } a
            ? new Vector2(a.Right, a.Top)
            : new Vector2(Settings.PanelX, Settings.PanelY);
        var panel = new Vector2(Settings.PanelW, height);

        var hovered = false;
        var edge = Overlay.ResizeEdge.None;
        var active = false;

        if (anchor == null)
        {
            (hovered, edge, active) = _overlay.Handle("favours", ref origin, panel,
                ref Settings.PanelX, ref Settings.PanelY, ref Settings.PanelW, 200, 1200);

            if (active || (_overlay.Movable && hovered))
                Overlay.ClickBlocker("favours", origin, panel);
        }
        else
        {
            _overlay.Release("favours");
        }

        Overlay.Chrome(dl, origin, origin + panel, Settings.Background, Settings.Border, 1f, 4f);
        dl.PushClipRect(origin, origin + panel, true);
        try
        {
            var costText = new string[rows.Length];
            var stateText = new string[rows.Length];
            var stateColour = new Color[rows.Length];
            var valueText = new string[rows.Length];

            var maxCostWidth = Settings.ShowColCost ? Width(font, size, "Cost") : 0f;
            var maxStateWidth = Settings.ShowColState ? Width(font, size, "State") : 0f;
            var maxValueWidth = Settings.ShowColValue ? Width(font, size, "Value") : 0f;

            for (var i = 0; i < rows.Length; i++)
            {
                var row = rows[i];

                if (Settings.ShowColCost)
                {
                    costText[i] = row.Cost < 0 ? "-" : row.Cost.ToString("N0");
                    maxCostWidth = Math.Max(maxCostWidth, Width(font, size, costText[i]));
                }

                if (Settings.ShowColState)
                {
                    var (text, colour) = row.Cost >= 0 && !row.CanDefer
                        ? ("Maxed", Settings.CostColorUnaffordable)
                        : PrepaidStateText(row.PrepaidState);
                    if (text.Length > 0)
                    {
                        stateText[i] = text;
                        stateColour[i] = colour;
                        maxStateWidth = Math.Max(maxStateWidth, Width(font, size, text));
                    }
                }

                if (Settings.ShowColValue)
                {
                    valueText[i] = FormatValue(row.Value);
                    maxValueWidth = Math.Max(maxValueWidth, Width(font, size, valueText[i]));
                }
            }

            var runningRight = origin.X + panel.X - pad;
            float valueLeft = 0, valueRight = 0, stateLeft = 0, stateRight = 0, costLeft = 0, costRight = 0;

            if (Settings.ShowColValue)
            {
                valueRight = runningRight;
                valueLeft = valueRight - maxValueWidth;
                runningRight = valueLeft - gap;
            }

            if (Settings.ShowColState)
            {
                stateRight = runningRight;
                stateLeft = stateRight - maxStateWidth;
                runningRight = stateLeft - gap;
            }

            if (Settings.ShowColCost)
            {
                costRight = runningRight;
                costLeft = costRight - maxCostWidth;
                runningRight = costLeft - gap;
            }

            var nameLeft = origin.X + pad;
            var nameRight = runningRight;

            var y = origin.Y + pad;

            if (Settings.ShowColumnHeaders)
            {
                if (Settings.ShowColName)
                    RichText.Outlined(dl, font, size, new Vector2(nameLeft, y), "Favour", Color.Gainsboro);
                if (Settings.ShowColCost)
                    Right(dl, font, size, costRight, y, "Cost", Color.Gainsboro);
                if (Settings.ShowColState)
                    Right(dl, font, size, stateRight, y, "State", Color.Gainsboro);
                if (Settings.ShowColValue)
                    Right(dl, font, size, valueRight, y, "Value", Color.Gainsboro);
                y += line;
                dl.AddLine(new Vector2(origin.X + pad, y), new Vector2(origin.X + panel.X - pad, y),
                    EColor.U32(Settings.Border), 1f);
                y += pad;
            }

            var footerTop = Settings.ShowTotalDeferCost
                ? origin.Y + panel.Y - pad * 2 - line * 2 - autoHeight
                : origin.Y + panel.Y - pad - autoHeight;

            for (var i = 0; i < rows.Length; i++)
            {
                if (y + line > footerTop)
                    break;

                var row = rows[i];

                if (Settings.ShowColName && nameRight > nameLeft)
                {
                    dl.PushClipRect(new Vector2(nameLeft, y), new Vector2(nameRight, y + line), true);
                    RichText.Outlined(dl, font, size, new Vector2(nameLeft, y), row.Name, row.Colour);
                    dl.PopClipRect();
                }

                if (costText[i] != null)
                    Right(dl, font, size, costRight, y, costText[i],
                        row.Cost < 0 ? Color.Gainsboro : CostColour(row.Cost, tribute));
                if (stateText[i] != null)
                    Right(dl, font, size, stateRight, y, stateText[i], stateColour[i]);
                if (valueText[i] != null)
                    Right(dl, font, size, valueRight, y, valueText[i],
                        row.Flagged ? Settings.HighlightColor : Color.Gainsboro);
                y += line;
            }

            if (Settings.ShowTotalDeferCost)
            {
                var fee = DeferCost(rows);
                var value = rows
                    .Where(r => r.Flagged || r.PrepaidState != RitualPrepaidState.None)
                    .Sum(r => r.Value);

                var footerLeft = origin.X + pad;
                var footerRight = origin.X + panel.X - pad;

                y = footerTop;
                dl.AddLine(new Vector2(footerLeft, y), new Vector2(footerRight, y),
                    EColor.U32(Settings.Border), 1f);
                y += pad;
                RichText.Outlined(dl, font, size, new Vector2(footerLeft, y), "Total Deferral Value:",
                    Color.Gainsboro);
                Right(dl, font, size, footerRight, y, FormatValue(value), Color.Gainsboro);
                y += line;
                RichText.Outlined(dl, font, size, new Vector2(footerLeft, y), "Total Deferral Cost:",
                    Color.Gainsboro);
                Right(dl, font, size, footerRight, y, fee.ToString("N0"), CostColour(fee, tribute));
            }

            if (_autoStatus.Length > 0)
                RichText.Outlined(dl, font, size,
                    new Vector2(origin.X + pad, origin.Y + panel.Y - pad - line),
                    _autoStatus, _armed ? Settings.HighlightColor : Color.Gainsboro);
        }
        finally
        {
            dl.PopClipRect();
        }

        if (anchor == null && _overlay.Movable)
            Overlay.DragHint(origin, origin + panel, active, hovered, edge);
    }

    private void DrawDeferredPanel()
    {
        if (!Settings.ShowFavourPanel || !Settings.ShowDeferredPanel || _rows.Length == 0 || _deferred.Count == 0)
        {
            _overlay.Release("deferred");
            return;
        }

        var entries = _deferred.OrderByDescending(d => d.Value).ToArray();

        var dl = ImGui.GetForegroundDrawList();
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * Settings.DeferredScale;
        var line = size * 1.25f;
        var pad = size * 0.4f;
        var gap = size * 0.75f;

        var contentHeight = pad + line + pad + entries.Length * line + pad + line * 2f + pad;
        var screenHeight = GameController.Window?.GetWindowRectangle().Height ?? 0f;
        var height = Math.Min(contentHeight, screenHeight > 0f ? screenHeight : MaxPanelHeight);

        var anchor = Settings.AnchorDeferredPanel ? AnchorRect() : null;
        var origin = anchor is { } a
            ? new Vector2(a.Left - Settings.DeferredW, a.Top)
            : new Vector2(Settings.DeferredX, Settings.DeferredY);
        var panel = new Vector2(Settings.DeferredW, height);

        var hovered = false;
        var edge = Overlay.ResizeEdge.None;
        var active = false;

        if (anchor == null)
        {
            (hovered, edge, active) = _overlay.Handle("deferred", ref origin, panel,
                ref Settings.DeferredX, ref Settings.DeferredY, ref Settings.DeferredW, 200, 1200);

            if (active || (_overlay.Movable && hovered))
                Overlay.ClickBlocker("deferred", origin, panel);
        }
        else
        {
            _overlay.Release("deferred");
        }

        Overlay.Chrome(dl, origin, origin + panel, Settings.Background, Settings.Border, 1f, 4f);
        dl.PushClipRect(origin, origin + panel, true);
        try
        {
            var defersText = new string[entries.Length];
            var costText = new string[entries.Length];
            var valueText = new string[entries.Length];

            var maxDefersWidth = Width(font, size, "Defers");
            var maxCostWidth = Width(font, size, "Cost");
            var maxValueWidth = Width(font, size, "Value");

            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                defersText[i] = entry.Defers.ToString();
                costText[i] = entry.Cost.ToString("N0");
                valueText[i] = FormatValue(entry.Value);
                maxDefersWidth = Math.Max(maxDefersWidth, Width(font, size, defersText[i]));
                maxCostWidth = Math.Max(maxCostWidth, Width(font, size, costText[i]));
                maxValueWidth = Math.Max(maxValueWidth, Width(font, size, valueText[i]));
            }

            var runningRight = origin.X + panel.X - pad;

            var valueRight = runningRight;
            runningRight = valueRight - maxValueWidth - gap;
            var costRight = runningRight;
            runningRight = costRight - maxCostWidth - gap;
            var defersRight = runningRight;
            runningRight = defersRight - maxDefersWidth - gap;

            var nameLeft = origin.X + pad;
            var nameRight = runningRight;

            var y = origin.Y + pad;

            RichText.Outlined(dl, font, size, new Vector2(nameLeft, y), "Favour", Color.Gainsboro);
            Right(dl, font, size, defersRight, y, "Defers", Color.Gainsboro);
            Right(dl, font, size, costRight, y, "Cost", Color.Gainsboro);
            Right(dl, font, size, valueRight, y, "Value", Color.Gainsboro);
            y += line;
            dl.AddLine(new Vector2(origin.X + pad, y), new Vector2(origin.X + panel.X - pad, y),
                EColor.U32(Settings.Border), 1f);
            y += pad;

            var footerTop = origin.Y + panel.Y - pad * 2 - line * 2;

            var live = _rows.Select(r => r.Key).ToHashSet();

            for (var i = 0; i < entries.Length; i++)
            {
                if (y + line > footerTop + 1f)
                    break;

                var colour = entries[i].Key != 0 && live.Contains(entries[i].Key)
                    ? Settings.HighlightColor
                    : Color.Gainsboro;

                if (nameRight > nameLeft)
                {
                    dl.PushClipRect(new Vector2(nameLeft, y), new Vector2(nameRight, y + line), true);
                    RichText.Outlined(dl, font, size, new Vector2(nameLeft, y), entries[i].Name, colour);
                    dl.PopClipRect();
                }

                Right(dl, font, size, defersRight, y, defersText[i], colour);
                Right(dl, font, size, costRight, y, costText[i], colour);
                Right(dl, font, size, valueRight, y, valueText[i], colour);
                y += line;
            }

            var footerLeft = origin.X + pad;
            var footerRight = origin.X + panel.X - pad;

            y = footerTop;
            dl.AddLine(new Vector2(footerLeft, y), new Vector2(footerRight, y),
                EColor.U32(Settings.Border), 1f);
            y += pad;
            RichText.Outlined(dl, font, size, new Vector2(footerLeft, y), "Total Value:", Color.Gainsboro);
            Right(dl, font, size, footerRight, y, FormatValue(_deferred.Sum(d => d.Value)), Color.Gainsboro);
            y += line;
            RichText.Outlined(dl, font, size, new Vector2(footerLeft, y), "Total Cost:", Color.Gainsboro);
            Right(dl, font, size, footerRight, y, _deferred.Sum(d => d.Cost).ToString("N0"), Color.Gainsboro);
        }
        finally
        {
            dl.PopClipRect();
        }

        if (anchor == null && _overlay.Movable)
            Overlay.DragHint(origin, origin + panel, active, hovered, edge);
    }

    private float DrawStatusBanner()
    {
        if (!Settings.ShowStatusBanner || !(_armed || _autoEnded))
            return 0f;

        var rect = Button(RitualOffsets.WindowToPrimaryAction)?.GetClientRectCache;
        if (rect == null)
            return 0f;

        var anchor = rect.Value;
        var dl = ImGui.GetForegroundDrawList();
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize() * Settings.BannerScale;
        var statusSize = size * 0.6f;
        var pad = size * 0.4f;
        var gap = size * 1.6f;

        var phaseWidth = Width(font, size, _autoPhase);
        var statusWidth = Width(font, statusSize, _autoStatus);
        var width = Math.Max(phaseWidth, statusWidth) + pad * 2f;
        var height = pad * 2f + size + statusSize;

        var max = new Vector2(anchor.Center.X + width / 2f, anchor.Top - gap);
        var min = new Vector2(anchor.Center.X - width / 2f, max.Y - height);

        var colour = _armed
            ? Settings.HighlightColor
            : _autoPhase == "DONE"
                ? Settings.CostColor
                : Settings.CostColorUnaffordable;

        Overlay.Chrome(dl, min, max, Settings.Background, Settings.Border, 1f, 4f);
        RichText.Outlined(dl, font, size,
            new Vector2(anchor.Center.X - phaseWidth / 2f, min.Y + pad), _autoPhase, colour);
        RichText.Outlined(dl, font, statusSize,
            new Vector2(anchor.Center.X - statusWidth / 2f, min.Y + pad + size), _autoStatus, colour);
        return min.Y;
    }

    private void DrawArmButton(float bannerTop)
    {
        if (_armed || _autoTask != null || !Settings.ShowStatusBanner)
            return;

        var rect = Button(RitualOffsets.WindowToPrimaryAction)?.GetClientRectCache;
        if (rect == null)
            return;

        var anchor = rect.Value;
        var size = ImGui.GetFontSize() * Settings.BannerScale;
        var gap = size * 1.6f;
        var label = _autoEnded ? "Run again" : "Defer highlighted";
        var button = ImGui.CalcTextSize(label) * Settings.BannerScale
                     + ImGui.GetStyle().FramePadding * 2f + Vector2.One;
        var bottom = bannerTop > 0f ? bannerTop - gap * 0.25f : anchor.Top - gap;
        var pos = new Vector2(anchor.Center.X - button.X / 2f, bottom - button.Y);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.SetNextWindowPos(pos);
        ImGui.SetNextWindowSize(button);
        ImGui.SetNextWindowBgAlpha(0f);
        ImGui.Begin("##exileritualarm", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PushFont(ImGui.GetFont(), ImGui.GetStyle().FontSizeBase * Settings.BannerScale);
        if (ImGui.Button(label, button))
            Arm();
        ImGui.PopFont();
        ImGui.End();
        ImGui.PopStyleVar();
    }

    private (string Text, Color Colour) PrepaidStateText(RitualPrepaidState state) =>
        state switch
        {
            RitualPrepaidState.None => ("", Color.Gainsboro),
            RitualPrepaidState.Prepaid => ("Paid", Color.Gainsboro),
            RitualPrepaidState.PriceIncreasing => ("Price up", Settings.CostColor),
            RitualPrepaidState.LastChance => ("Last", Settings.CostColorUnaffordable),
            _ => (((byte)state).ToString(), Color.Gainsboro),
        };

    private static float Width(ImFontPtr font, float size, string text) =>
        font.CalcTextSizeA(size, float.MaxValue, 0f, text).X;

    private static void Right(ImDrawListPtr dl, ImFontPtr font, float size, float right, float y,
        string text, Color colour) =>
        RichText.Outlined(dl, font, size, new Vector2(right - Width(font, size, text), y), text, colour);

    private string FormatValue(double value)
    {
        if (value <= 0)
            return "-";
        if (Settings.ExaltedPerDivine > 0 && value >= Settings.ExaltedPerDivine)
            return (value / Settings.ExaltedPerDivine).ToString("N1") + "d";
        if (Settings.ExaltedPerChaos > 0 && value >= Settings.ExaltedPerChaos)
            return (value / Settings.ExaltedPerChaos).ToString("N1") + "c";
        return value.ToString("N1") + "ex";
    }

    #endregion

    #region prices

    private Func<BaseItemType, double> _basePrice;
    private BaseItemType _divineBase;
    private BaseItemType _chaosBase;
    private bool _ritualOpen;

    private void RefreshRates()
    {
        try
        {
            _basePrice ??= GameController.PluginBridge.GetMethod<Func<BaseItemType, double>>("NinjaPrice.GetBaseItemTypeValue");
            if (_basePrice == null)
                return;

            _divineBase ??= GameController.Files.BaseItemTypes.Contents.Values.FirstOrDefault(b => b.BaseName == "Divine Orb");
            _chaosBase ??= GameController.Files.BaseItemTypes.Contents.Values.FirstOrDefault(b => b.BaseName == "Chaos Orb");

            var divine = _divineBase != null ? _basePrice(_divineBase) : 0;
            var chaos = _chaosBase != null ? _basePrice(_chaosBase) : 0;

            if (divine > 0)
                Settings.ExaltedPerDivine = (float)divine;
            if (chaos > 0)
                Settings.ExaltedPerChaos = (float)chaos;
        }
        catch
        {
        }
    }

    #endregion

    #region favours

    private void CacheFavours(List<NormalInventoryItem> items)
    {
        try
        {
            var offer = string.Join("|", items.Select(i => i.Item?.Path));
            if (offer == _offer)
                return;

            var price = GameController.PluginBridge.GetMethod<Func<Entity, double>>("NinjaPrice.GetValue");
            _favours = items.Select(i => Row(i.Item, price)).ToArray();
            _offer = _favours.All(f => f.Ready) ? offer : null;
        }
        catch (Exception e)
        {
            LogReadFailure($"favour name read failed - {e.Message}");
            _favours = null;
            _offer = null;
        }
    }

    private (string Name, Color Colour, double Raw, bool Ready) Row(Entity item, Func<Entity, double> price)
    {
        var mods = item?.GetComponent<Mods>();

        var name = !string.IsNullOrEmpty(mods?.UniqueName)
            ? mods.UniqueName
            : GameController.Files.BaseItemTypes.Translate(item?.Path)?.BaseName ?? "?";

        var colour = mods?.ItemRarity switch
        {
            ItemRarity.Magic => Color.FromArgb(136, 136, 255),
            ItemRarity.Rare => Color.FromArgb(255, 255, 119),
            ItemRarity.Unique => Color.FromArgb(175, 96, 37),
            _ => Color.White,
        };

        var value = price != null && item != null ? price(item) : 0;

        var ready = name != "?"
                    && (mods?.ItemRarity != ItemRarity.Unique || !string.IsNullOrEmpty(mods.UniqueName));

        return (name, colour, value, ready);
    }

    private FavourRow[] Rows(List<NormalInventoryItem> items, Dictionary<int, RitualOfferRecord> offers)
    {
        var multiplier = DeferMultiplier();

        CacheFavours(items);
        if (_favours == null)
            return Array.Empty<FavourRow>();

        var rows = new List<FavourRow>(items.Count);
        for (var i = 0; i < _favours.Length && i < items.Count; i++)
        {
            var key = 0;
            RitualOfferRecord? found = null;
            try
            {
                key = GameController.Memory.Read<int>(items[i].Address + RitualOffsets.ItemElementToOfferKey);
                if (key != 0 && offers.TryGetValue(key, out var match))
                    found = match;
            }
            catch
            {
            }

            if (found == null)
            {
                rows.Add(new FavourRow(
                    i,
                    key,
                    _favours[i].Name,
                    _favours[i].Colour,
                    -1,
                    0,
                    RitualPrepaidState.None,
                    0,
                    _favours[i].Raw,
                    false,
                    false,
                    false,
                    false));
                continue;
            }

            var record = found.Value;
            var notPurchasable = record.BaseCost == RitualOffsets.CostDeferred;
            var canDefer = !notPurchasable && record.Cost - Math.Ceiling(record.BaseCost * DeferralFloorRate) > 0;
            var value = _favours[i].Raw;
            rows.Add(new FavourRow(
                i,
                record.Key,
                _favours[i].Name,
                _favours[i].Colour,
                notPurchasable ? -1 : record.Cost,
                notPurchasable ? 0 : record.BaseCost,
                (RitualPrepaidState)record.PrepaidState,
                notPurchasable ? 0 : DeferFee(record.BaseCost, multiplier),
                value,
                !notPurchasable && canDefer && value >= Settings.MinDeferValue && Settings.MinDeferValue > 0,
                canDefer,
                record.Selected != 0,
                true));
        }

        if (Settings.SortByValue)
            rows.Sort((a, b) => { var c = b.Value.CompareTo(a.Value); return c != 0 ? c : a.Slot.CompareTo(b.Slot); });

        return rows.ToArray();
    }

    #endregion

    #region minimap

    private const string MapIconsFile = "Icons.png";
    private const string RitualAltarPath = "Metadata/Terrain/Leagues/Ritual/RitualRuneObject";

    private Controls.IconSheet[] _iconSheets;
    private TimeCache<(Vector2 Grid, bool Done)[]> _altars;

    private Controls.IconSheet[] IconSheets =>
        _iconSheets ??= new[] { Controls.IconSheet.Game(Graphics) };

    private static bool AltarDone(Entity altar)
    {
        var states = altar.GetComponent<StateMachine>()?.States;
        if (states == null)
            return false;

        foreach (var state in states)
            if (state.Name == "current_state")
                return state.Value >= 2;

        return false;
    }

    private (Vector2 Grid, bool Done)[] ScanAltars()
    {
        try
        {
            return GameController.EntityListWrapper.OnlyValidEntities
                .Where(e => e.Path == RitualAltarPath)
                .Select(e => (Grid: e.GridPos, Done: AltarDone(e)))
                .ToArray();
        }
        catch
        {
            return Array.Empty<(Vector2, bool)>();
        }
    }

    private void DrawMapIcons()
    {
        if (!Settings.ShowMapIcons)
            return;

        foreach (var altar in _altars.Value)
        {
            var index = altar.Done ? Settings.RitualDoneIconIndex : Settings.RitualIconIndex;
            var tint = altar.Done ? Settings.RitualDoneIconTint : Settings.RitualIconTint;
            var size = altar.Done ? Settings.RitualDoneIconSize : Settings.RitualIconSize;

            Graphics.DrawImageOnMap(MapIconsFile, SpriteHelper.GetUV((MapIconsIndex)index),
                tint, altar.Grid, altar.Grid, size, VisibleSubMap.Large);
        }
    }

    #endregion
}
