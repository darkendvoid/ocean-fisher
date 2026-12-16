using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using OceanFisher.Core.Pure;
using OceanFisher.UI;

namespace OceanFisher.Windows.Tabs;

/// <summary>Small drawing helpers shared by the tabs and the overlay.</summary>
internal static class TabKit
{
    /// <summary>A hover tooltip for the item just drawn.</summary>
    public static void Tip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        using var tt = ImRaii.Tooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>
    /// The status line for the header and the mini window: what the run is doing, or while idle the next voyage.
    /// </summary>
    public static string StatusLine(Plugin plugin)
    {
        if (plugin.Runner.IsBusy) return plugin.Runner.Status;
        var scheduler = plugin.Scheduler;
        if (scheduler.NextPick is not { } next) return "No suitable voyage is open or coming up.";
        var forWhat = scheduler.NextPickFallback switch
        {
            Core.Pure.Goal.Points => scheduler.NextPickBest is { } best
                ? $", for points (nothing missing; lowest best, {best:N0})"
                : ", for points (nothing missing; no score recorded yet)",
            { } g => $", for {Core.Pure.GoalFallback.Name(g)} (nothing missing)",
            _ => "",
        };
        var line = $"Next: {next.Route.Label}, boarding {Local(next.BoardingStartUnix, "HH:mm")} ({Until(next.BoardingStartUnix)}){forWhat}";
        // Auto-join's own word (when it sets off, or what it's waiting for) goes on the next line.
        return plugin.Configuration.AutoJoin && scheduler.AutoDetail is { } detail ? line + "\n" + detail : line;
    }

    /// <summary>The state label: the phase while a voyage is under way ("Paused" while paused).</summary>
    public static string StateLabel(Plugin plugin) => plugin.Runner.Paused ? "Paused" : plugin.Runner.PhaseName;

    public static string TimeName(TimeOfDay t) => t switch
    {
        TimeOfDay.Day => "Day",
        TimeOfDay.Sunset => "Sunset",
        _ => "Night",
    };

    public static FontAwesomeIcon TimeIcon(TimeOfDay t) => t switch
    {
        TimeOfDay.Day => FontAwesomeIcon.Sun,
        TimeOfDay.Sunset => FontAwesomeIcon.CloudSun,
        _ => FontAwesomeIcon.Moon,
    };

    public static Vector4 TimeColor(TimeOfDay t) => t switch
    {
        TimeOfDay.Day => new Vector4(1f, 0.85f, 0.35f, 1f),
        TimeOfDay.Sunset => new Vector4(1f, 0.58f, 0.30f, 1f),
        _ => new Vector4(0.55f, 0.65f, 1f, 1f),
    };

    /// <summary>The time-of-day icon followed by <paramref name="text"/> on one line.</summary>
    public static void TimeIconText(TimeOfDay t, string text)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(TimeColor(t), TimeIcon(t).ToIconString());
        ImGui.SameLine(0, 5f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.TextUnformatted(text);
    }

    public static string Local(long unix, string format = "ddd HH:mm")
        => DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString(format);

    /// <summary>"in 12m 03s" / "in 1h 05m" / "now".</summary>
    public static string Until(long unix)
    {
        var s = unix - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (s <= 0) return "now";
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"in {(int)t.TotalHours}h {t.Minutes:00}m" : $"in {t.Minutes}m {t.Seconds:00}s";
    }

    public static string Clock(float seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    public static string Tug(Tug tug) => tug switch
    {
        Core.Pure.Tug.Weak => "!",
        Core.Pure.Tug.Strong => "!!",
        Core.Pure.Tug.Ferocious => "!!!",
        _ => "?",
    };
}
