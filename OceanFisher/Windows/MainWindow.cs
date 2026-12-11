using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using OceanFisher.Core;
using OceanFisher.UI;

namespace OceanFisher.Windows;

/// <summary>The tabbed main window. Every tab is a stub for now.</summary>
public sealed class MainWindow : Window
{
    private readonly Plugin plugin;

    public MainWindow(Plugin plugin) : base("Ocean Fisher###OceanFisherMain")
    {
        this.plugin = plugin;
        Size = new Vector2(820, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(340, 240), MaximumSize = new Vector2(4000, 4000) };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    }

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        using var bar = ImRaii.TabBar("##tabs");
        if (!bar) return;
        Tab("Status", DrawStatus);
        Tab("Voyages", () => ImGui.TextDisabled("Not implemented yet."));
        Tab("Fish", () => ImGui.TextDisabled("Not implemented yet."));
        Tab("Settings", () => ImGui.TextDisabled("Not implemented yet."));
        Tab("About", () => ImGui.TextWrapped("Ocean Fisher: automatic ocean fishing. By darkendvoid."));
    }

    private static void Tab(string label, System.Action draw)
    {
        using var item = ImRaii.TabItem(label);
        if (item) Layout.ScrollRegion($"##{label}", draw);
    }

    private void DrawStatus()
    {
        ImGui.TextDisabled("Not implemented yet.");
        ImGui.Spacing();
        Widgets.SectionHeader("Activity");
        foreach (var entry in plugin.Activity.Entries)
            ImGui.TextColored(Widgets.LevelColor(entry.Level), $"{entry.Time:HH:mm:ss}  {entry.Message}");
    }
}
