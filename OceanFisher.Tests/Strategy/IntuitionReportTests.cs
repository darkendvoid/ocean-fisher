using System.Linq;
using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// 18:22 voyage of 2026-12-20, Open Ruby Sea at night: Hells' Claw (listed at sunset only) got its intuition ("The sea
/// temperature rises") after 1 Flying Squid and 2 Fleeting Squid in the current, while it was missing from the log. The
/// game shows the intuition once the requirement is met, whether or not the fish can bite; ocean fish do not bite
/// outside their time and weather. The bot rightly does not chase it, and the log says why.
/// </summary>
public class IntuitionReportTests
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
    public void At_the_wrong_time_the_fish_is_named_and_the_reason_is_its_time()
    {
        var snap = Claw().Build();
        Assert.False(ForBait(Kit.Engine().NextAction(snap)));
        Assert.False(ForBait(Kit.Engine().NextAction(Claw(goal: Goal.MissingFish).Build())));
        var report = Kit.Engine().IntuitionReport(snap);
        Assert.Equal("Fisher's Intuition started (15 s) for Hells' Claw: not chasing it: bites only at sunset", report);
    }

    [Fact]
    public void At_its_own_time_it_is_chased_and_the_report_says_so()
    {
        var snap = Claw(TimeOfDay.Sunset).Build();
        Assert.True(ForBait(Kit.Engine().NextAction(snap)));
        Assert.Contains("Hells' Claw: chasing it", Kit.Engine().IntuitionReport(snap));
    }

    [Fact]
    public void The_report_waits_for_the_earning_catch_to_be_recorded()
    {
        // The catch that earned the intuition can reach the record a moment after the status shows (the reader's race
        // window, FishingSnapshot.IntuitionSettled): without the Flying Squid the report finds no fish for it.
        var early = Claw();
        early.EarnedBy = new() { [Kit.Id("Fleeting Squid")] = 2 };
        var snap = early.Build();
        Assert.Contains("no intuition fish here matches", Kit.Engine().IntuitionReport(snap));
        Assert.True(snap.IntuitionSettled);   // settled unless the reader says otherwise
        Assert.Contains("Hells' Claw", Kit.Engine().IntuitionReport(Claw().Build()));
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
