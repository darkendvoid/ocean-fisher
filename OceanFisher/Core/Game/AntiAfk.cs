using System;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace OceanFisher.Core.Game;

/// <summary>
/// Keeps the game's inactivity timers at zero while a run drives the character, so it isn't flagged AFK (the
/// 5-minute warning, and being moved out of content for inactivity) during a voyage or the wait for one. Only the
/// timers the game counts idle time with are touched; nothing is sent to the server.
/// </summary>
public sealed unsafe class AntiAfk
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private DateTime nextReset;

    public void Tick(DateTime now)
    {
        if (now < nextReset) return;
        nextReset = now + Interval;
        var timers = InputTimerModule.Instance();
        if (timers == null) return;
        timers->AfkTimer = 0;
        timers->ContentInputTimer = 0;
        timers->InputTimer = 0;
    }
}
