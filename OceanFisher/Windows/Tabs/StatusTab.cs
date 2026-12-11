using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using OceanFisher.Core;
using OceanFisher.Core.Voyages;
using OceanFisher.UI;

namespace OceanFisher.Windows.Tabs;

/// <summary>Status: the phase, Start / Stop, auto-join, the voyage under way, and the Activity log.</summary>
internal sealed class StatusTab
{
    private readonly Plugin plugin;
    private int lastRevision = -1;

    public StatusTab(Plugin plugin) => this.plugin = plugin;

    public void Draw()
    {
        Layout.Panes("##status",
            new Pane("Voyage", DrawVoyage, 360f),
            new Pane("Activity", DrawActivity, 340f, "Clear##activityClear", () => plugin.Activity.Clear()));
    }

    private void DrawVoyage()
    {
        var runner = plugin.Runner;
        DrawState(runner);
        DrawDependencies();
        ImGui.Spacing();
        DrawControls(runner);
        ImGui.Spacing();
        if (runner.IsBusy && plugin.Ocean.Aboard) DrawCurrent(runner);
        else if (runner.IsBusy && runner.Voyage != null) DrawVoyageInfo("This voyage", runner.Voyage);
        else DrawNext(runner);
    }

    private static void DrawState(VoyageRunner runner)
    {
        var busy = runner.IsBusy;
        Widgets.StatusDot(busy ? Theme.Accent : Theme.Idle, busy);
        ImGui.SameLine();
        ImGui.TextUnformatted(runner.PhaseName);
        if (busy)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.TextDim, runner.Status);
            ImGui.PopTextWrapPos();
        }
    }

    private void DrawDependencies()
    {
        foreach (var (name, why) in new[] { ("Lifestream", "travel to Limsa Lominsa"), ("vnavmesh", "walking to Dryskthota and the railing") })
        {
            if (plugin.Scheduler.IsLoaded(name)) continue;
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Danger, $"{name} isn't installed or loaded. It is required for {why}.");
            ImGui.PopTextWrapPos();
        }
        if (!plugin.Hooks.Enabled)
            ImGui.TextColored(Theme.Danger, "The fishing hooks failed to set up; see /xllog.");
    }

    private void DrawControls(VoyageRunner runner)
    {
        var size = new Vector2(150f * ImGuiHelpers.GlobalScale, 0);
        var blocker = plugin.Scheduler.CurrentBlocker;
        var aboard = plugin.Ocean.Aboard;
        using (ImRaii.Disabled(runner.IsBusy || (blocker != null && !aboard)))
        {
            if (Widgets.AccentButton(aboard ? "Fish this voyage" : "Start next voyage", size)) plugin.StartNext(out _);
        }
        if (!runner.IsBusy && blocker != null && !aboard)
        {
            TabKit.Tip($"Can't start now: {blocker}.");
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Warning, $"Can't start now: {blocker}.");
            ImGui.PopTextWrapPos();
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(!runner.IsBusy))
        {
            if (Widgets.DangerButton("Stop", new Vector2(90f * ImGuiHelpers.GlobalScale, 0))) plugin.StopVoyage();
        }
        TabKit.Tip("Stops where it is, closes the NPC windows and hands everything back (gearset, AutoHook, Automator).");

        var auto = plugin.Configuration.AutoJoin;
        if (Widgets.ToggleSwitch("##autojoin", ref auto))
        {
            plugin.Configuration.AutoJoin = auto;
            plugin.SaveConfig();
        }
        ImGui.SameLine();
        ImGui.TextUnformatted("Auto-join");
        TabKit.Tip("Join voyages by itself: starts the hand-off the set number of minutes before boarding opens, picks the line " +
                   "and voyage that suit the goal, and carries on voyage after voyage.");
        ImGui.TextColored(Theme.TextDim, plugin.Scheduler.AutoStatus);
    }

    private void DrawNext(VoyageRunner runner)
    {
        var voyage = plugin.Scheduler.NextPick;
        if (voyage == null)
        {
            Widgets.SectionHeader("Next voyage");
            ImGui.TextDisabled("No suitable voyage is open or coming up.");
        }
        else DrawVoyageInfo("Next voyage", voyage);
        if (runner.LastStats is { } last)
        {
            ImGui.Spacing();
            Widgets.SectionHeader("Last voyage");
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(last.Summary());
            ImGui.PopTextWrapPos();
        }
    }

    private static void DrawVoyageInfo(string title, Core.Pure.Voyage voyage)
    {
        Widgets.SectionHeader(title);
        Widgets.KeyValue("Route", voyage.Route.Name);
        Widgets.KeyValue("Line", voyage.Route.IndigoLine ? "Indigo" : "Second line");
        Widgets.KeyValue("Boarding", $"{TabKit.Local(voyage.BoardingStartUnix)} ({TabKit.Until(voyage.BoardingStartUnix)})");
        foreach (var stop in voyage.Route.Stops)
            TabKit.TimeIconText(stop.Time, stop.Name);
    }

    private void DrawCurrent(VoyageRunner runner)
    {
        var o = plugin.Ocean;
        var stats = runner.Stats;
        Widgets.SectionHeader("Current voyage");
        Widgets.KeyValue("Route", o.Route?.Name ?? stats.Route);
        if (o.Stop is { } stop)
        {
            Widgets.KeyValue("Stop", $"{o.Zone + 1} / {o.Route?.Stops.Count ?? 3}: {stop.Name}");
            TabKit.TimeIconText(stop.Time, $"{TabKit.TimeName(stop.Time)}");
        }
        if (o.Fishing)
        {
            Widgets.KeyValue("Time left in stop", TabKit.Clock(o.SecondsLeftInZone));
            if (o.Spectral)
                Widgets.KeyValue("Spectral current", $"about {TabKit.Clock(o.SecondsLeftInSpectral(DateTime.Now))} left", Theme.Accent);
        }
        Widgets.KeyValue("Points", stats.Points.ToString("N0"));
        Widgets.KeyValue("Fish landed", stats.Catches + (stats.BlueFish > 0 ? $" ({stats.BlueFish} blue)" : ""));
        if (runner.Snapshot is { } snap) Widgets.KeyValue("GP", $"{snap.Gp} / {snap.MaxGp}");

        var missions = o.Missions();
        if (missions.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled("Missions");
            foreach (var m in missions)
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(m.Done ? Theme.Success : Theme.Text, $"{(m.Done ? "Done" : $"{m.Progress}/{m.Target}")}  {m.Text}");
                ImGui.PopTextWrapPos();
            }
        }
        if (runner.Plan.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled("Plan");
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(runner.Plan);
            ImGui.PopTextWrapPos();
        }
    }

    private void DrawActivity()
    {
        var log = plugin.Activity;
        var height = Layout.PaneFillsHeight ? -1f : 260f * ImGuiHelpers.GlobalScale;
        using var region = ImRaii.Child("##log", new Vector2(0, height), false);
        if (!region) return;
        var atBottom = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 2f;
        if (log.Entries.Count == 0) ImGui.TextDisabled("Nothing yet.");
        ImGui.PushTextWrapPos(0);
        foreach (var entry in log.Entries)
            ImGui.TextColored(Widgets.LevelColor(entry.Level), $"{entry.Time:HH:mm:ss}  {entry.Message}");
        ImGui.PopTextWrapPos();
        // Follow new lines while at the bottom.
        if (log.Revision != lastRevision)
        {
            if (lastRevision < 0 || atBottom) ImGui.SetScrollHereY(1f);
            lastRevision = log.Revision;
        }
    }
}
