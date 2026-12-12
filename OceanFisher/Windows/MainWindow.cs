using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using OceanFisher.UI;
using OceanFisher.Windows.Tabs;

namespace OceanFisher.Windows;

/// <summary>The tabbed main window: Status, Voyages, Fish, Settings, About.</summary>
public sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private readonly StatusTab status;
    private readonly VoyagesTab voyages;
    private readonly FishTab fish;
    private readonly SettingsTab settings;
    private readonly AboutTab about;

    public MainWindow(Plugin plugin) : base("Ocean Fisher###OceanFisherMain")
    {
        this.plugin = plugin;
        status = new StatusTab(plugin);
        voyages = new VoyagesTab(plugin);
        fish = new FishTab(plugin);
        settings = new SettingsTab(plugin);
        about = new AboutTab(plugin);
        Size = new Vector2(860, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(340, 240), MaximumSize = new Vector2(4000, 4000) };
        // Minimizing goes to the small floating status window instead of collapsing to the title bar.
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse;
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.WindowMinimize,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.MinimizeMainWindow(),
            ShowTooltip = () => ImGui.SetTooltip("Minimize to the small status window"),
        });
        IsOpen = plugin.Configuration.MainWindowOpen;
    }

    public override void OnOpen()
    {
        plugin.Configuration.MainWindowOpen = true;
        plugin.SaveConfig();
    }

    public override void OnClose()
    {
        plugin.Configuration.MainWindowOpen = false;
        plugin.SaveConfig();
    }

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        using var bar = ImRaii.TabBar("##tabs");
        if (!bar) return;
        Tab("Status", status.Draw);
        Tab("Voyages", voyages.Draw);
        Tab("Fish", fish.Draw);
        Tab("Settings", settings.Draw);
        Tab("About", about.Draw);
    }

    private static void Tab(string label, System.Action draw)
    {
        using var item = ImRaii.TabItem(label);
        if (item) Layout.ScrollRegion($"##{label}", draw);
    }
}
