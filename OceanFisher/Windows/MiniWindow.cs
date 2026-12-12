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
/// Its size is fixed while running: the voyage and the status share one fixed slot.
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
        var color = Widgets.StateColor(runner.State);

        // State and elapsed time, as in Automator's floating window.
        Widgets.StatusDot(color, pulse: runner.State == Core.RunState.Running);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, TabKit.StateLabel(plugin));
        var time = busy ? Widgets.FormatElapsed(DateTime.Now - runner.Stats.StartedAt) : "00:00:00";
        ImGui.SameLine(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(time).X);
        ImGui.AlignTextToFramePadding();
        if (busy) ImGui.TextUnformatted(time);
        else ImGui.TextDisabled(time);

        // One fixed slot for the voyage aboard and the status ashore, so boarding doesn't resize the window. The child
        // pins the height even if a line (the stop's time-of-day icon) comes out a pixel taller than text.
        var style = ImGui.GetStyle();
        var slot = VoyageOverlay.FixedLines * ImGui.GetTextLineHeightWithSpacing() - style.ItemSpacing.Y;
        using (ImRaii.Child("##miniVoyage", new Vector2(0, slot), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground))
        {
            if (busy && plugin.Ocean.Aboard) VoyageOverlay.DrawVoyage(plugin, fixedLines: true);
            else Widgets.FixedLinesText(TabKit.StatusLine(plugin), VoyageOverlay.FixedLines);
        }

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
        // What auto-join is waiting for: one line, kept while a voyage runs so the window doesn't change size.
        if (auto) Widgets.FixedLinesText(busy ? "" : plugin.Scheduler.AutoStatus, 1);
    }
}
