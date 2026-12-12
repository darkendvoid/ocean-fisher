using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using OceanFisher.UI;
using OceanFisher.Windows.Tabs;

namespace OceanFisher.Windows;

/// <summary>
/// What the main window minimizes to: a small floating status panel with Start / Stop and Auto-join, and the
/// voyage under way while one is (stop, timers, plan, points). The title bar button brings the main window back.
/// </summary>
public sealed class MiniWindow : Window
{
    private const float Width = 300f;
    private readonly Plugin plugin;

    public MiniWindow(Plugin plugin)
        : base("Ocean Fisher###OceanFisherMini",
               ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
               | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
    {
        this.plugin = plugin;
        RespectCloseHotkey = false;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(Width, 0), MaximumSize = new Vector2(Width, 600) };
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.WindowMaximize,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.RestoreMainWindow(),
            ShowTooltip = () => ImGui.SetTooltip("Open the full window"),
        });
    }

    /// <summary>Closed with its own close button: nothing is minimized any more.</summary>
    public override void OnClose() => plugin.MiniWindowClosed();

    public override void PreDraw()
    {
        Theme.Push();
        // First appearance only: upper right. After that ImGui keeps wherever it was dragged.
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new Vector2(display.X * 0.8f, display.Y * 0.15f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
    }

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        var runner = plugin.Runner;
        var busy = runner.IsBusy;
        var color = runner.Paused ? Theme.Warning : busy ? Theme.Accent : Theme.Idle;

        // State and elapsed time, as in Automator's floating window.
        Widgets.StatusDot(color, pulse: busy && !runner.Paused);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, runner.Paused ? "Paused" : runner.PhaseName);
        var time = busy ? Widgets.FormatElapsed(DateTime.Now - runner.Stats.StartedAt) : "00:00:00";
        ImGui.SameLine(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(time).X);
        ImGui.AlignTextToFramePadding();
        if (busy) ImGui.TextUnformatted(time);
        else ImGui.TextDisabled(time);

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        if (busy && plugin.Ocean.Aboard) VoyageOverlay.DrawVoyage(plugin);
        else if (busy) ImGui.TextDisabled(runner.Status);
        else if (plugin.Scheduler.NextPick is { } next)
            ImGui.TextDisabled($"Next: {next.Route.Name}, boarding {TabKit.Local(next.BoardingStartUnix, "HH:mm")} ({TabKit.Until(next.BoardingStartUnix)})");
        else ImGui.TextDisabled("No suitable voyage is open or coming up.");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        ControlButtons.Draw(plugin, 32f * ImGuiHelpers.GlobalScale);

        // Auto-join on its own line: the switch, its label and what it's waiting for.
        var auto = plugin.Configuration.AutoJoin;
        if (Widgets.ToggleSwitch("##miniAutojoin", ref auto))
        {
            plugin.Configuration.AutoJoin = auto;
            plugin.SaveConfig();
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Auto-join");
        TabKit.Tip("Join voyages by itself, voyage after voyage.\n" + plugin.Scheduler.AutoStatus);
        if (auto && !busy)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
            ImGui.TextDisabled(plugin.Scheduler.AutoStatus);
            ImGui.PopTextWrapPos();
        }
    }
}
