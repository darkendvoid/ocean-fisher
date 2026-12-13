using System.Collections.Generic;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class RepairPlannerTests
{
    private static GearCondition G(string name, double pct, int grade = 8, int need = 90, int have = 100) =>
        new(name, pct, grade, "Carpenter", need, have);

    private static string Grade(int g) => $"Grade {g} Dark Matter";

    [Fact]
    public void Only_items_below_the_threshold_call_for_a_repair()
    {
        var gear = new[] { G("Rod", 18), G("Spear", 19), G("Hat", 60) };
        Assert.Equal(2, RepairPlanner.Worn(gear, 25).Count);
        Assert.Empty(RepairPlanner.Worn(new[] { G("Rod", 30) }, 25));
    }

    [Fact]
    public void Self_repair_needs_one_dark_matter_of_the_grade_or_higher_per_damaged_item()
    {
        var gear = new[] { G("Rod", 18), G("Spear", 19, grade: 7), G("Hat", 60) };
        Assert.Null(RepairPlanner.SelfRepairBlocker(gear, 25, new Dictionary<int, int> { [8] = 3 }, Grade));
        // Grade 8 covers the grade 7 spear; two of them can't cover three items.
        var why = RepairPlanner.SelfRepairBlocker(gear, 25, new Dictionary<int, int> { [8] = 2 }, Grade);
        Assert.NotNull(why);
        Assert.Contains("not enough Dark Matter", why);
        Assert.Contains("you have 2 Grade 8 Dark Matter", why);
        // A lower grade won't do for a higher-grade item.
        Assert.NotNull(RepairPlanner.SelfRepairBlocker(gear, 25, new Dictionary<int, int> { [7] = 5 }, Grade));
        Assert.Contains("you have none", RepairPlanner.SelfRepairBlocker(gear, 25, new Dictionary<int, int>(), Grade));
    }

    [Fact]
    public void A_crafter_too_low_for_a_worn_item_rules_out_self_repair()
    {
        var gear = new[] { G("Rod", 18, need: 90, have: 50) };
        var why = RepairPlanner.SelfRepairBlocker(gear, 25, new Dictionary<int, int> { [8] = 9 }, Grade);
        Assert.Contains("Rod needs Carpenter level 90 (you have 50)", why);
        // A damaged item above the threshold that self-repair can't do doesn't matter (and needs no Dark Matter).
        var fine = new[] { G("Rod", 18), G("Ring", 80, need: 90, have: 10) };
        Assert.Null(RepairPlanner.SelfRepairBlocker(fine, 25, new Dictionary<int, int> { [8] = 1 }, Grade));
    }
}
