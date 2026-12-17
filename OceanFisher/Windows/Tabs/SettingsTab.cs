using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using OceanFisher.Core.Pure;
using OceanFisher.UI;

namespace OceanFisher.Windows.Tabs;

/// <summary>
/// Settings: every option, in groups laid out as cards, each with a (?) explaining it. Saved the moment it changes;
/// number boxes once they stop changing.
/// </summary>
internal sealed class SettingsTab
{
    private readonly Plugin plugin;

    public SettingsTab(Plugin plugin) => this.plugin = plugin;

    private Configuration C => plugin.Configuration;

    public void Draw()
    {
        Layout.Grid("##settings", 340f, new List<Pane>
        {
            new("Goal & schedule", DrawGoal),
            new("Hand-off", DrawHandOff),
            new("Bait", DrawBait),
            new("Actions", DrawActions),
            new("After the voyage", DrawAfter),
            new("Advanced", DrawAdvanced),
        });
    }

    // ------------------------------------------------------------------------------------------------ the sections

    private void DrawGoal()
    {
        var goal = (int)C.Goal;
        if (Combo("Goal", ref goal, ["Points", "Missing from fish log", "Leveling"],
                "Points: the highest score per voyage (also plans for the end-of-voyage bonuses).\n" +
                "Missing from fish log: chases ocean fish you haven't caught yet. Where nothing is missing (a whole voyage, or a stop) it " +
                "plays for points, or for experience while Fisher is below level 100.\n" +
                "Leveling: points plus a flat bonus for every fish landed, for the experience; it ignores the Double / Triple Hook " +
                "minimum values and the blue-fish chase setting."))
        {
            C.Goal = (Goal)goal;
            Save();
        }
        var line = (int)C.Line;
        if (Combo("Line", ref line, ["Auto (better of the two)", "Indigo line", "Second line (Ruby / One River / Thavnair)"],
                "Which voyages to join. Auto scores both lines for the goal and takes the better; a line whose unlock quest isn't done is skipped."))
        {
            C.Line = (RouteLine)line;
            Save();
        }
        Toggle("Auto-join voyages", "Join voyages by itself, voyage after voyage (also the switch on the Status tab).", C.AutoJoin, v => C.AutoJoin = v);
        var lead = C.LeadMinutes;
        if (Int("Lead time (minutes)", ref lead, 0, 12,
                "How many minutes before boarding opens auto-join starts: the hand-off, the Fisher gearset, the trip to Limsa and bait shopping all take time."))
        {
            C.LeadMinutes = lead;
            SaveSoon();
        }
    }

    private void DrawHandOff()
    {
        Toggle("Pause Automator", "If Automator is running when a voyage starts, pause it (it stops Artisan and GatherBuddy cleanly) and resume it afterwards. " +
                                   "If it is resumed meanwhile it is paused again.", C.PauseAutomator, v => C.PauseAutomator = v);
        Toggle("Switch AutoHook off", "Turn AutoHook off while Ocean Fisher fishes (they would fight over the line) and back on afterwards, if it was on.",
            C.DisableAutoHook, v => C.DisableAutoHook = v);
        Toggle("Switch to the Fisher gearset", "Equip your Fisher gearset before the voyage (the one with the highest item level if you have several).",
            C.SwitchGearset, v => C.SwitchGearset = v);
        using (ImRaii.Disabled(!C.SwitchGearset))
            Toggle("Restore the gearset afterwards", "Put the gearset you were wearing back after the voyage.", C.RestoreGearset, v => C.RestoreGearset = v);
        Toggle("Repair gear", $"Once in Limsa, Repair All when any equipped item is below {Core.Pure.RepairPlanner.DefaultThreshold}%: self-repair with Dark Matter, " +
                              "or at the bait merchant when there isn't enough Dark Matter (or a crafter is too low); the log says which and why.",
            C.RepairGear, v => C.RepairGear = v);
    }

    private void DrawBait()
    {
        BaitTarget("Ragworm", C.RagwormTarget, v => C.RagwormTarget = v);
        BaitTarget("Krill", C.KrillTarget, v => C.KrillTarget = v);
        BaitTarget("Plump Worm", C.PlumpWormTarget, v => C.PlumpWormTarget = v);
        Toggle("Buy special baits", "Also buy, from Syneyhil in the Fishermen's Guild, the special baits the chosen route's chases need " +
                                     "(Pill Bug, Rat Tail, Glowworm, Northern Krill, Shrimp Cage Feeder). Baits not sold in Limsa are reported and those fish skipped.",
            C.BuySpecialBaits, v => C.BuySpecialBaits = v);
        using (ImRaii.Disabled(!C.BuySpecialBaits))
        {
            var target = C.SpecialBaitTarget;
            if (Int("Special bait stock", ref target, 0, 999, "Buy each special bait up to this many."))
            {
                C.SpecialBaitTarget = target;
                SaveSoon();
            }
        }
    }

    private void DrawActions()
    {
        Toggle("Double Hook", "Use Double Hook (400 GP) when the expected points of the bite are worth it.", C.UseDoubleHook, v => C.UseDoubleHook = v);
        Toggle("Triple Hook", "Use Triple Hook (700 GP) when the expected points of the bite are worth it.", C.UseTripleHook, v => C.UseTripleHook = v);
        Toggle("Identical Cast", "Use Identical Cast to repeat a valuable catch in a spectral current, and to repeat a fish still needed for an intuition requirement. " +
               "In a current it needs the GP for the Triple Hook that follows (350 + 700); GP that Thaliak's Favor and a cordial can put back before " +
               "the bite counts, each only when its own setting is on (and a cordial only when one is in the bags and off its recast).", C.UseIdenticalCast, v => C.UseIdenticalCast = v);
        Toggle("Makeshift Bait", "Mooch only takes large-sized fish and Mooch II (average-sized) has a 3-minute recast. Before casting for a fish to mooch " +
               "in an intuition or missing-fish chase, use Makeshift Bait (5 Angler's Art) when an average-sized catch couldn't be mooched otherwise; " +
               "Thaliak's Favor then leaves 5 stacks for it. In plain points play, only with 8 or more stacks.", C.UseMakeshiftBait, v => C.UseMakeshiftBait = v);
        Toggle("Prize Catch", "When a chase's fish to mooch couldn't be mooched if it came out average-sized (Mooch II recharging) and Makeshift Bait is " +
               "short of Angler's Art, use Prize Catch (200 GP) before the cast: the next fish hooked is large-sized, so Mooch takes it. Other bites are " +
               "let go while it is up. GP kept for a spectral current's Triple Hook is left alone, except for a fish missing from the fish log.\n" +
               "For points (not Leveling) too: a large-sized fish is worth double. In a spectral current it goes on before a cast while 700 GP stay " +
               "for a Triple Hook; in normal water when GP is full (before Chum).",
               C.UsePrizeCatch, v => C.UsePrizeCatch = v);
        Toggle("Chum", "Use Chum (100 GP: the next fish bites 40% sooner) before a cast for a fish whose intuition is running, keeping 200 GP for Surface Slap, " +
               "and before any cast when GP is full and would otherwise go to waste (the Triple Hook reserve is kept). Bites on a cast under Chum are " +
               "timed against bite windows shortened to match. Chum cancels the chance to mooch the last catch, so it is only used before casting fresh bait.",
               C.UseChum, v => C.UseChum = v);
        Toggle("Fish for spectral currents", "Before a stop's spectral current, a catch of the zone's \"Spectral\" fish (Spectral Coelacanth, " +
               "Spectral Grouper...) may start it, and nearly all points come in currents. Until the current has come (or under 1:30 is left, when " +
               "none can start), that fish is valued for the current it may start, so the bait goes to the one it bites best, and intuition chases " +
               "for points wait. Missing fish still come first in the Missing from fish log goal.",
               C.FishForSpectralCurrent, v => C.FishForSpectralCurrent = v);
        Toggle("Thaliak's Favor", "Use Thaliak's Favor to get GP back once Angler's Art has stacked up.", C.UseThaliaksFavor, v => C.UseThaliaksFavor = v);
        Toggle("Cordials", "Drink Hi-Cordials, Cordials and Watered Cordials from the bags when GP runs low.", C.UseCordials, v => C.UseCordials = v);
        var leveling = C.Goal == Goal.Leveling;
        const string levelingNote = "\nApplies to the Points and Missing from fish log goals; Leveling ignores it (greyed out while that goal is set).";
        using (ImRaii.Disabled(leveling))
            Toggle("Chase blue fish in Points mode", "Even when the goal is Points, go for the legendary fish in a spectral current (intuition chains included)." + levelingNote,
                C.ChaseBlueFishInPointsMode, v => C.ChaseBlueFishInPointsMode = v);
        using (ImRaii.Disabled(leveling))
        {
            var triple = C.TripleHookMinValue;
            if (Int("Triple Hook minimum value", ref triple, 0, 5000,
                    "A Triple Hook is only used when the expected points of the bite (points x fish yielded) reach this value, except " +
                    "late in a spectral current with GP that would otherwise be left unspent when it ends." + levelingNote))
            {
                C.TripleHookMinValue = triple;
                SaveSoon();
            }
            var dbl = C.DoubleHookMinValue;
            if (Int("Double Hook minimum value", ref dbl, 0, 5000,
                    "A Double Hook is only used when the expected points of the bite reach this value, except late in a spectral " +
                    "current with GP that would otherwise be left unspent when it ends." + levelingNote))
            {
                C.DoubleHookMinValue = dbl;
                SaveSoon();
            }
        }
    }

    private void DrawAfter()
    {
        Toggle("Desynthesize the catch", "After the voyage (including a voyage you boarded yourself and handed over with /ofish fish), desynthesize every " +
                                          "ocean fish in the bags except legendary ones and those on the keep list (needs desynthesis unlocked: Culinarian).",
            C.DesynthAfterVoyage, v => C.DesynthAfterVoyage = v);
        Toggle("Sell fish aboard when the bags run short", "The game won't cast with no free bag slot. Between stops, when the next stop could " +
                                                          "bring more new kinds of fish than there are free slots (or at once, when the bags are full), " +
                                                          "walk to the ship's Merchant & Mender and sell stacks the desynthesis would take anyway (never " +
                                                          "legendary fish or those on the keep list), then go back to the railing. Ashore, when the bags are too full for " +
                                                          "the desynthesis, sell a few stacks to the bait merchant on the dock first.",
            C.SellFishForRoom, v => C.SellFishForRoom = v);
        var results = C.ResultsSeconds;
        if (Int("Show the results for (seconds)", ref results, 0, 60,
                "How long the end-of-voyage results window stays up before Ocean Fisher closes it and carries on (0 closes it at once)."))
        {
            C.ResultsSeconds = results;
            SaveSoon();
        }
        ImGui.Spacing();
        ImGui.TextDisabled("Never desynthesize");
        Widgets.HelpMarker("Fish to keep. Tick \"Keep\" on a fish in the Fish tab to add it; remove it here or there. Legendary fish are always kept.");
        if (C.KeepItemIds.Count == 0)
        {
            ImGui.TextDisabled("Nothing on the keep list. Tick Keep on a fish in the Fish tab.");
        }
        uint? remove = null;
        foreach (var id in C.KeepItemIds)
        {
            var name = plugin.GameData.ItemName(id);
            ImGui.TextUnformatted(name.Length > 0 ? name : $"Item {id}");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Remove##keep{id}")) remove = id;
        }
        if (remove is { } r)
        {
            C.KeepItemIds.Remove(r);
            Save();
        }
        ImGui.TextDisabled("Legendary fish are always kept.");
    }

    private void DrawAdvanced()
    {
        Toggle("Prevent going AFK during a run", "While Ocean Fisher is running a voyage (including the wait at the dock), keep the game's " +
                                                 "inactivity timer at zero so you don't get the 5-minute AFK warning or get removed for inactivity.",
            C.PreventAfk, v => C.PreventAfk = v);
        Toggle("Show the voyage overlay", "A small window while aboard: the stop, spectral timer, the plan, GP and points.", C.ShowOverlay, v => C.ShowOverlay = v);
        Toggle("Debug Logging", "Write extra detail (every decision, phase changes, problems talking to other plugins) to the Dalamud log (/xllog), marked [Debug]. " +
                                 "Turn it on when reporting a problem and send dalamud.log.", C.DebugLogging, v => C.DebugLogging = v);
        ImGui.Spacing();
        ImGui.TextUnformatted($"Learned fish: {C.LearnedFish.Count}");
        Widgets.HelpMarker("Points and Double / Triple Hook yields observed in play for fish the data has no numbers for (the Thavnairian coast). " +
                   "They replace the estimates and are kept between sessions.");
        using (ImRaii.Disabled(C.LearnedFish.Count == 0))
        {
            if (ImGui.SmallButton("Forget learned values##forget"))
            {
                C.LearnedFish.Clear();
                Save();
                plugin.Activity.Add(Core.LogLevel.Info, "Learned values cleared; the estimates are used again after the plugin is reloaded.");
            }
        }
        TabKit.Tip("Clear everything learned. The estimates are used again after the plugin reloads.");
    }

    // ----------------------------------------------------------------------------------------------------- helpers

    private void Save() => plugin.SaveConfig();

    private void SaveSoon() => plugin.SaveConfigSoon();

    private void Toggle(string label, string tip, bool value, Action<bool> set)
    {
        var v = value;
        if (ImGui.Checkbox(label, ref v))
        {
            set(v);
            Save();
        }
        Widgets.HelpMarker(tip);
    }

    private static bool Combo(string label, ref int value, string[] options, string tip)
    {
        var changed = false;
        ImGui.TextUnformatted(label);
        Widgets.HelpMarker(tip);
        ImGui.SetNextItemWidth(-1f);
        using (var combo = ImRaii.Combo($"##{label}", options[Math.Clamp(value, 0, options.Length - 1)]))
        {
            if (combo)
            {
                for (var i = 0; i < options.Length; i++)
                {
                    if (!ImGui.Selectable(options[i], i == value)) continue;
                    value = i;
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static bool Int(string label, ref int value, int min, int max, string tip)
    {
        ImGui.SetNextItemWidth(110f * ImGuiHelpers.GlobalScale);
        var v = value;
        var edited = ImGui.InputInt($"{label}##{label}", ref v, 0);
        Widgets.HelpMarker(tip);
        if (!edited) return false;
        v = Math.Clamp(v, min, max);
        if (v == value) return false;
        value = v;
        return true;
    }

    private void BaitTarget(string name, int value, Action<int> set)
    {
        var v = value;
        if (Int($"{name} stock", ref v, 0, 999, $"Buy {name} up to this many before each voyage (0 = don't buy it)."))
        {
            set(v);
            SaveSoon();
        }
    }
}
