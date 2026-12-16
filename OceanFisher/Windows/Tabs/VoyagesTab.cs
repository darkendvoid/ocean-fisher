using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using OceanFisher.UI;

namespace OceanFisher.Windows.Tabs;

/// <summary>Voyages: the next twelve boardings on both lines with what each is worth for the goal; the pick is highlighted.</summary>
internal sealed class VoyagesTab
{
    private readonly Plugin plugin;

    public VoyagesTab(Plugin plugin) => this.plugin = plugin;

    public void Draw()
    {
        var goal = plugin.Configuration.Goal switch
        {
            Core.Pure.Goal.MissingFish => "Missing from fish log",
            Core.Pure.Goal.Leveling => "Leveling",
            _ => "Points",
        };
        ImGui.TextDisabled($"Goal: {goal}. The highlighted voyage is the one Auto-join (and Start) would take.");
        ImGui.TextDisabled("Uncaught: fish of these stops missing from your log, at any time of day. Available: those this voyage can catch (its times of day, your baits).");
        ImGui.Spacing();

        var options = plugin.Scheduler.Options(12);
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp
                                      | ImGuiTableFlags.ScrollY;
        using var table = ImRaii.Table("##voyages", 8, flags, new Vector2(0, -1));
        if (!table) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Boarding", ImGuiTableColumnFlags.WidthFixed, 110f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Line", ImGuiTableColumnFlags.WidthFixed, 80f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Route", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Stops", ImGuiTableColumnFlags.WidthStretch, 1.6f);
        ImGui.TableSetupColumn("Blue fish", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Uncaught", ImGuiTableColumnFlags.WidthFixed, 70f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Available", ImGuiTableColumnFlags.WidthFixed, 70f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 70f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.TableHeadersRow();

        foreach (var o in options)
        {
            var v = o.Voyage;
            ImGui.TableNextRow();
            if (o.Picked) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(Theme.WithAlpha(Theme.Accent, 0.22f)));
            var dim = !o.Eligible || o.Note != null;

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(TabKit.Local(v.BoardingStartUnix));
            ImGui.TextColored(Theme.TextDim, TabKit.Until(v.BoardingStartUnix));

            ImGui.TableNextColumn();
            Text(v.Route.IndigoLine ? "Indigo" : "Second", dim);

            ImGui.TableNextColumn();
            Text(v.Route.Label, dim);
            if (o.Note != null) ImGui.TextColored(Theme.Warning, o.Note);
            else if (o.Fallback == Core.Pure.Goal.Points)
                ImGui.TextColored(Theme.TextDim, o.Best is { } best
                    ? $"No missing fish: best so far {best:N0} (the lowest is picked)"
                    : "No missing fish: no score recorded yet (picked first)");
            else if (o.Fallback is { } fb) ImGui.TextColored(Theme.TextDim, $"No missing fish: scored for {Core.Pure.GoalFallback.Name(fb)}");

            ImGui.TableNextColumn();
            foreach (var stop in v.Route.Stops) TabKit.TimeIconText(stop.Time, stop.Name);

            ImGui.TableNextColumn();
            if (o.BlueFish.Count == 0) ImGui.TextDisabled("-");
            else foreach (var name in o.BlueFish) ImGui.TextColored(Theme.Accent, name);

            ImGui.TableNextColumn();
            Text(o.Eligible ? o.Uncaught.ToString() : "-", dim);

            ImGui.TableNextColumn();
            if (!o.Eligible) Text("-", dim);
            else if (o.Available > 0 && !dim) ImGui.TextColored(Theme.Success, o.Available.ToString());
            else Text(o.Available.ToString(), dim);

            ImGui.TableNextColumn();
            Text(o.Eligible ? o.Score.ToString("N0") : "-", dim);
        }
    }

    private static void Text(string text, bool dim)
    {
        if (dim) ImGui.TextColored(Theme.TextDim, text);
        else ImGui.TextUnformatted(text);
    }
}
