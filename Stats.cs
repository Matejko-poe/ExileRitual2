using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore2;
using Newtonsoft.Json;

namespace ExileRitual;

public class StatEntry
{
    public int Seen { get; set; }
    public int Bought { get; set; }
    public long BoughtCost { get; set; }
    public int Deferred { get; set; }
    public long DeferredCost { get; set; }
}

public class StatsData
{
    public int TotalSeen { get; set; }
    public Dictionary<string, StatEntry> Items { get; set; } = new Dictionary<string, StatEntry>();
}

public partial class ExileRitual
{
    private StatsData _stats = new StatsData();
    private readonly HashSet<int> _statSeenKeys = new HashSet<int>();
    private bool _statsDirty;
    private DateTime _statsSaved = DateTime.MinValue;

    private string StatsPath => Path.Join(ConfigDirectory, "stats.json");

    private void LoadStats()
    {
        try
        {
            if (File.Exists(StatsPath))
                _stats = JsonConvert.DeserializeObject<StatsData>(File.ReadAllText(StatsPath)) ?? new StatsData();
        }
        catch
        {
            _stats = new StatsData();
        }
    }

    private void SaveStats()
    {
        _statsDirty = false;
        _statsSaved = DateTime.UtcNow;
        try
        {
            File.WriteAllText(StatsPath, JsonConvert.SerializeObject(_stats, Formatting.Indented));
        }
        catch
        {
        }
    }

    private StatEntry Stat(string name)
    {
        if (!_stats.Items.TryGetValue(name, out var entry))
            _stats.Items[name] = entry = new StatEntry();
        return entry;
    }

    // Counts every offered favour once (by its server key), however many times the window redraws.
    private void TrackSeen()
    {
        foreach (var row in _rows)
        {
            if (row.Key == 0 || string.IsNullOrEmpty(row.Name) || row.Name == "?" || !_statSeenKeys.Add(row.Key))
                continue;

            Stat(row.Name).Seen++;
            _stats.TotalSeen++;
            _statsDirty = true;
        }
    }

    private void RecordBought(FavourRow row)
    {
        var entry = Stat(row.Name);
        entry.Bought++;
        entry.BoughtCost += row.Cost;
        _statsDirty = true;
        LogMessage($"[ExileRitual] bought {row.Name} for {row.Cost:N0} tribute ({entry.Bought}x, {entry.BoughtCost:N0} total)");
    }

    private void RecordDeferred(IEnumerable<FavourRow> rows)
    {
        foreach (var row in rows)
        {
            var entry = Stat(row.Name);
            entry.Deferred++;
            entry.DeferredCost += row.Fee;
            _statsDirty = true;
            LogMessage($"[ExileRitual] deferred {row.Name} for {row.Fee:N0} tribute ({entry.Deferred}x, {entry.DeferredCost:N0} total)");
        }
    }

    private void FlushStats()
    {
        if (_statsDirty && DateTime.UtcNow - _statsSaved >= TimeSpan.FromSeconds(5))
            SaveStats();
    }

    private bool StatsTab()
    {
        var changed = false;
        var total = Math.Max(1, _stats.TotalSeen);
        var boughtCount = _stats.Items.Values.Sum(e => e.Bought);
        var boughtCost = _stats.Items.Values.Sum(e => e.BoughtCost);
        var deferredCount = _stats.Items.Values.Sum(e => e.Deferred);
        var deferredCost = _stats.Items.Values.Sum(e => e.DeferredCost);

        ImGui.TextUnformatted($"Offers seen: {_stats.TotalSeen:N0}   different favours: {_stats.Items.Count:N0}");
        ImGui.TextUnformatted($"Bought: {boughtCount:N0} for {boughtCost:N0} tribute");
        ImGui.TextUnformatted($"Deferred: {deferredCount:N0} for {deferredCost:N0} tribute");
        ImGui.TextDisabled("Only purchases and defers made by the automation are counted. Share = how often the favour shows up among all offers");

        if (ImGui.Button("Reset statistics"))
            ImGui.OpenPopup("Reset stats");

        if (ExileImGui2.Windows.ConfirmModal("Reset stats", "Delete all collected statistics?", out var confirmed) && confirmed)
        {
            _stats = new StatsData();
            _statSeenKeys.Clear();
            SaveStats();
            changed = true;
        }

        ImGui.Separator();
        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
                                      ImGuiTableFlags.Sortable | ImGuiTableFlags.SizingStretchProp;
        if (ImGui.BeginTable("##ritualstats", 8, flags, new System.Numerics.Vector2(-1f, ImGui.GetTextLineHeightWithSpacing() * 18f)))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Favour");
            ImGui.TableSetupColumn("Seen", ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending);
            ImGui.TableSetupColumn("Share %");
            ImGui.TableSetupColumn("Bought");
            ImGui.TableSetupColumn("Avg price");
            ImGui.TableSetupColumn("Spent");
            ImGui.TableSetupColumn("Deferred");
            ImGui.TableSetupColumn("Defer fees");
            ImGui.TableHeadersRow();

            var rows = _stats.Items.OrderByDescending(p => p.Value.Seen).ThenBy(p => p.Key).ToArray();
            var specs = ImGui.TableGetSortSpecs();
            if (specs.SpecsCount > 0)
            {
                var spec = specs.Specs[0];
                var desc = spec.SortDirection == ImGuiSortDirection.Descending;
                Func<KeyValuePair<string, StatEntry>, IComparable> key = spec.ColumnIndex switch
                {
                    0 => p => p.Key,
                    3 => p => p.Value.Bought,
                    4 => p => p.Value.Bought == 0 ? 0 : p.Value.BoughtCost / p.Value.Bought,
                    5 => p => p.Value.BoughtCost,
                    6 => p => p.Value.Deferred,
                    7 => p => p.Value.DeferredCost,
                    _ => p => p.Value.Seen,
                };
                rows = (desc ? rows.OrderByDescending(key) : rows.OrderBy(key)).ToArray();
            }

            foreach (var (name, e) in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Seen.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted((100.0 * e.Seen / total).ToString("0.00") + "%");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Bought.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Bought == 0 ? "-" : (e.BoughtCost / e.Bought).ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.BoughtCost.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Deferred.ToString("N0"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.DeferredCost.ToString("N0"));
            }

            ImGui.EndTable();
        }

        return changed;
    }
}
