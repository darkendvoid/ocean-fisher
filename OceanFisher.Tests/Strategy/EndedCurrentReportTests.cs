using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests.Strategy;

/// <summary>
/// A fish hooked in the spectral current and landed just after it ends starts its intuition in normal water: the log
/// said no intuition fish matched what was caught (00:13:24 of 2026-12-22, 00:23:01 of 2026-12-23).
/// </summary>
public class EndedCurrentReportTests
{
    private const string Start = "Fisher's Intuition started (14 s): ";

    private static string Report(uint spectral, TimeOfDay time, string fish, int after, int before)
    {
        var id = Kit.Id(fish);
        var s = new Snap
        {
            Main = spectral - 1, Spectral = spectral, Time = time, Gp = 30, Intuition = true, IntuitionLeft = 14,
            SpectralDone = true, EarnedBy = new() { [id] = after },
            EndedCurrent = before > 0 ? new() { [id] = before } : new(),
        };
        return Kit.Engine().IntuitionReport(s.Build());
    }

    [Fact]
    public void Coral_manta_00_13_24_is_named()
    {
        Assert.Equal(Start + "earned by fish hooked in the current that has just ended; Coral Manta bites only in the current",
            Report(240, TimeOfDay.Night, "Great Grandmarlin", after: 3, before: 1));
    }

    [Fact]
    public void Seafaring_toad_00_23_01_counts_what_was_landed_before_the_current_ended()
    {
        // 3 Beatific Vision are needed: one landed after the end, two before it.
        Assert.Equal(Start + "earned by fish hooked in the current that has just ended; Seafaring Toad bites only in the current",
            Report(249, TimeOfDay.Day, "Beatific Vision", after: 1, before: 2));
        // With the earlier ones unknown, no fish is named.
        Assert.Equal(Start + "earned by fish hooked in the current that has just ended; its fish bites only in the current",
            Report(249, TimeOfDay.Day, "Beatific Vision", after: 1, before: 0));
    }

    [Fact]
    public void With_no_current_over_the_report_is_as_before()
    {
        var s = new Snap { Intuition = true, IntuitionLeft = 14, EarnedBy = new() { [Kit.Id("Heavenskey")] = 2 } };
        Assert.Equal(Start + "no intuition fish here matches what was caught", Kit.Engine().IntuitionReport(s.Build()));
    }
}
