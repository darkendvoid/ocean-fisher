using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 18:00 voyage of 2026-12-20, Open Ruby Sea at night: Hells' Claw (listed at sunset only) got its intuition ("The sea
/// temperature rises") after 1 Flying Squid and 2 Fleeting Squid in the current, while it was missing from the log. The
/// stop had fallen back to points (nothing missing at night) and the fish was never a target. While the game's
/// intuition for a missing fish is up it is chased at any time of day, to test the data.
/// </summary>
public class IntuitionTimeTestTests
{
    /// <summary>The only bait Hells' Claw is listed with (item 27590, not the SquidStrip Lure 29717).</summary>
    private const uint SquidStrip = 27590;

    private static Snap Claw(TimeOfDay time = TimeOfDay.Night, bool intuition = true, float left = 15, float current = 100,
        Goal goal = Goal.Points, bool inLog = false, int gp = 400)
    {
        var s = new Snap
        {
            Main = 290, Spectral = 291, Time = time, Goal = goal, Gp = gp, MaxGp = 1032, CurrentBait = Kit.Plump,
            Intuition = intuition, IntuitionLeft = left,
            EarnedBy = intuition ? new() { [Kit.Id("Flying Squid")] = 1, [Kit.Id("Fleeting Squid")] = 2 } : null,
        }.Spectralize(current).With(SquidStrip, 20);
        foreach (var f in Kit.Db.AllFish) if (f.Name != "Hells' Claw" || inLog) s.Logged.Add(f.ItemId);
        return s;
    }

    private static bool ForBait(FishingAction a) => a is ChangeBait { BaitId: SquidStrip };

    [Fact]
    public void The_missing_fish_is_chased_with_its_intuition_up_at_the_wrong_time_even_in_points_mode()
    {
        var snap = Claw().Build();
        var act = Kit.Engine().NextAction(snap);
        if (!ForBait(act)) Assert.Fail(act + " | " + Kit.Engine().IntuitionReport(snap).Text);
        var report = Kit.Engine().IntuitionReport(snap);
        Assert.Equal("Hells' Claw", report.TestFish);
        if (!report.TestChased) Assert.Fail(report.Text);
        Assert.Equal("sunset only", report.TestTimes);
        Assert.Contains("a test", report.Text);
    }

    [Fact]
    public void The_missing_goal_chases_it_the_same_way()
    {
        Assert.True(ForBait(Kit.Engine().NextAction(Claw(goal: Goal.MissingFish).Build())));
    }

    [Fact]
    public void It_is_no_target_at_the_wrong_time_without_intuition()
    {
        Assert.False(ForBait(Kit.Engine().NextAction(Claw(intuition: false, goal: Goal.MissingFish).Build())));
    }

    [Fact]
    public void It_is_no_target_when_the_fish_is_already_in_the_log()
    {
        var snap = Claw(inLog: true).Build();
        Assert.False(ForBait(Kit.Engine().NextAction(snap)));
        var report = Kit.Engine().IntuitionReport(snap);
        Assert.Null(report.TestFish);
        Assert.Contains("outside its time (sunset only) and in the fish log", report.Text);
    }

    [Fact]
    public void At_its_own_time_it_is_an_ordinary_chase_and_no_test()
    {
        var report = Kit.Engine().IntuitionReport(Claw(TimeOfDay.Sunset, inLog: true).Build());
        Assert.Null(report.TestFish);
        Assert.Contains("chasing it", report.Text);
        Assert.DoesNotContain("a test", report.Text);
    }

    [Fact]
    public void The_test_chase_ignores_the_blue_fish_in_points_mode_setting()
    {
        var off = new StrategySettings { ChaseBlueFishInPointsMode = false };
        Assert.True(Kit.Engine(off).IntuitionReport(Claw().Build()).TestChased);
        // A logged fish at its own time is then an ordinary blue chase, which the setting turns off.
        var logged = Kit.Engine(off).IntuitionReport(Claw(TimeOfDay.Sunset, inLog: true).Build());
        Assert.Contains("blue fish are off in points mode", logged.Text);
    }

    [Fact]
    public void Without_a_record_of_what_earned_it_the_time_is_not_waived()
    {
        var snap = Claw();
        snap.EarnedBy = null;
        Assert.False(ForBait(Kit.Engine().NextAction(snap.Build())));
    }

    [Fact]
    public void A_chase_that_does_not_fit_is_skipped_and_the_report_says_why()
    {
        // 15 s intuition but only 4 s of current: the bite (9 s at the earliest) can't come.
        var snap = Claw(left: 4, current: 4, gp: 50).Build();
        Assert.False(ForBait(Kit.Engine().NextAction(snap)));
        var report = Kit.Engine().IntuitionReport(snap);
        Assert.Equal("Hells' Claw", report.TestFish);
        Assert.False(report.TestChased);
        Assert.Contains("too little time left", report.TestWhy);
    }

    [Fact]
    public void Chum_is_used_when_it_makes_the_chase_fit()
    {
        // 8.5 s left: the earliest bite (9 s) plus a cast is 10 s, too late; under Chum (5.4 s, plus a second to use it
        // and a second to cast) it fits. With the bait on and GP for it, Chum goes on first.
        var snap = Claw(left: 8.5f);
        snap.CurrentBait = SquidStrip;
        var chum = Kit.Engine().NextAction(snap.Build());
        Assert.True(chum is UseFishingAction { ActionId: 4104 }, chum.ToString());
        Assert.True(Kit.Engine().IntuitionReport(snap.Build()).TestChased);
    }

    [Fact]
    public void Without_gp_for_chum_the_same_chase_is_skipped()
    {
        var snap = Claw(left: 8.5f, gp: 0);
        snap.CurrentBait = SquidStrip;
        var report = Kit.Engine().IntuitionReport(snap.Build());
        Assert.False(report.TestChased);
        Assert.Contains("too little time left", report.TestWhy);
    }

    [Fact]
    public void Time_excluded_fish_are_named_when_nothing_is_catchable()
    {
        var stop = Kit.Stop(290, 291, TimeOfDay.Night);
        var claw = Kit.Id("Hells' Claw");
        bool Caught(uint id) => id != claw;
        Assert.Equal(0, RouteScorer.MissingOn(new[] { stop }, Kit.Db, Caught, _ => true));
        var late = RouteScorer.MissingOutsideTime(new[] { stop }, Kit.Db, Caught, _ => true);
        Assert.Equal("Hells' Claw is missing but bites only at sunset", Assert.Single(late));
        Assert.Empty(RouteScorer.MissingOutsideTime(new[] { Kit.Stop(290, 291, TimeOfDay.Sunset) }, Kit.Db, Caught, _ => true));
        Assert.Empty(RouteScorer.MissingOutsideTime(new[] { stop }, Kit.Db, _ => true, _ => true));
        // Without the bait it needs, it isn't "only the time" that keeps it out.
        Assert.Empty(RouteScorer.MissingOutsideTime(new[] { stop }, Kit.Db, Caught, b => b != SquidStrip));
    }

    [Fact]
    public void The_report_waits_for_the_earning_catch_to_be_recorded()
    {
        // The catch that earned the intuition can reach the record a moment after the status shows (the reader's race
        // window, FishingSnapshot.IntuitionSettled): without the Flying Squid the report finds no fish for it.
        var early = Claw();
        early.EarnedBy = new() { [Kit.Id("Fleeting Squid")] = 2 };
        var snap = early.Build();
        Assert.Null(Kit.Engine().IntuitionReport(snap).TestFish);
        Assert.True(snap.IntuitionSettled);   // settled unless the reader says otherwise
        Assert.Equal("Hells' Claw", Kit.Engine().IntuitionReport(Claw().Build()).TestFish);
    }

    [Fact]
    public void The_report_names_the_test_fish_item()
    {
        Assert.Equal(Kit.Id("Hells' Claw"), Kit.Engine().IntuitionReport(Claw().Build()).TestItemId);
    }

    [Fact]
    public void Route_scoring_counts_hells_claw_only_on_a_ruby_price_route_with_open_ruby_sea_at_sunset()
    {
        using var s = System.IO.File.OpenRead(System.IO.Path.Combine(System.AppContext.BaseDirectory, "game-ocean.json"));
        var routes = OceanGameSnapshot.Load(s).Routes.Values.Where(r => r.Stops.Any(st => st.SpectralSpotId == 291)).ToArray();
        Assert.NotEmpty(routes);
        var claw = Kit.Id("Hells' Claw");
        bool OnlyClaw(uint id) => id != claw;   // everything but Hells' Claw is in the log
        var sunsetRoutes = 0;
        foreach (var route in routes)
        {
            var open = route.Stops.Where(st => st.SpectralSpotId == 291).ToArray();
            var sunset = open.Any(st => st.Time == TimeOfDay.Sunset);
            sunsetRoutes += sunset ? 1 : 0;
            Assert.Equal(sunset ? 1 : 0, RouteScorer.MissingOn(open, Kit.Db, OnlyClaw, _ => true));
            // Squid Strip, the only bait it bites on, is not to be had: not counted even at sunset.
            Assert.Equal(0, RouteScorer.MissingOn(open, Kit.Db, OnlyClaw, b => b != SquidStrip));
        }
        Assert.True(sunsetRoutes > 0 && sunsetRoutes < routes.Length);
    }
}
