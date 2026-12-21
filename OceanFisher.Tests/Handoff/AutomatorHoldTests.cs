using OceanFisher.Core.Pure;
using Xunit;

namespace OceanFisher.Tests;

public class AutomatorHoldTests
{
    private static AutomatorHold Held(string? name = "Daily crafts")
    {
        var h = new AutomatorHold();
        h.Paused(name);
        h.Changed("Paused", "Paused");
        h.Polled("Paused");
        return h;
    }

    [Fact]
    public void Still_paused_it_is_resumed_once()
    {
        var h = Held();
        Assert.Equal(HandBack.Resume, h.Release("Paused", true));
        Assert.False(h.Holding);
        Assert.Equal(HandBack.Nothing, h.Release("Idle", true));
    }

    [Fact]
    public void Never_paused_means_nothing_happens()
    {
        var h = new AutomatorHold();
        h.Changed("Idle", "Plugin unloaded");
        h.Polled(null);
        h.Reloaded();
        Assert.Equal(HandBack.Nothing, h.Release("Idle", true));
        Assert.Equal(HandBack.Nothing, h.Release(null, true));
    }

    [Theory]
    [InlineData("Stopped")]
    [InlineData("Stopped: Automator disabled")]
    [InlineData("Stopped by another plugin")]
    [InlineData("Stopped after an error: boom")]
    public void A_stop_is_left_stopped(string reason)
    {
        var h = Held();
        h.Changed("Idle", reason);
        h.Polled("Idle");
        Assert.Equal(HandBack.LeaveStopped, h.Release("Idle", true));
    }

    [Fact]
    public void Idle_without_any_sign_of_a_reload_is_left_stopped() =>
        Assert.Equal(HandBack.LeaveStopped, Held().Release("Idle", true));

    [Fact]
    public void A_reload_between_polls_is_seen_by_its_unload_event()
    {
        var h = Held();
        h.Changed("Idle", "Plugin unloaded");
        h.Polled("Idle");
        Assert.Equal(HandBack.Start, h.Release("Idle", true));
        Assert.Equal("Daily crafts", h.RunName);
    }

    [Fact]
    public void A_reload_is_seen_by_the_plugin_list_alone()
    {
        var h = Held();
        h.Reloaded();
        h.Polled("Idle");
        Assert.Equal(HandBack.Start, h.Release("Idle", true));
    }

    [Fact]
    public void A_reload_is_seen_by_a_poll_without_an_answer()
    {
        var h = Held();
        h.Polled(null);
        h.Polled("Idle");
        Assert.Equal(HandBack.Start, h.Release("Idle", true));
    }

    [Fact]
    public void The_unload_event_outweighs_a_poll_that_saw_Idle_first()
    {
        var h = Held();
        h.Polled("Idle");
        h.Changed("Idle", "Plugin unloaded");
        Assert.Equal(HandBack.Start, h.Release("Idle", true));
    }

    [Fact]
    public void A_stop_before_a_reload_stays_stopped()
    {
        var h = Held();
        h.Changed("Idle", "Stopped");
        h.Reloaded();           // nothing was active: no unload event
        h.Polled(null);
        h.Polled("Idle");
        Assert.Equal(HandBack.LeaveStopped, h.Release("Idle", true));
    }

    [Fact]
    public void A_stop_only_the_poll_saw_stays_stopped_through_a_reload()
    {
        var h = Held();
        h.Polled("Idle");
        h.Reloaded();
        Assert.Equal(HandBack.LeaveStopped, h.Release("Idle", true));
    }

    [Fact]
    public void Started_again_after_a_reload_and_stopped_stays_stopped()
    {
        var h = Held();
        h.Changed("Idle", "Plugin unloaded");
        h.Changed("Running", "Started");
        h.Paused("Daily crafts");   // paused again by us
        h.Changed("Idle", "Stopped");
        Assert.Equal(HandBack.LeaveStopped, h.Release("Idle", true));
    }

    [Fact]
    public void Started_again_after_a_stop_and_paused_is_resumed()
    {
        var h = Held();
        h.Changed("Idle", "Stopped");
        h.Changed("Running", "Started");
        h.Paused("");
        Assert.Equal("Daily crafts", h.RunName);
        Assert.Equal(HandBack.Resume, h.Release("Paused", true));
    }

    [Fact]
    public void Gone_at_the_hand_back_the_user_is_told()
    {
        var h = Held();
        h.Changed("Idle", "Plugin unloaded");
        Assert.Equal(HandBack.Tell, h.Release(null, true));
    }

    [Fact]
    public void Stopped_and_then_gone_is_left_alone()
    {
        var h = Held();
        h.Changed("Idle", "Stopped");
        Assert.Equal(HandBack.LeaveStopped, h.Release(null, true));
    }

    [Fact]
    public void While_unloading_ourselves_nothing_is_started()
    {
        var h = Held();
        h.Changed("Idle", "Plugin unloaded");
        Assert.Equal(HandBack.Tell, h.Release("Idle", false));
        Assert.Equal(HandBack.Resume, Held().Release("Paused", false));
    }

    [Fact]
    public void Reset_forgets_the_voyage()
    {
        var h = Held();
        h.Reset();
        Assert.False(h.Holding);
        Assert.Equal("", h.RunName);
    }
}
