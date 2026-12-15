using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using OceanFisher.Core.Pure;
using OceanFisher.UI;
using PureIds = OceanFisher.Core.Pure.FishingIds;

namespace OceanFisher.Windows.Tabs;

/// <summary>Fish: pick a route and see, per stop, every fish with its bait, tug, bite window, points and fish log state.</summary>
internal sealed class FishTab
{
    private readonly Plugin plugin;
    private uint selectedRoute;
    private uint followedRoute;

    public FishTab(Plugin plugin) => this.plugin = plugin;

    public void Draw()
    {
        var routes = plugin.GameData.Routes;
        if (routes.Count == 0)
        {
            ImGui.TextDisabled("The game's ocean fishing tables couldn't be read.");
            return;
        }
        // Follow the voyage: when one starts (planned by a run, or the ship we're on) show its route. Only on a change,
        // so another route can still be picked by hand during the voyage.
        var voyageRoute = plugin.Ocean.Aboard ? plugin.Ocean.RouteId : plugin.Runner.IsBusy ? plugin.Runner.Voyage?.Route.Id ?? 0 : 0;
        if (voyageRoute != 0 && voyageRoute != followedRoute && routes.ContainsKey(voyageRoute)) selectedRoute = voyageRoute;
        followedRoute = voyageRoute;
        if (!routes.ContainsKey(selectedRoute)) selectedRoute = routes.Keys.Min();
        var current = routes[selectedRoute];

        ImGui.SetNextItemWidth(320f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        using (var combo = ImRaii.Combo("Route##fishRoute", $"{Line(current)}: {current.Name}"))
        {
            if (combo)
            {
                foreach (var r in routes.Values.OrderBy(r => r.Id))
                {
                    if (ImGui.Selectable($"{Line(r)}: {r.Name}##r{r.Id}", r.Id == selectedRoute)) selectedRoute = r.Id;
                }
            }
        }
        ImGui.SameLine();
        ImGui.TextDisabled("Points in dim with ~ are estimates until learned in play.");
        ImGui.Spacing();

        var nowStop = plugin.Ocean.Aboard && plugin.Ocean.RouteId == current.Id ? plugin.Ocean.Zone : -1;
        foreach (var stop in current.Stops)
        {
            var here = stop.Index == nowStop ? " - you are here" : "";
            var open = ImGui.CollapsingHeader($"Stop {stop.Index + 1}: {stop.Name} ({TabKit.TimeName(stop.Time)}){here}##stop{stop.Index}",
                ImGuiTreeNodeFlags.DefaultOpen);
            if (!open) continue;
            DrawSpot($"normal{stop.Index}", "Normal water", stop.MainSpotId, stop);
            DrawSpot($"spectral{stop.Index}", "Spectral current", stop.SpectralSpotId, stop);
        }
    }

    private static string Line(RouteInfo r) => r.Id <= Core.Game.LuminaGameData.LastIndigoRoute ? "Indigo" : "Second line";

    private void DrawSpot(string id, string title, uint spot, StopInfo stop)
    {
        var fish = plugin.FishData.FishAt(spot).OrderBy(f => f.Stars).ThenBy(f => f.Name).ToList();
        ImGui.TextDisabled(title);
        if (fish.Count == 0)
        {
            ImGui.TextDisabled("No fish data.");
            return;
        }
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;
        using var table = ImRaii.Table($"##fish{id}", 8, flags);
        if (!table) return;
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.TableSetupColumn("Fish", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("Stars", ImGuiTableColumnFlags.WidthFixed, 50f * scale);
        ImGui.TableSetupColumn("Bait", ImGuiTableColumnFlags.WidthStretch, 1.6f);
        ImGui.TableSetupColumn("Tug", ImGuiTableColumnFlags.WidthFixed, 40f * scale);
        ImGui.TableSetupColumn("Bite (s)", ImGuiTableColumnFlags.WidthFixed, 70f * scale);
        ImGui.TableSetupColumn("Points", ImGuiTableColumnFlags.WidthFixed, 70f * scale);
        ImGui.TableSetupColumn("Log", ImGuiTableColumnFlags.WidthFixed, 40f * scale);
        ImGui.TableSetupColumn("Keep", ImGuiTableColumnFlags.WidthFixed, 45f * scale);
        ImGui.TableHeadersRow();

        foreach (var f in fish)
        {
            ImGui.TableNextRow();
            var timeOk = Availability.TimeOk(f, stop.Time);
            ImGui.TableNextColumn();
            // A fish outside its time is dimmed and says when it bites, legendary or not: a blue name read as "can bite at
            // this stop" (Stonescale, sunset only, looked available in the day stop of Open Rhotano Sea).
            var onlyAt = timeOk ? null : $"Only at {string.Join(", ", f.Times!.Select(TabKit.TimeName))}.";
            var color = !timeOk ? Theme.TextDim : f.Legendary ? Theme.Accent : Theme.Text;
            ImGui.TextColored(color, f.Name);
            var tip = string.Join(" ", new[] { f.Legendary ? "Legendary: never desynthesized." : null, onlyAt }.Where(x => x != null));
            if (tip.Length > 0) TabKit.Tip(tip);
            if (!timeOk)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"({string.Join(", ", f.Times!.Select(TabKit.TimeName)).ToLowerInvariant()} only)");
                TabKit.Tip($"Doesn't bite at this stop: it is {TabKit.TimeName(stop.Time).ToLowerInvariant()} here. {onlyAt}");
            }
            if (f.NeedsIntuition)
            {
                ImGui.SameLine();
                ImGui.TextColored(Theme.Warning, "(intuition)");
                TabKit.Tip("Needs Fisher's Intuition: " + string.Join(", ", f.Intuition.Select(r => $"{r.Count} x {plugin.GameData.ItemName(r.ItemId)}")) + ".");
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(new string('*', f.Stars));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(BaitText(f));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(TabKit.Tug(f.Tug));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(WindowText(f));

            ImGui.TableNextColumn();
            if (f.PointsKnown) ImGui.TextUnformatted(f.Points.ToString());
            else
            {
                ImGui.TextColored(Theme.TextDim, $"~{f.Points}");
                TabKit.Tip("Estimated — learned in play");
            }

            ImGui.TableNextColumn();
            var meta = plugin.GameData.FishOf(f.ItemId);
            if (meta == null || !meta.IsInLog) ImGui.TextDisabled("-");
            else if (plugin.Reader.IsInFishLog(f.ItemId)) ImGui.TextColored(Theme.Success, "Yes");
            else ImGui.TextColored(Theme.Warning, "No");

            ImGui.TableNextColumn();
            DrawKeep(id, f);
        }
        ImGui.Spacing();
    }

    /// <summary>The per-fish "Keep" checkbox: kept fish are never desynthesized. Legendary fish are always kept (locked).</summary>
    private void DrawKeep(string id, FishInfo f)
    {
        var keep = plugin.Configuration.KeepItemIds;
        if (f.Legendary)
        {
            var locked = true;
            using (ImRaii.Disabled())
                ImGui.Checkbox($"##keep{id}{f.ItemId}", ref locked);
            TabKit.Tip("Legendary fish are always kept.");
            return;
        }
        var on = keep.Contains(f.ItemId);
        if (ImGui.Checkbox($"##keep{id}{f.ItemId}", ref on))
        {
            if (on) keep.Add(f.ItemId);
            else keep.Remove(f.ItemId);
            plugin.SaveConfig();
        }
        TabKit.Tip("Keep this fish: it is never desynthesized after a voyage.");
    }

    private string BaitText(FishInfo f)
    {
        var parts = new List<string>();
        foreach (var b in f.Baits.OrderByDescending(b => b.Best))
            parts.Add(PureIds.BaitName(b.BaitId));
        foreach (var m in f.Mooches.OrderByDescending(m => m.Best))
            parts.Add($"mooch {plugin.GameData.ItemName(m.BaitId)}");
        if (parts.Count == 0) return "?";
        return string.Join(", ", parts.Take(3)) + (parts.Count > 3 ? ", ..." : "");
    }

    private static string WindowText(FishInfo f)
    {
        var option = f.Baits.OrderByDescending(b => b.Best).Concat(f.Mooches.OrderByDescending(m => m.Best)).FirstOrDefault(b => b.Bite != null);
        if (option?.Bite is not { } w) return "?";
        return w.Max is { } max ? $"{w.Min:0.#}-{max:0.#}" : $"{w.Min:0.#}+";
    }
}
