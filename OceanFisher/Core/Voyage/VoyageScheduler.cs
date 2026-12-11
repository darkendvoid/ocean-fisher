using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Voyages;

/// <summary>One voyage in the schedule with what it is worth to the current goal.</summary>
public sealed record VoyageOption(
    Voyage Voyage, bool Eligible, double Score, int Uncaught, IReadOnlyList<string> BlueFish, bool Picked, string? Note);

/// <summary>
/// Chooses voyages from the game's schedule and (with Auto-join on) starts the runner at the right time: LeadMinutes
/// before boarding opens. The Auto line takes the better-scoring line of each slot (RouteScorer); a line whose
/// quest isn't done is skipped, and so, for the Missing-fish goal, is a voyage with nothing left to catch.
/// </summary>
public sealed class VoyageScheduler
{
    /// <summary>A voyage whose boarding closes in less than this isn't worth starting.</summary>
    public const long MinWindowSeconds = 120;

    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    private readonly Configuration config;
    private readonly LuminaGameData gameData;
    private readonly FishDatabase fishData;
    private readonly FishingStateReader reader;
    private readonly VoyageRunner runner;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly Func<StrategySettings> settingsFactory;
    private readonly Func<string, bool> pluginLoaded;
    private readonly ActivityLog activity;
    private DateTime nextCheck;
    private DateTime cachedAt = DateTime.MinValue;
    private string cacheKey = "";
    private List<VoyageOption> cache = new();

    public VoyageScheduler(Configuration config, LuminaGameData gameData, FishDatabase fishData, FishingStateReader reader,
        VoyageRunner runner, ICondition condition, IObjectTable objects, Func<StrategySettings> settingsFactory,
        Func<string, bool> pluginLoaded, ActivityLog activity)
    {
        this.config = config;
        this.gameData = gameData;
        this.fishData = fishData;
        this.reader = reader;
        this.runner = runner;
        this.condition = condition;
        this.objects = objects;
        this.settingsFactory = settingsFactory;
        this.pluginLoaded = pluginLoaded;
        this.activity = activity;
    }

    /// <summary>What auto-join is doing or waiting for, for the Status tab.</summary>
    public string AutoStatus { get; private set; } = "";

    /// <summary>True when this quest is done (the line's prerequisite).</summary>
    public static bool QuestDone(uint questId) => questId == 0 || QuestManager.IsQuestComplete(questId);

    private static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------------------------------------------------------------------------------------------------- options

    /// <summary>The next <paramref name="slots"/> boardings, both lines, scored for the current goal; the pick is marked.</summary>
    public IReadOnlyList<VoyageOption> Options(int slots)
    {
        var now = UnixNow;
        var key = $"{VoyageSchedule.SlotAt(now)}|{(now >= VoyageSchedule.BoardingStart(VoyageSchedule.SlotAt(now)) + 900 ? 1 : 0)}|{slots}|{config.Goal}|{config.Line}|{config.ChaseBlueFishInPointsMode}|{config.UseTripleHook}|{config.UseDoubleHook}";
        if (key == cacheKey && DateTime.Now - cachedAt < CacheFor) return cache;
        cacheKey = key;
        cachedAt = DateTime.Now;
        cache = Build(now, slots);
        return cache;
    }

    private List<VoyageOption> Build(long now, int slots)
    {
        var settings = settingsFactory();
        var voyages = VoyageSchedule.Upcoming(now, slots * 2, true, true, gameData.Routes, gameData.RouteTable);
        var options = new List<VoyageOption>();
        foreach (var v in voyages)
        {
            var eligible = RouteScorer.Eligible(v, QuestDone);
            var score = RouteScorer.Score(config.Goal, v, fishData, reader.IsInFishLog, QuestDone, null, settings);
            var uncaught = eligible
                ? (int)RouteScorer.Score(Goal.MissingFish, v, fishData, reader.IsInFishLog, QuestDone, null, settings)
                : 0;
            string? note = null;
            if (!eligible) note = "Quest not done";
            else if (!LineAllowed(v)) note = "Line not selected";
            options.Add(new VoyageOption(v, eligible, score, uncaught, BlueFishOn(v), false, note));
        }
        var pick = ChooseBest(options.Where(o => o.Voyage.BoardingStartUnix + 900 - now >= MinWindowSeconds), o => true);
        if (pick != null)
        {
            var i = options.FindIndex(o => o.Voyage == pick.Voyage);
            if (i >= 0) options[i] = options[i] with { Picked = true };
        }
        return options;
    }

    private bool LineAllowed(Voyage v) => config.Line switch
    {
        RouteLine.Indigo => v.Route.IndigoLine,
        RouteLine.SecondLine => !v.Route.IndigoLine,
        _ => true,
    };

    private bool Usable(VoyageOption o)
        => o.Eligible && LineAllowed(o.Voyage) && (config.Goal != Goal.MissingFish || o.Uncaught > 0);

    /// <summary>The best usable voyage of the earliest slot that has one.</summary>
    private VoyageOption? ChooseBest(IEnumerable<VoyageOption> options, Func<VoyageOption, bool> extra)
    {
        foreach (var slot in options.GroupBy(o => o.Voyage.BoardingStartUnix).OrderBy(g => g.Key))
        {
            var usable = slot.Where(o => Usable(o) && extra(o)).ToList();
            if (usable.Count == 0) continue;
            return usable.OrderByDescending(o => o.Score).First();
        }
        return null;
    }

    private IReadOnlyList<string> BlueFishOn(Voyage v)
    {
        var av = new Availability(fishData);
        var names = new List<string>();
        foreach (var stop in v.Route.Stops)
            foreach (var f in av.AtSpot(stop.SpectralSpotId))
                if (f.Legendary && Availability.TimeOk(f, stop.Time) && !names.Contains(f.Name)) names.Add(f.Name);
        return names;
    }

    // ------------------------------------------------------------------------------------------------------- picks

    /// <summary>
    /// The voyage to join: best of the earliest slot whose boarding still has <paramref name="minWindowLeft"/>
    /// seconds, on the allowed line(s). With <paramref name="skipAttempted"/>, not the slot last tried.
    /// </summary>
    public Voyage? Pick(long minWindowLeft = MinWindowSeconds, bool skipAttempted = false)
    {
        var now = UnixNow;
        var settings = settingsFactory();
        var allowIndigo = config.Line != RouteLine.SecondLine;
        var allowSecond = config.Line != RouteLine.Indigo;
        var voyages = VoyageSchedule.Upcoming(now, 6, allowIndigo, allowSecond, gameData.Routes, gameData.RouteTable)
            .Where(v => v.BoardingEndUnix - now >= minWindowLeft)
            .Where(v => !skipAttempted || v.BoardingStartUnix > runner.LastAttemptedBoarding)
            .ToList();
        var options = voyages.Select(v =>
        {
            var eligible = RouteScorer.Eligible(v, QuestDone);
            var score = eligible ? RouteScorer.Score(config.Goal, v, fishData, reader.IsInFishLog, QuestDone, null, settings) : 0;
            var uncaught = eligible && config.Goal == Goal.MissingFish ? (int)score : 1;
            return new VoyageOption(v, eligible, score, uncaught, Array.Empty<string>(), false, null);
        }).ToList();
        return ChooseBest(options, _ => true)?.Voyage;
    }

    /// <summary>Boarding start of the voyage we would join next (0 when there is none).</summary>
    public long NextVoyageUnix() => Pick(0, config.AutoJoin)?.BoardingStartUnix ?? 0;

    // ------------------------------------------------------------------------------------------------------ auto

    /// <summary>Call every frame: once a second, starts the runner when auto-join says it's time.</summary>
    public void Update(DateTime now)
    {
        if (now < nextCheck) return;
        nextCheck = now + TimeSpan.FromSeconds(1);
        if (!config.AutoJoin)
        {
            AutoStatus = "Auto-join is off";
            return;
        }
        if (runner.IsBusy)
        {
            AutoStatus = "A voyage is under way";
            return;
        }
        var voyage = Pick(MinWindowSeconds, skipAttempted: true);
        if (voyage == null)
        {
            AutoStatus = config.Goal == Goal.MissingFish ? "No upcoming voyage has fish left to catch" : "No suitable voyage soon";
            return;
        }
        var unix = UnixNow;
        var start = voyage.BoardingStartUnix - config.LeadMinutes * 60L;
        var local = DateTimeOffset.FromUnixTimeSeconds(voyage.BoardingStartUnix).ToLocalTime();
        if (unix < start)
        {
            AutoStatus = $"Next: {voyage.Route.Name} at {local:HH:mm}, leaving in {FormatWait(start - unix)}";
            return;
        }
        var blocked = Blocker();
        if (blocked != null)
        {
            AutoStatus = $"Waiting to join {voyage.Route.Name}: {blocked}";
            return;
        }
        AutoStatus = $"Joining {voyage.Route.Name}";
        if (!runner.Start(voyage, out var error))
        {
            activity.Add(LogLevel.Warning, $"Auto-join couldn't start {voyage.Route.Name}: {error}");
            AutoStatus = error;
        }
    }

    /// <summary>Why a voyage can't start right now (null when it can): other duties and queues, combat.</summary>
    public string? Blocker()
    {
        if (!pluginLoaded("Lifestream")) return "Lifestream isn't loaded";
        if (!pluginLoaded("vnavmesh")) return "vnavmesh isn't loaded";
        if (objects.LocalPlayer == null) return "the character isn't loaded";
        if (condition[ConditionFlag.InCombat]) return "in combat";
        if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95])
            return "in a duty";
        if (condition[ConditionFlag.InDutyQueue]) return "in a duty queue";
        return null;
    }

    private static string FormatWait(long seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m {t.Seconds:00}s";
    }
}
