using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

public enum Tug { Unknown = 0, Weak = 1, Strong = 2, Ferocious = 3 }          // !, !!, !!!
public enum Hookset { Unknown = 0, Precision = 1, Powerful = 2 }
public enum TimeOfDay { Day = 1, Sunset = 2, Night = 3 }                     // = IKDRoute.Time row ids
public enum Goal { Points = 0, MissingFish = 1, Leveling = 2 }
public enum WeatherRuleKind { Any = 0, Only = 1, Not = 2 }

/// <summary>Seconds from the cast to the bite. Max null = open ended ("9+").</summary>
public sealed record BiteWindow(float Min, float? Max)
{
    public float Mid => Max is { } m ? (Min + m) / 2f : Min + 3f;
    public bool Contains(float t, float slack) => t >= Min - slack && (Max is not { } m || t <= m + slack);
}

/// <summary>A bait (or, for mooches, a fish item id) that can catch a fish, with its bite window.</summary>
public sealed record BaitOption(uint BaitId, BiteWindow? Bite, bool Best);

public sealed record IntuitionRequirement(uint ItemId, int Count);

public sealed record WeatherRule(WeatherRuleKind Kind, IReadOnlyList<uint> Weathers)
{
    public static readonly WeatherRule AnyWeather = new(WeatherRuleKind.Any, Array.Empty<uint>());
    public bool Allows(uint weather) => Kind switch
    {
        WeatherRuleKind.Only => Weathers.Contains(weather),
        WeatherRuleKind.Not => !Weathers.Contains(weather),
        _ => true,
    };
}

/// <summary>One ocean fish as the strategy sees it. Points/yields may be defaults (PointsKnown false).</summary>
public sealed record FishInfo(
    uint ItemId,
    string Name,
    uint FishingSpotId,          // FishingSpot row (main or spectral)
    bool Spectral,               // lives in the spectral-current spot
    int Stars,                   // OceanStars 1–5
    Tug Tug,
    Hookset Hookset,
    int Points,
    bool PointsKnown,
    int DoubleHookYield,         // expected fish from Double Hook (use the max of the data range... see §4)
    int TripleHookYield,
    IReadOnlyList<BaitOption> Baits,     // bait items
    IReadOnlyList<BaitOption> Mooches,   // BaitId = fish item id mooched from
    bool MoochOnly,
    IReadOnlyList<IntuitionRequirement> Intuition,   // empty = no intuition needed
    int IntuitionSeconds,
    IReadOnlyList<TimeOfDay>? Times,     // null = any time
    WeatherRule Weather,
    bool Legendary)                       // Stars == 5
{
    public bool NeedsIntuition => Intuition.Count > 0;
}

/// <summary>Observed catches with one bait (or mooch fish) at one fishing spot (Teamcraft samples).</summary>
public sealed record BaitPool(uint FishingSpotId, uint BaitId, IReadOnlyDictionary<uint, int> Catches, int Escapes);

/// <summary>One stop of a route.</summary>
public sealed record StopInfo(int Index, uint IkdSpotId, uint MainSpotId, uint SpectralSpotId, TimeOfDay Time, string Name);

public sealed record RouteInfo(uint Id, string Name, bool IndigoLine, IReadOnlyList<StopInfo> Stops, uint PrerequisiteQuest)
{
    /// <summary>
    /// The name with the time of day at the destination: two routes can share a name ("Bloodbrine Sea" at day and at
    /// sunset), and each keeps its own best score.
    /// </summary>
    public string Label => Stops.Count == 0 ? Name : $"{Name} ({Stops[^1].Time.ToString().ToLowerInvariant()})";
}

public sealed record Voyage(long BoardingStartUnix, RouteInfo Route)
{
    public long BoardingEndUnix => BoardingStartUnix + 900;
}

public enum MissionKind { Unknown, Tug, MinStars, Category }
public sealed record Mission(uint Id, string Text, MissionKind Kind, Tug Tug, int MinStars,
    IReadOnlyList<uint> Categories, int Target, int Progress)
{
    public bool Done => Progress >= Target;
}

/// <summary>Read-only fish data the strategy uses. Implemented by FishDatabase (+ learned overrides).</summary>
public interface IFishData
{
    FishInfo? Fish(uint itemId);
    IReadOnlyList<FishInfo> FishAt(uint fishingSpotId);
    BaitPool? Pool(uint fishingSpotId, uint baitId);
    IReadOnlyList<uint> BonusCategories(uint itemId);   // IKDContentBonus ids (party + individual)
}

/// <summary>
/// How the voyage is going so far (for the end-of-voyage bonus multipliers). Filled by the game layer; optional.
/// </summary>
/// <param name="Score">Points scored by the player so far.</param>
/// <param name="IndividualCounts">IKDContentBonus category id (22 mantas, 42 shrimp, 56 mantis shrimp) -> fish the player caught.</param>
/// <param name="SpectralCatches">Fish the player caught while a spectral current was present.</param>
/// <param name="Caught4Star">A 4-star fish was caught this voyage.</param>
/// <param name="Caught5Star">A 5-star fish was caught this voyage.</param>
public sealed record VoyageProgress(long Score, IReadOnlyDictionary<uint, int> IndividualCounts,
    int SpectralCatches, bool Caught4Star, bool Caught5Star)
{
    /// <summary>Stops still to come after the current one (used to judge whether a bonus is reachable).</summary>
    public int StopsAfterThis { get; init; } = 1;
}

/// <summary>Everything the strategy needs to know right now. Built by the game layer every tick.</summary>
/// <param name="UsableActions">
/// Action ids the player has UNLOCKED (level / quest) and that are not on recast, regardless of the current fishing
/// phase (hook actions such as Double/Triple Hook are only usable during a bite in game, but count here). GP is NOT
/// checked by the reader: the strategy requires "in UsableActions AND GP at least the cost" everywhere.
/// </param>
public sealed record FishingSnapshot(
    Goal Goal,
    StopInfo Stop,
    bool Spectral,
    uint WeatherId,
    float SecondsLeftInZone,
    float SecondsLeftInSpectral,          // 0 when no spectral current
    int Gp, int MaxGp, int Level,
    IReadOnlyDictionary<uint, int> Inventory,   // bait / cordial item id -> count (NQ+HQ)
    uint CurrentBait,
    bool IntuitionActive, float IntuitionSecondsLeft,
    IReadOnlyDictionary<uint, int> CaughtThisStop,   // item id -> fish landed in this fishing hole: the stop or its spectral current (for intuition reqs)
    uint? LastCatch, bool CanMooch, bool CanMooch2, bool CanIdenticalCast,
    bool IdenticalCastActive, int AnglersArtStacks,
    IReadOnlySet<uint> UsableActions,
    IReadOnlyList<Mission> Missions,
    Func<uint, bool> IsInFishLog)         // item id -> already caught (fish log)
{
    /// <summary>Optional voyage progress for the bonus multipliers; null = unknown (defaults are assumed).</summary>
    public VoyageProgress? Progress { get; init; }

    /// <summary>
    /// While Fisher's Intuition is active: the fish landed at this stop before it was gained, which tells whose
    /// requirement earned it. Null when unknown (the plugin started with intuition already up).
    /// </summary>
    public IReadOnlyDictionary<uint, int>? IntuitionEarnedBy { get; init; }

    /// <summary>
    /// False in the moments after Fisher's Intuition shows up: the catch that earned it can be reported a little later,
    /// so <see cref="IntuitionEarnedBy"/> may still lack it (the reader's race window).
    /// </summary>
    public bool IntuitionSettled { get; init; } = true;

    /// <summary>
    /// What had been landed in the spectral current that has ended at this stop, when it ended (the requirement counts
    /// start over there). Only for the intuition report; no decision reads it. Null when no current has ended.
    /// </summary>
    public IReadOnlyDictionary<uint, int>? CaughtInEndedCurrent { get; init; }

    /// <summary>Surface Slap can be used on the last catch (the game's flag; GP and level are checked separately).</summary>
    public bool CanSurfaceSlap { get; init; }

    /// <summary>Surface Slap is already in effect (its status is up): don't use it again on the same fish.</summary>
    public bool SurfaceSlapActive { get; init; }

    /// <summary>
    /// Makeshift Bait is up: fish caught on a cast started now can be mooched with Mooch even when average-sized.
    /// </summary>
    public bool MakeshiftBaitActive { get; init; }

    /// <summary>The last catch was large-sized (Mooch takes it; an average one needs Mooch II or Makeshift Bait). Null = unknown.</summary>
    public bool? LastCatchLarge { get; init; }

    /// <summary>Makeshift Bait may have been up when the last catch's cast started (it was seen up since the catch before).</summary>
    public bool LastCatchUnderMakeshift { get; init; }

    /// <summary>This stop already had its spectral current (one at most per stop), and it is over.</summary>
    public bool SpectralDoneThisStop { get; init; }

    /// <summary>How long a spectral current that begins in this stop would last (before the stop's 30 s cut).</summary>
    public float NextSpectralSeconds { get; init; } = 120;

    /// <summary>Chum is up: the next fish bites 40% sooner. It cancels the chance to mooch the last catch.</summary>
    public bool ChumActive { get; init; }

    /// <summary>Prize Catch is up: the next fish hooked is large-sized (so Mooch takes it). It ends when a fish is hooked.</summary>
    public bool PrizeCatchActive { get; init; }

    /// <summary>The route's stops after this one (for the mission look-ahead). Their baits are in <see cref="Inventory"/> too.</summary>
    public IReadOnlyList<StopInfo> LaterStops { get; init; } = Array.Empty<StopInfo>();
}

public enum HookKind { Hook, DoubleHook, TripleHook, PrecisionHookset, PowerfulHookset, LetGo }

public abstract record FishingAction(string Why);
public sealed record ChangeBait(uint BaitId, string Why) : FishingAction(Why);
public sealed record Cast(string Why) : FishingAction(Why);
/// <summary>
/// Mooch the last catch. Mooch takes a large-sized catch (or any, with Makeshift Bait up when it was caught); Mooch II
/// an average-sized one. UseMoochII is the strategy's reading of the flags; the executor tries Mooch first and falls
/// back to Mooch II by the game's action status.
/// </summary>
public sealed record Mooch(bool UseMoochII, string Why) : FishingAction(Why);
public sealed record UseFishingAction(uint ActionId, string Why) : FishingAction(Why);  // Identical Cast, Thaliak's…
public sealed record UseItem(uint ItemId, string Why) : FishingAction(Why);             // cordial
public sealed record ReelIn(string Why) : FishingAction(Why);                           // Rest 37047
public sealed record WaitAction(string Why) : FishingAction(Why);

public sealed record HookDecision(HookKind Kind, string Why, uint? LikelyFish);

/// <summary>The fishing brain. Pure: same inputs → same outputs.</summary>
public interface IFishingStrategy
{
    /// <summary>Line is out of the water and a new action is possible: what next.</summary>
    FishingAction NextAction(FishingSnapshot s);
    /// <summary>An action <see cref="NextAction"/> chose was carried out (it is asked every frame, also while one is held back).</summary>
    void Issued(FishingAction action);
    /// <summary>Something bit: how to hook it.</summary>
    HookDecision OnBite(FishingSnapshot s, Tug tug, float secondsSinceCast, uint castBaitOrMoochFish, float spread = 0);
    /// <summary>Line is in the water with no bite yet: reel in early?</summary>
    bool ShouldReelIn(FishingSnapshot s, float secondsSinceCast, uint castBaitOrMoochFish, bool castInSpectral);
    /// <summary>One-line summary of the current plan for the UI ("Spectral: Krill → Funnel Shark, TH").</summary>
    string Describe(FishingSnapshot s);
}
