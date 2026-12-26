using System;
using System.Numerics;
using ExileImGui2;

namespace ExileRitual;

public partial class ExileRitual
{
    public override void DrawSettings()
    {
        try
        {
            ExileImGui2.Windows.TabBar("exileritual",
                ("Overlays", Overlays),
                ("Deferral", Deferral),
                ("Automation", Automation),
                ("Stats", StatsTab));
        }
        catch (Exception e)
        {
            ImGui.TextUnformatted(e.Message);
        }
    }

    private bool Overlays()
    {
        var changed = false;
        ImGui.TextDisabled("Hold SHIFT to move and resize the unanchored overlays - anchored ones follow the ritual window");

        if (Controls.Category("Tribute overlay"))
        {
            changed |= ImGui.Checkbox("Show tribute overlay", ref Settings.ShowTributePanel);

            if (ImGui.Button("Reset position"))
            {
                Settings.TributeX = -1;
                Settings.TributeY = -1;
                changed = true;
            }

            changed |= Controls.SliderInt("Tribute X", ref Settings.TributeX, 0, 4000);
            changed |= Controls.SliderInt("Tribute Y", ref Settings.TributeY, 0, 3000);
            changed |= Controls.SliderFloat("Tribute scale", ref Settings.TributeScale, 0.5f, 10f, null, "%.2f");
            changed |= Controls.ColorGrid("tributecolors", new[]
            {
                new Controls.ColorItem("Background", () => Settings.TributeBackground, v => Settings.TributeBackground = v),
                new Controls.ColorItem("Border", () => Settings.TributeBorder, v => Settings.TributeBorder = v),
                new Controls.ColorItem("Text", () => Settings.TributeTextColor, v => Settings.TributeTextColor = v),
            });
            changed |= Controls.SliderFloat("Border thickness", ref Settings.TributeBorderThickness, 0f, 5f, null, "%.1f");
            changed |= Controls.SliderFloat("Corner rounding", ref Settings.TributeRounding, 0f, 16f, null, "%.1f");
        }

        if (Controls.Category("Favour overlay"))
        {
            changed |= Controls.ToggleGrid("favourtoggles", new[]
            {
                new Controls.ToggleItem("Show favour overlay", () => Settings.ShowFavourPanel, v => Settings.ShowFavourPanel = v),
                new Controls.ToggleItem("Anchor to ritual window", () => Settings.AnchorFavourPanel, v => Settings.AnchorFavourPanel = v),
                new Controls.ToggleItem("Column headers", () => Settings.ShowColumnHeaders, v => Settings.ShowColumnHeaders = v),
                new Controls.ToggleItem("Deferral totals footer", () => Settings.ShowTotalDeferCost, v => Settings.ShowTotalDeferCost = v),
                new Controls.ToggleItem("Sort by value", () => Settings.SortByValue, v => Settings.SortByValue = v),
            }, 2);

            if (Settings.AnchorFavourPanel)
                ImGui.TextDisabled("Anchored to the ritual window");
            else
            {
                changed |= Controls.SliderInt("Overlay X", ref Settings.PanelX, 0, 4000);
                changed |= Controls.SliderInt("Overlay Y", ref Settings.PanelY, 0, 3000);
            }

            changed |= Controls.SliderInt("Overlay width", ref Settings.PanelW, 200, 1200);
            changed |= Controls.SliderFloat("Overlay scale", ref Settings.PanelScale, 0.5f, 4f, null, "%.2f");
            changed |= Controls.ColorGrid("panelcolors", new[]
            {
                new Controls.ColorItem("Background", () => Settings.Background, v => Settings.Background = v),
                new Controls.ColorItem("Border", () => Settings.Border, v => Settings.Border = v),
            });

            ImGui.SeparatorText("Columns");
            changed |= Controls.ToggleGrid("columntoggles", new[]
            {
                new Controls.ToggleItem("Favour", () => Settings.ShowColName, v => Settings.ShowColName = v),
                new Controls.ToggleItem("Cost", () => Settings.ShowColCost, v => Settings.ShowColCost = v),
                new Controls.ToggleItem("State", () => Settings.ShowColState, v => Settings.ShowColState = v),
                new Controls.ToggleItem("Value", () => Settings.ShowColValue, v => Settings.ShowColValue = v),
            }, 2);
        }

        if (Controls.Category("Deferred overlay"))
        {
            changed |= Controls.ToggleGrid("deferredtoggles", new[]
            {
                new Controls.ToggleItem("Show deferred overlay", () => Settings.ShowDeferredPanel, v => Settings.ShowDeferredPanel = v),
                new Controls.ToggleItem("Anchor to ritual window", () => Settings.AnchorDeferredPanel, v => Settings.AnchorDeferredPanel = v),
            }, 2);

            if (Settings.AnchorDeferredPanel)
                ImGui.TextDisabled("Anchored to the ritual window");
            else
            {
                changed |= Controls.SliderInt("Deferred X", ref Settings.DeferredX, 0, 4000);
                changed |= Controls.SliderInt("Deferred Y", ref Settings.DeferredY, 0, 3000);
            }

            changed |= Controls.SliderInt("Deferred width", ref Settings.DeferredW, 200, 1200);
            changed |= Controls.SliderFloat("Deferred scale", ref Settings.DeferredScale, 0.5f, 4f, null, "%.2f");
        }

        if (Controls.Category("Ritual window overlays"))
        {
            changed |= Controls.ToggleGrid("windowoverlaytoggles", new[]
            {
                new Controls.ToggleItem("Cost stamps on items", () => Settings.ShowCostStamps, v => Settings.ShowCostStamps = v),
                new Controls.ToggleItem("Highlight items to defer", () => Settings.ShowHighlights, v => Settings.ShowHighlights = v),
                new Controls.ToggleItem("Audience bar readout", () => Settings.ShowAudienceBar, v => Settings.ShowAudienceBar = v),
            }, 2);

            changed |= Controls.ColorGrid("itemcolors", new[]
            {
                new Controls.ColorItem("Affordable", () => Settings.CostColor, v => Settings.CostColor = v),
                new Controls.ColorItem("Too expensive", () => Settings.CostColorUnaffordable, v => Settings.CostColorUnaffordable = v),
                new Controls.ColorItem("Defer highlight", () => Settings.HighlightColor, v => Settings.HighlightColor = v),
            });
            changed |= Controls.SliderInt("Highlight thickness", ref Settings.HighlightThickness, 1, 8);
            changed |= Controls.SliderFloat("Cost stamp scale", ref Settings.CostScale, 0.5f, 5f, null, "%.2f");
        }

        if (Controls.Category("Ritual map icons"))
        {
            changed |= ImGui.Checkbox("Show ritual map icons", ref Settings.ShowMapIcons);

            changed |= Controls.IconPicker("ritualicon", IconSheets, ref Settings.RitualIconSheet,
                ref Settings.RitualIconIndex, ref Settings.RitualIconTint, ref Settings.RitualIconSize);
            ImGui.SameLine();
            ImGui.TextUnformatted("Not yet run");
            changed |= Controls.SliderInt("Not-yet-run icon size", ref Settings.RitualIconSize, 8, 128);

            changed |= Controls.IconPicker("ritualdoneicon", IconSheets, ref Settings.RitualDoneIconSheet,
                ref Settings.RitualDoneIconIndex, ref Settings.RitualDoneIconTint, ref Settings.RitualDoneIconSize);
            ImGui.SameLine();
            ImGui.TextUnformatted("Completed");
            changed |= Controls.SliderInt("Completed icon size", ref Settings.RitualDoneIconSize, 8, 128);
        }

        return changed;
    }

    private bool Deferral()
    {
        var changed = Controls.SliderFloat("Minimum value to defer (ex)", ref Settings.MinDeferValue, 0f, 500f, null, "%.1f");
        Controls.Tip("Favours worth at least this much get flagged and deferred. 0 turns deferring off.");
        changed |= Controls.SliderFloat("Minimum value to buy (ex)", ref Settings.MinBuyValue, 0f, 500f, null, "%.1f");
        Controls.Tip("Favours worth at least this much get bought (ctrl+click) as soon as you can afford them. What you cannot afford is deferred instead. 0 turns buying off.");
        changed |= ImGui.Checkbox("Patient Devotion (-50% defer cost)", ref Settings.PatientDevotion);
        ImGui.TextUnformatted($"Reduction: {DeferReduction()}%");
        if (_mapDeferCost != 0)
            ImGui.TextUnformatted($"Map modifiers: {_mapDeferCost:+#;-#;0}% deferral cost");
        else
            ImGui.TextDisabled("No ritual cost modifiers detected in this area");

        if (Controls.Category("Tribute offered to the King"))
        {
            ImGui.TextUnformatted($"Offered {OfferedTribute():N0} of {AudienceGoal:N0}");
            if (CanDeferWithOfferedTribute())
                ImGui.TextUnformatted($"Royal Lenience allocated - {OfferedHeadroom():N0} of deferral headroom");
            else
                ImGui.TextDisabled("Royal Lenience not allocated - offered tribute cannot pay deferrals");
        }

        if (Controls.Category("Currency"))
        {
            if (ImGui.Button(_basePrice == null ? "Connect to NinjaPricer" : "Refresh from NinjaPricer"))
            {
                RefreshRates();
                changed = true;
            }

            if (_basePrice == null)
            {
                ImGui.TextDisabled("NinjaPricer not connected - set the rates manually");
                changed |= Controls.SliderFloat("Exalted per chaos", ref Settings.ExaltedPerChaos, 1f, 1000f, null, "%.1f");
                changed |= Controls.SliderFloat("Exalted per divine", ref Settings.ExaltedPerDivine, 1f, 10000f, null, "%.1f");
            }
            else
            {
                ImGui.TextUnformatted($"Exalted per chaos: {Settings.ExaltedPerChaos:N1}");
                ImGui.TextUnformatted($"Exalted per divine: {Settings.ExaltedPerDivine:N1}");
                ImGui.TextDisabled("Live from NinjaPricer - refreshed when the ritual window opens");
            }
        }

        if (Controls.Category("Cached deferrals"))
        {
            if (_deferred.Count == 0)
                ImGui.TextDisabled("Nothing is deferred right now");
            else
                ImGui.TextUnformatted($"Tracking {_deferred.Count} favours");

            if (ImGui.Button("Clear all cached deferrals"))
                ImGui.OpenPopup("Clear deferred");

            if (ExileImGui2.Windows.ConfirmModal("Clear deferred", "Forget every tracked favour?", out var confirmed)
                && confirmed)
            {
                _deferred.Clear();
                ForgetKeys();
                _deferredDirty = true;
                changed = true;
            }
        }

        return changed;
    }

    private bool Automation()
    {
        var a = Settings.Automation;

        var key = a.AutoDeferKey.Value?.Key.ToString() ?? "None";
        var changed = a.AutoDeferKey.DrawPickerButton($"{key}##autodeferkey");
        ImGui.SameLine();
        ImGui.TextUnformatted("Start and stop the deferral loop");
        ImGui.TextDisabled("Escape stops a run in progress");

        changed |= ImGui.Checkbox("Spend Royal Lenience headroom", ref a.UseOfferedTribute);
        if (!CanDeferWithOfferedTribute())
            ImGui.TextDisabled("Royal Lenience not allocated - offered tribute cannot pay deferrals");
        else if (a.UseOfferedTribute)
            ImGui.TextDisabled($"Offered tribute covers {OfferedHeadroom():N0} of deferrals");

        if (Controls.Category("Input"))
        {
            changed |= Controls.Segmented("automationinput", ref a.InputMode,
                ("Humanized", RitualInputMode.Humanized),
                ("Instant", RitualInputMode.Instant));

            if (a.InputMode == RitualInputMode.Instant)
            {
                changed |= Controls.SliderInt("Instant delay min (ms)", ref a.InstantDelayMin, 0, 600);
                changed |= Controls.SliderInt("Instant delay max (ms)", ref a.InstantDelayMax, 0, 600);
            }
            else
            {
                changed |= Controls.SliderFloat("Speed", ref a.HumanizerSpeed, 50f, 150f, null, "%.0f%%");
            }
        }

        if (Controls.Category("Reroll"))
        {
            changed |= ImGui.Checkbox("Allow rerolls", ref a.AllowRerolls);
            ImGui.TextDisabled("Off - defer the current screen, then stop");
            changed |= ImGui.Checkbox("Save tribute for rerolls", ref a.SaveTributeForRerolls);
            Controls.Tip("On - favours that can still be deferred are bought on the last screen only. Off - they are bought on any screen as soon as you can afford them.");
            changed |= Controls.SliderFloat("Reserve percent of largest defer", ref a.ReservePercent, 0f, 200f, null, "%.0f");
            Controls.Tip("Percent of the biggest cycle defer total seen this run - all flagged favours combined, not one item's fee.");
            changed |= Controls.SliderInt("Reroll cost fallback", ref a.RerollBaseCost, 0, 5000);
            ImGui.TextDisabled("Used only when the reroll tooltip cannot be read");
            changed |= Controls.SliderInt("Max cycles", ref a.MaxCycles, 1, 100);
            ImGui.TextUnformatted($"Reroll cost now: {RerollCost():N0}   reserve: {Reserve():N0}");
        }

        if (Controls.Category("Always stop on"))
        {
            changed |= ImGui.InputTextMultiline("##stopitems", ref a.StopItems, 2048,
                new Vector2(-1f, ImGui.GetTextLineHeightWithSpacing() * 5f));
            ImGui.TextDisabled("One name per line, matched anywhere in the favour name");
            changed |= ImGui.Checkbox("Play a sound", ref a.PlayStopItemSound);
            if (a.PlayStopItemSound)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(ImGui.GetFontSize() * 6f);
                changed |= Controls.SliderFloat("Volume", ref a.StopItemSoundVolume, 0f, 2f, null, "%.2f");
            }
        }

        if (Controls.Category("When the loop ends"))
        {
            changed |= Controls.Segmented("automationfinish", ref a.OnFinish,
                ("Stop", RitualFinishAction.Stop),
                ("Offer to the king", RitualFinishAction.OfferToKing));
        }

        if (Controls.Category("Status banner"))
        {
            changed |= ImGui.Checkbox("Show banner and start button", ref Settings.ShowStatusBanner);
            changed |= Controls.SliderFloat("Banner scale", ref Settings.BannerScale, 0.5f, 4f, null, "%.2f");
        }

        return changed;
    }
}
