using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>
/// One equipped item as repair sees it. <paramref name="Grade"/> is the Dark Matter grade self-repair needs (the
/// ItemRepairResource row; a higher grade does too). <paramref name="CrafterLevelNeeded"/> is the level of
/// <paramref name="CrafterName"/> self-repair needs (the item's level minus 10), <paramref name="CrafterLevel"/> what the character has.
/// </summary>
public sealed record GearCondition(string Name, double Percent, int Grade, string CrafterName, int CrafterLevelNeeded, int CrafterLevel)
{
    public bool Damaged => Percent < 100;
    public bool CanSelfRepair => CrafterLevel >= CrafterLevelNeeded;
}

/// <summary>When to repair before a voyage, and whether self-repair (Repair All with Dark Matter) can do it.</summary>
public static class RepairPlanner
{
    public const int DefaultThreshold = 25;

    /// <summary>The items below <paramref name="threshold"/> percent.</summary>
    public static IReadOnlyList<GearCondition> Worn(IEnumerable<GearCondition> gear, int threshold) =>
        gear.Where(g => g.Percent < threshold).ToList();

    /// <summary>
    /// Why self-repair can't bring the worn items back, or null when it can. Repair All repairs every damaged item it
    /// is able to, one Dark Matter each, of the item's grade or higher: so there must be enough for all of those, and
    /// the crafter levels for the worn ones.
    /// </summary>
    /// <param name="darkMatter">Dark Matter in the bags by grade.</param>
    /// <param name="gradeName">Display name of a grade ("Grade 8 Dark Matter").</param>
    public static string? SelfRepairBlocker(IReadOnlyList<GearCondition> gear, int threshold,
        IReadOnlyDictionary<int, int> darkMatter, Func<int, string> gradeName)
    {
        var worn = Worn(gear, threshold);
        var tooLow = worn.Where(g => !g.CanSelfRepair).ToList();
        if (tooLow.Count > 0)
            return string.Join("; ", tooLow.Select(g => $"{g.Name} needs {g.CrafterName} level {g.CrafterLevelNeeded} (you have {g.CrafterLevel})"));

        var left = new SortedDictionary<int, int>(darkMatter.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value));
        // The highest grades first, each taking the lowest grade that will do.
        var damaged = gear.Where(g => g.Damaged && g.CanSelfRepair).OrderByDescending(g => g.Grade).ToList();
        var shortBy = new SortedDictionary<int, int>();
        foreach (var g in damaged)
        {
            var use = left.Keys.FirstOrDefault(k => k >= g.Grade && left[k] > 0);
            if (use == 0) { shortBy[g.Grade] = shortBy.GetValueOrDefault(g.Grade) + 1; continue; }
            if (--left[use] == 0) left.Remove(use);
        }
        if (shortBy.Count == 0) return null;
        var need = damaged.GroupBy(g => g.Grade).OrderByDescending(x => x.Key)
            .Select(x => $"{x.Count()} {gradeName(x.Key)}");
        var have = darkMatter.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Key).Select(kv => $"{kv.Value} {gradeName(kv.Key)}").ToList();
        return $"not enough Dark Matter: {damaged.Count} damaged item(s) need {string.Join(", ", need)} (or a higher grade), " +
               $"you have {(have.Count == 0 ? "none" : string.Join(", ", have))}";
    }
}
