using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using OceanFisher.UI;
using OceanFisher.Windows.Tabs;

namespace OceanFisher.Windows;

/// <summary>Small window shown aboard during a voyage: the stop, spectral timer, plan, GP and points.</summary>
public sealed class VoyageOverlay : Window
{
    private readonly Plugin plugin;

    public VoyageOverlay(Plugin plugin) : base("Ocean Fisher voyage###OceanFisherOverlay",
        ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        IsOpen = false;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 60), MaximumSize = new Vector2(520, 400) };
    }

    public override bool DrawConditions() => plugin.Configuration.ShowOverlay && IsOpen;

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw() => DrawVoyage(plugin);

    /// <summary>The voyage under way: stop and timers, the plan, GP, points and fish. Shared with the mini window.</summary>
    public static void DrawVoyage(Plugin plugin)
    {
        var o = plugin.Ocean;
        var runner = plugin.Runner;
        var stats = runner.Stats;
        if (o.Stop is { } stop)
        {
            TabKit.TimeIconText(stop.Time, $"Stop {o.Zone + 1}/{o.Route?.Stops.Count ?? 3}: {stop.Name}");
            if (o.Fishing)
            {
                var text = $"Left in stop: {TabKit.Clock(o.SecondsLeftInZone)}";
                if (o.Spectral) text += $"   Spectral: {TabKit.Clock(o.SecondsLeftInSpectral(DateTime.Now))}";
                ImGui.TextColored(o.Spectral ? Theme.Accent : Theme.TextDim, text);
            }
        }
        else ImGui.TextUnformatted(runner.PhaseName);
        if (runner.Plan.Length > 0)
        {
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
            ImGui.TextUnformatted(runner.Plan);
            ImGui.PopTextWrapPos();
        }
        var gp = runner.Snapshot is { } s ? $"GP {s.Gp}/{s.MaxGp}   " : "";
        ImGui.TextColored(Theme.TextDim, $"{gp}Points {stats.Points:N0}   Fish {stats.Catches}");
    }
}
