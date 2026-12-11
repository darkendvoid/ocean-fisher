using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using OceanFisher.UI;

namespace OceanFisher.Windows;

/// <summary>Small window shown aboard during a voyage (stop, spectral timer, plan, GP, points). Stub for now.</summary>
public sealed class VoyageOverlay : Window
{
    private readonly Plugin plugin;

    public VoyageOverlay(Plugin plugin) : base("Ocean Fisher voyage###OceanFisherOverlay",
        ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        IsOpen = false;
    }

    public override bool DrawConditions() => plugin.Configuration.ShowOverlay && IsOpen;

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        ImGui.TextDisabled("Not implemented yet.");
    }
}
