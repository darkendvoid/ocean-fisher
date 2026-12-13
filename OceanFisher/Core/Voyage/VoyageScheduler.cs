using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Voyages;

/// <summary>
/// One voyage in the schedule with what it is worth to the current goal. For the Missing-fish goal, a voyage with
/// nothing missing is scored for <paramref name="Fallback"/> instead (points, or experience below the level cap).
/// </summary>
public sealed record VoyageOption(
    Voyage Voyage, bool Eligible, double Score, int Uncaught, IReadOnlyList<string> BlueFish, bool Picked, string? Note,
    Goal? Fallback = null);

/// <summary>
/// Chooses voyages from the game's schedule and (with Auto-join on) starts the runner at the right time: LeadMinutes
/// before boarding opens. The Auto line takes the better-scoring line of each slot (RouteScorer); a line whose
/// quest isn't done is skipped. For the Missing-fish goal a voyage with fish left to catch comes first; when no voyage
/// of the slot has any, the slot is still taken, picked for points (or experience below the level cap).
/// </summary>
public sealed class VoyageScheduler
{
    /// <summary>A voyage whose boarding closes in less than this isn't worth starting.</summary>
    public const long MinWindowSeconds = 120;

    private static readonly TimeSpan RebuildAfter = TimeSpan.FromSeconds(60);
    private const int DefaultSlots = 12;

    private readonly Configuration config;
    private readonly LuminaGameData gameData;
    private readonly FishDatabase fishData;
    private readonly FishingStateReader reader;
    private readonly VoyageRunner runner;
    private readonly FishingHooks hooks;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly Func<StrategySettings> settingsFactory;
    private readonly Func<string, bool> pluginLoaded;
    private readonly ActivityLog activity;
    private DateTime nextCheck;
    private DateTime builtAt = DateTime.MinValue;
    private string builtKey = "";
    private int slots = DefaultSlots;
    private List<VoyageOption> scored = new();
    private IReadOnlyList<VoyageOption> view = Array.Empty<VoyageOption>();
    private long failedSlot;
    // Auto-join's own runs: a run that ends before registering may try the same voyage again, a few times.
    private const int MaxAutoTries = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
    private long autoSlot, userSkippedSlot;
    private int autoTries;
    private bool autoRunning;
    private DateTime retryAt;
    private bool lifestreamLoaded, vnavmeshLoaded;

    /// <summary>Fisher's level (0 when unknown): below the cap, the Missing goal falls back on experience, not points.</summary>
    public Func<int> FisherLevel { get; set; } = () => 0;

    public VoyageScheduler(Configuration config, LuminaGameData gameData, FishDatabase fishData, FishingStateReader reader,
        VoyageRunner runner, FishingHooks hooks, ICondition condition, IObjectTable objects, Func<StrategySettings> settingsFactory,
        Func<string, bool> pluginLoaded, ActivityLog activity)
    {
        this.config = config;
        this.gameData = gameData;
        this.fishData = fishData;
        this.reader = reader;
        this.runner = runner;
        this.hooks = hooks;
        this.condition = condition;
        this.objects = objects;
        this.settingsFactory = settingsFactory;
        this.pluginLoaded = pluginLoaded;
        this.activity = activity;
    }

    /// <summary>What auto-join is doing or waiting for, for the Status tab.</summary>
    public string AutoStatus { get; private set; } = "";

    /// <summary>
    /// What auto-join adds to the status line under "Next: ..." ("Auto-join sets off in 1h 7m", "Waiting to join ...:
    /// ..."), or null when it adds nothing (off, a voyage under way, no voyage to join).
    /// </summary>
    public string? AutoDetail { get; private set; }

    /// <summary>Why a voyage can't start right now (null when it can), as of the last once-a-second check.</summary>
    public string? CurrentBlocker { get; private set; }

    /// <summary>The voyage Start / Auto-join would take, as of the last check (cached; free to read every frame).</summary>
    public Voyage? NextPick { get; private set; }

    /// <summary>Set when <see cref="NextPick"/> has no missing fish and was picked for this goal instead.</summary>
    public Goal? NextPickFallback { get; private set; }

    /// <summary>Lifestream / vnavmesh loaded, as of the last check (the plugin list is not enumerated per frame).</summary>
    public bool IsLoaded(string internalName) => internalName switch
    {
        "Lifestream" => lifestreamLoaded,
        "vnavmesh" => vnavmeshLoaded,
        _ => pluginLoaded(internalName),
    };

    /// <summary>True when this quest is done (the line's prerequisite).</summary>
    public static bool QuestDone(uint questId) => questId == 0 || QuestManager.IsQuestComplete(questId);

    private static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // ---------------------------------------------------------------------------------------------------- options

    /// <summary>
    /// The next boardings, both lines, scored for the current goal; the pick is marked. Cached: the scoring is rebuilt
    /// from <see cref="Update"/> when the slot, goal, settings or fish log change (or every minute), never per frame.
    /// </summary>
    public IReadOnlyList<VoyageOption> Options(int count)
    {
        if (count != slots)
        {
            slots = count;
            builtKey = "";
        }
        if (scored.Count == 0 && builtKey.Length == 0) Rebuild(UnixNow, DateTime.Now);
        return view;
    }

    private string CacheKey(long now)
    {
        var slot = VoyageSchedule.SlotAt(now);
        var open = now >= VoyageSchedule.BoardingStart(slot) + 900 ? 1 : 0;
        return $"{slot}|{open}|{slots}|{config.Goal}|{GoalFallback.When(FisherLevel())}|{config.Line}|{config.StrategyKey()}|{config.AutoJoin}|{runner.LastAttemptedBoarding}|{failedSlot}|" +
               $"{config.BuySpecialBaits}|{config.SpecialBaitTarget}|{config.RagwormTarget}|{config.KrillTarget}|{config.PlumpWormTarget}|{runner.LastStats?.StartedAt.Ticks}";
    }

    private void Rebuild(long now, DateTime at)
    {
        builtKey = CacheKey(now);
        builtAt = at;
        scored = Build(now);
        Refresh(now);
    }

    private bool HasBait(uint id) => BaitPolicy.WillHave(config, id);

    private List<VoyageOption> Build(long now)
    {
        var settings = settingsFactory();
        var fallback = GoalFallback.When(FisherLevel());
        var voyages = VoyageSchedule.Upcoming(now, slots * 2, true, true, gameData.Routes, gameData.RouteTable);
        var options = new List<VoyageOption>();
        foreach (var v in voyages)
        {
            var eligible = RouteScorer.Eligible(v, QuestDone);
            var score = RouteScorer.Score(config.Goal, v, fishData, reader.IsInFishLog, QuestDone, HasBait, settings);
            var uncaught = eligible
                ? (int)RouteScorer.Score(Goal.MissingFish, v, fishData, reader.IsInFishLog, QuestDone, HasBait, settings)
                : 0;
            string? note = null;
            if (!eligible) note = "Quest not done";
            else if (!LineAllowed(v)) note = "Line not selected";
            Goal? fellBack = null;
            if (eligible && config.Goal == Goal.MissingFish && uncaught == 0)
            {
                fellBack = fallback;
                score = RouteScorer.Score(fallback, v, fishData, reader.IsInFishLog, QuestDone, HasBait, settings);
            }
            options.Add(new VoyageOption(v, eligible, score, uncaught, BlueFishOn(v), false, note, fellBack));
        }
        return options;
    }

    /// <summary>Marks the pick (cheap; the window left shrinks every second) and caches the pick for the Status tab.</summary>
    private void Refresh(long now)
    {
        var pick = ChooseBest(scored.Where(o => OpenEnough(o.Voyage, now, MinWindowSeconds, config.AutoJoin)));
        var list = new List<VoyageOption>(scored.Count);
        foreach (var o in scored)
            list.Add(pick != null && o.Voyage == pick.Voyage ? o with { Picked = true } : o);
        view = list;
        NextPick = pick?.Voyage;
        NextPickFallback = pick?.Fallback;
    }

    private bool OpenEnough(Voyage v, long now, long minWindowLeft, bool skipAttempted)
        => v.BoardingEndUnix - now >= minWindowLeft && (!skipAttempted || !Skipped(v));

    /// <summary>
    /// Auto-join leaves a slot alone once it was registered for, once a start failed, once the user stopped auto-join's
    /// run for it, or after <see cref="MaxAutoTries"/> runs for it ended before registering.
    /// </summary>
    private bool Skipped(Voyage v)
        => v.BoardingStartUnix <= Math.Max(Math.Max(runner.LastAttemptedBoarding, failedSlot), userSkippedSlot)
           || (v.BoardingStartUnix == autoSlot && autoTries >= MaxAutoTries);

    private bool LineAllowed(Voyage v) => config.Line switch
    {
        RouteLine.Indigo => v.Route.IndigoLine,
        RouteLine.SecondLine => !v.Route.IndigoLine,
        _ => true,
    };

    private bool Usable(VoyageOption o) => o.Eligible && LineAllowed(o.Voyage);

    /// <summary>
    /// The best usable voyage of the earliest slot that has one. Missing-fish goal: a voyage with fish left to catch
    /// first (most of them); with none in the slot, the best for the fallback goal, so the round isn't skipped.
    /// </summary>
    private VoyageOption? ChooseBest(IEnumerable<VoyageOption> options)
    {
        foreach (var slot in options.GroupBy(o => o.Voyage.BoardingStartUnix).OrderBy(g => g.Key))
        {
            var usable = slot.Where(Usable).ToList();
            if (usable.Count == 0) continue;
            if (config.Goal == Goal.MissingFish && usable.Any(o => o.Uncaught > 0))
                usable = usable.Where(o => o.Uncaught > 0).ToList();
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
    /// seconds, on the allowed line(s). With <paramref name="skipAttempted"/>, not the slot last tried. Uses the cached
    /// scoring (at most a minute old), so it is cheap.
    /// </summary>
    public Voyage? Pick(long minWindowLeft = MinWindowSeconds, bool skipAttempted = false)
    {
        var now = UnixNow;
        if (scored.Count == 0) Rebuild(now, DateTime.Now);
        return ChooseBest(scored.Where(o => OpenEnough(o.Voyage, now, minWindowLeft, skipAttempted)))?.Voyage;
    }

    /// <summary>Boarding start of the voyage auto-join would take next (0 when there is none); same rule as auto-join.</summary>
    public long NextVoyageUnix() => NextPick?.BoardingStartUnix ?? 0;

    // ------------------------------------------------------------------------------------------------------ auto

    /// <summary>Call every frame: once a second, refreshes the cached pick / blocker and starts the runner when auto-join says it's time.</summary>
    public void Update(DateTime now)
    {
        if (now < nextCheck) return;
        nextCheck = now + TimeSpan.FromSeconds(1);

        lifestreamLoaded = pluginLoaded("Lifestream");
        vnavmeshLoaded = pluginLoaded("vnavmesh");
        CurrentBlocker = Blocker();
        var unix = UnixNow;
        if (scored.Count == 0 || now - builtAt > RebuildAfter || CacheKey(unix) != builtKey) Rebuild(unix, now);
        else Refresh(unix);

        if (autoRunning && !runner.IsBusy)
        {
            autoRunning = false;
            retryAt = now + RetryDelay;
            if (runner.LastEndedByUser) userSkippedSlot = autoSlot;
            else if (autoTries >= MaxAutoTries && runner.LastAttemptedBoarding < autoSlot)
                activity.Add(LogLevel.Warning, $"Auto-join gave up on the {Local(autoSlot):HH:mm} voyage after {autoTries} tries.");
            Refresh(unix);
        }

        AutoDetail = null;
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
        var voyage = NextPick;
        if (voyage == null)
        {
            AutoStatus = "No suitable voyage soon";
            return;
        }
        var start = voyage.BoardingStartUnix - config.LeadMinutes * 60L;
        var local = DateTimeOffset.FromUnixTimeSeconds(voyage.BoardingStartUnix).ToLocalTime();
        if (unix < start)
        {
            var forWhat = NextPickFallback is { } g ? $" (no missing fish: for {GoalFallback.Name(g)})" : "";
            AutoStatus = $"Next: {voyage.Route.Name} at {local:HH:mm}{forWhat}, leaving in {FormatWait(start - unix)}";
            AutoDetail = $"Auto-join sets off in {FormatWait(start - unix)}.";
            return;
        }
        var blocked = CurrentBlocker;
        if (blocked != null)
        {
            AutoStatus = $"Waiting to join {voyage.Route.Name}: {blocked}";
            AutoDetail = $"Auto-join is waiting: {blocked}.";
            return;
        }
        if (voyage.BoardingStartUnix == autoSlot && now < retryAt)
        {
            AutoStatus = $"Trying {voyage.Route.Name} again in {FormatWait((long)Math.Ceiling((retryAt - now).TotalSeconds))}";
            AutoDetail = AutoStatus + ".";
            return;
        }
        AutoStatus = $"Joining {voyage.Route.Name}";
        if (runner.Start(voyage, out var error))
        {
            if (autoSlot != voyage.BoardingStartUnix)
            {
                autoSlot = voyage.BoardingStartUnix;
                autoTries = 0;
            }
            autoTries++;
            autoRunning = true;
        }
        else
        {
            // Don't retry this slot every second (and log every time): the next one is tried.
            failedSlot = voyage.BoardingStartUnix;
            activity.Add(LogLevel.Warning, $"Auto-join couldn't start {voyage.Route.Name}: {error}");
            AutoStatus = error;
            AutoDetail = $"Auto-join couldn't start it: {error}";
            Refresh(unix);
        }
    }

    /// <summary>Why a voyage can't start right now (null when it can): missing plugins, hooks, other duties and queues, combat.</summary>
    public string? Blocker()
    {
        if (!lifestreamLoaded) return "Lifestream isn't loaded";
        if (!vnavmeshLoaded) return "vnavmesh isn't loaded";
        if (!hooks.Enabled) return "the fishing hooks couldn't be set up (see the Dalamud log)";
        if (objects.LocalPlayer == null) return "the character isn't loaded";
        if (condition[ConditionFlag.InCombat]) return "in combat";
        if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95])
            return "in a duty";
        if (condition[ConditionFlag.InDutyQueue]) return "in a duty queue";
        return null;
    }

    private static DateTimeOffset Local(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();

    private static string FormatWait(long seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m {t.Seconds:00}s";
    }
}
