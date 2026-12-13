using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using OceanFisher.UI;
using OceanFisher.Windows.Tabs;

namespace OceanFisher.Windows;

/// <summary>
/// The tabbed main window: a header with the run's state, then Status, Voyages, Fish, Settings and About, each drawn
/// into a region that fills the window and scrolls. Its title bar's minimize button swaps it for the mini window.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private readonly List<(string Title, Action Draw)> tabs;
    private readonly string tabBarId;
    private string? requestedTab;

    // Reopened on its own when the plugin loads: no keyboard focus as it appears, or the Esc meant for whatever you're
    // using (the plugin installer, after an update) would close this window instead. Update runs before the window is
    // begun, so the flag is cleared on the second frame's Update, after the first frame has used it.
    private bool restoredWithoutFocus;
    private bool seenFrame;

    private const string SettingsTitle = "Settings";

    public MainWindow(Plugin plugin) : base("Ocean Fisher###OceanFisherMain")
    {
        this.plugin = plugin;
        tabs = new List<(string, Action)>
        {
            ("Status", new StatusTab(plugin).Draw),
            ("Voyages", new VoyagesTab(plugin).Draw),
            ("Fish", new FishTab(plugin).Draw),
            (SettingsTitle, new SettingsTab(plugin).Draw),
            ("About", new AboutTab(plugin).Draw),
        };
        // ImGui remembers a tab bar's order for the whole game session (across plugin reloads), so the ID includes
        // the order: changing it in code then gives a fresh tab bar instead of the old order.
        tabBarId = "##tabs" + string.Join("|", tabs.ConvertAll(t => t.Title));

        Size = new Vector2(860, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(340, 240), MaximumSize = new Vector2(4000, 4000) };
        // The tabs scroll on their own; minimizing goes to the mini window instead of collapsing to the title bar.
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse;
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.WindowMinimize,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.MinimizeMainWindow(),
            ShowTooltip = () => ImGui.SetTooltip("Minimize to the small status window"),
        });

        IsOpen = plugin.Configuration.MainWindowOpen && !plugin.Configuration.MainWindowMinimized;
        if (IsOpen)
        {
            Flags |= ImGuiWindowFlags.NoFocusOnAppearing;
            restoredWithoutFocus = true;
        }
    }

    /// <summary>Open the window on its Settings tab.</summary>
    public void OpenSettings()
    {
        requestedTab = SettingsTitle;
        IsOpen = true;
        BringToFront();
    }

    public override void Update()
    {
        if (!restoredWithoutFocus) return;
        if (!seenFrame)
        {
            seenFrame = true;
            return;
        }
        Flags &= ~ImGuiWindowFlags.NoFocusOnAppearing;
        restoredWithoutFocus = false;
    }

    public override void OnOpen() => Remember(true);

    public override void OnClose() => Remember(false);

    private void Remember(bool open)
    {
        if (plugin.Configuration.MainWindowOpen == open) return;
        plugin.Configuration.MainWindowOpen = open;
        plugin.SaveConfig();
    }

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        DrawHeader();
        using var bar = ImRaii.TabBar(tabBarId, ImGuiTabBarFlags.FittingPolicyScroll);
        if (!bar) return;
        foreach (var (title, draw) in tabs)
        {
            var flags = requestedTab == title ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            using var item = ImRaii.TabItem(title, flags);
            if (!item) continue;
            ImGui.Spacing();
            Layout.ScrollRegion($"##{title}", draw);
        }
        requestedTab = null;
    }

    /// <summary>The state with its dot, then the run time and status (or the next voyage), shortened with "..." to fit.</summary>
    private void DrawHeader()
    {
        var runner = plugin.Runner;
        var color = Widgets.StateColor(runner.State);
        Widgets.StatusDot(color, pulse: runner.State == Core.RunState.Running);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, TabKit.StateLabel(plugin));
        ImGui.SameLine();
        var status = TabKit.StatusLine(plugin).Replace("\n", " · ");
        var text = runner.IsBusy ? $"· {Widgets.FormatElapsed(DateTime.Now - runner.Stats.StartedAt)} · {status}" : $"· {status}";
        ImGui.TextDisabled(Widgets.Ellipsize(text, ImGui.GetContentRegionAvail().X));
    }
}
