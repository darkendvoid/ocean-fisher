using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using OceanFisher.UI;

namespace OceanFisher.Windows;

/// <summary>Start / Pause (Resume) / Stop in one row that fills the available width (the Automator layout).</summary>
public static class ControlButtons
{
    public static void Draw(Plugin plugin, float height)
    {
        var runner = plugin.Runner;
        var busy = runner.IsBusy;
        var aboard = plugin.Ocean.Aboard;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var size = new Vector2((ImGui.GetContentRegionAvail().X - spacing * 2) / 3f, height);

        var blocker = busy || aboard ? null : plugin.Scheduler.CurrentBlocker;
        using (ImRaii.Disabled(busy || blocker != null))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Play, (aboard ? "Fish" : "Start") + "##ctlStart", size, ButtonKind.Accent))
                plugin.StartNext(out _);
        }
        Tooltip(busy ? "A voyage is already under way."
            : blocker != null ? $"Can't start now: {blocker}."
            : aboard ? "Fish the voyage you are on." : "Start the next voyage now: travel, board and fish it.");

        ImGui.SameLine();
        using (ImRaii.Disabled(!runner.Paused && !runner.CanPause))
        {
            var clicked = runner.Paused
                ? Widgets.IconLabelButton(FontAwesomeIcon.Play, "Resume##ctlPause", size, ButtonKind.Accent)
                : Widgets.IconLabelButton(FontAwesomeIcon.Pause, "Pause##ctlPause", size);
            if (clicked) runner.TogglePause();
        }
        Tooltip(runner.Paused ? "Carry on fishing from here."
            : runner.CanPause ? "Hold: no casting, hooking or walking until Resume, so you can fish by hand. The voyage goes on."
            : busy ? "Only once aboard: a hold before boarding could miss the ship." : "Nothing is running.");

        ImGui.SameLine();
        using (ImRaii.Disabled(!busy))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Stop, "Stop##ctlStop", size, ButtonKind.Danger))
                plugin.StopVoyage();
        }
        Tooltip(busy ? "Stop where it is and hand everything back (gearset, AutoHook, Automator)." : "Nothing is running.");
    }

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(text);
    }
}
