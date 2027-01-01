using System;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Keeps a walk that needs the zone's mesh: while one is due and the mesh isn't ready it is held, and that time (like
/// time the walk wasn't ticked at all, through a cutscene) doesn't count against the walk's own time limit.
/// </summary>
/// <param name="limit">The most to hold, over all of a run's walks.</param>
public sealed class MeshWait(TimeSpan limit)
{
    /// <summary>A longer time between two ticks means the walk wasn't being run.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);

    private DateTime? last;
    private TimeSpan waited;
    private bool lost;

    /// <summary>A walk is due and waits for the mesh.</summary>
    public bool Holding { get; private set; }

    /// <summary>Held for longer than the limit.</summary>
    public bool Expired => waited > limit;

    /// <summary>A new run: nothing waited yet.</summary>
    public void Reset()
    {
        NewWalk();
        waited = TimeSpan.Zero;
        lost = false;
    }

    /// <summary>The run starts a walk's clock again; what it has waited so far still counts towards the limit.</summary>
    public void NewWalk()
    {
        last = null;
        Holding = false;
    }

    /// <summary>
    /// Call on every tick of a walk. <paramref name="walkDue"/>: a move would be issued now. Returns how much of the
    /// time since the last tick doesn't count against the walk.
    /// </summary>
    public TimeSpan Tick(DateTime now, bool meshReady, bool walkDue)
    {
        var since = last is { } before ? now - before : TimeSpan.Zero;
        last = now;
        if (Holding) waited += since < Gap ? since : Gap;
        var uncounted = Holding || since > Gap ? since : TimeSpan.Zero;
        Holding = walkDue && !meshReady;
        lost |= !meshReady;
        return uncounted;
    }

    /// <summary>
    /// The mesh has been away since this was last asked (a ship's layout changes between stops), so a move issued
    /// before may have failed for that alone.
    /// </summary>
    public bool TakeLost()
    {
        var was = lost;
        lost = false;
        return was;
    }
}
