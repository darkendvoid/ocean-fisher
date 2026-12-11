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

public sealed record RouteInfo(uint Id, string Name, bool IndigoLine, IReadOnlyList<StopInfo> Stops, uint PrerequisiteQuest);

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

/// <summary>Everything the strategy needs to know right now. Built by the game layer every tick.</summary>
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
    IReadOnlyDictionary<uint, int> CaughtThisStop,   // item id -> fish landed at this stop (for intuition reqs)
    uint? LastCatch, bool CanMooch, bool CanMooch2, bool CanIdenticalCast,
    bool IdenticalCastActive, int AnglersArtStacks,
    IReadOnlySet<uint> UsableActions,     // action ids unlocked and currently usable (GetActionStatus == 0)
    IReadOnlyList<Mission> Missions,
    Func<uint, bool> IsInFishLog);        // item id -> already caught (fish log)

public enum HookKind { Hook, DoubleHook, TripleHook, PrecisionHookset, PowerfulHookset, LetGo }

public abstract record FishingAction(string Why);
public sealed record ChangeBait(uint BaitId, string Why) : FishingAction(Why);
public sealed record Cast(string Why) : FishingAction(Why);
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
    /// <summary>Something bit: how to hook it.</summary>
    HookDecision OnBite(FishingSnapshot s, Tug tug, float secondsSinceCast, uint castBaitOrMoochFish);
    /// <summary>Line is in the water with no bite yet: reel in early?</summary>
    bool ShouldReelIn(FishingSnapshot s, float secondsSinceCast, uint castBaitOrMoochFish, bool castInSpectral);
    /// <summary>One-line summary of the current plan for the UI ("Spectral: Krill → Funnel Shark, TH").</summary>
    string Describe(FishingSnapshot s);
}
