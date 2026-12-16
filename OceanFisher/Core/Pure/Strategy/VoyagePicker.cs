using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Which of one slot's voyages to take (the scheduler groups the schedule by slot and asks for each).</summary>
public static class VoyagePicker
{
    /// <summary>
    /// The voyage to take among the usable ones of a slot, or default when there are none.
    /// Points / Leveling: the best score. Missing fish: a voyage with fish available (catchable at its times of day
    /// with the baits) first, the most of them; when none has any and the fallback is points, the route with the
    /// lowest recorded best score (none recorded counts lowest), to better it or record one; ties by score.
    /// </summary>
    /// <param name="available">Missing fish the voyage can catch.</param>
    /// <param name="score">The voyage's score for the goal (for the fallback goal when nothing is available).</param>
    /// <param name="best">The best total recorded on the voyage's route, or null when none is.</param>
    public static T? Choose<T>(IReadOnlyList<T> usable, Goal goal, Goal fallback, Func<T, int> available,
        Func<T, double> score, Func<T, int?> best)
    {
        if (usable.Count == 0) return default;
        if (goal != Goal.MissingFish) return usable.OrderByDescending(score).First();
        var withFish = usable.Where(o => available(o) > 0).ToList();
        if (withFish.Count > 0) return withFish.OrderByDescending(available).ThenByDescending(score).First();
        if (fallback == Goal.Points)
            return usable.OrderBy(o => best(o) ?? -1).ThenByDescending(score).First();
        return usable.OrderByDescending(score).First();
    }

    /// <summary>Whether the pick of a slot with no missing fish available was made by the lowest recorded score.</summary>
    public static bool ByLowestRecord(Goal goal, Goal fallback, int available) =>
        goal == Goal.MissingFish && fallback == Goal.Points && available == 0;
}
