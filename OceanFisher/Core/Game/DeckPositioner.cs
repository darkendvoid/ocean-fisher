using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using OceanFisher.Core.Pure;
using OceanFisher.Core.Runs;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Game;

/// <summary>A rectangle of the railing where standing lets you fish (y fixed).</summary>
public readonly record struct DeckRegion(string Name, float MinX, float MaxX, float Y, float MinZ, float MaxZ)
{
    public Vector3 Sample(Random rng) => new(MinX + rng.NextSingle() * (MaxX - MinX), Y, MinZ + rng.NextSingle() * (MaxZ - MinZ));
}

/// <summary>
/// Walks the character to the railing of the ship at the start of a voyage: a random spot in one of the fishing
/// regions (the waypoints are walked directly, once the ship's mesh is ready), a push into the rail, then turned to
/// face the
/// water; if another player stands on the spot, slides along the rail. Tick-driven; done when in place.
/// </summary>
public sealed unsafe class DeckPositioner : IStepRun
{
    /// <summary>Left A, Left B (port) and Right (starboard) of the ship's deck, at the rail.</summary>
    public static readonly DeckRegion[] Regions =
    [
        new("Left A", 7f, 7.25f, 6.711f, -12f, -4f),
        new("Left B", 7f, 7.25f, 6.711f, -2f, 3f),
        new("Right", -7.25f, -7f, 6.711f, -11f, 3.5f),
    ];

    /// <summary>A path stops within 0.25 horizontally; a little slack for the height and for it stopping early.</summary>
    private const float Arrived = 0.4f;
    private const float MinSpacing = 0.6f;
    private const float NudgeStep = 1.2f;
    private const int MaxNudges = 3;
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(30);
    /// <summary>The most to wait for the ship to be mapped, over all of this run's walks.</summary>
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(5);
    /// <summary>The most the push waits for its route to set off before it counts as going nowhere.</summary>
    private static readonly TimeSpan PushStartLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PushTimeout = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan StuckWindow = TimeSpan.FromMilliseconds(250);

    private enum Phase { Walk, Push, Face, Check }

    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly Func<bool> cancel;
    private readonly Random rng = new();

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private DateTime lastMoved;
    private readonly MeshWait mesh = new(MeshLimit);
    private DateTime pushIssuedAt;
    private Vector3 lastPosition;
    private Vector3 target;
    private float rotation;
    private int nudges;
    private bool failed;
    private bool done;
    private bool issued;

    /// <param name="cancel">True once fishing has begun (or the zone is about to end): stop walking and report done.</param>
    public DeckPositioner(NavigationIpc navigation, IObjectTable objects, Func<bool>? cancel = null)
    {
        this.navigation = navigation;
        this.objects = objects;
        this.cancel = cancel ?? (() => false);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>A random spot at the railing: half of the time port (either region), half starboard.</summary>
    public Vector3 PickSpot()
        => rng.Next(2) == 0 ? Regions[rng.Next(2)].Sample(rng) : Regions[2].Sample(rng);

    public void Start(DateTime now)
    {
        failed = done = false;
        nudges = 0;
        issued = false;
        Message = null;
        mesh.Reset();
        target = PickSpot();
        rotation = target.X > 0 ? 1.5f : -1.5f;
        Status = "Walking to the railing";
        Enter(Phase.Walk, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        var me = objects.LocalPlayer;
        if (me == null) return StepOutcome.Running;
        if (cancel())
        {
            navigation.StopMoving();
            Message = "Fishing started before reaching the railing.";
            done = true;
            return StepOutcome.DoneWithWarning;
        }
        if (phase is Phase.Walk or Phase.Push)
        {
            if (!navigation.Available) return Fail($"Couldn't walk to the railing: {NavigationRules.NotThere}.");
            var progress = navigation.MeshProgress;
            phaseSince += mesh.Tick(now, progress == null, !issued);
            if (mesh.Holding)
            {
                if (mesh.Expired) return Fail(navigation.MeshFailText("the ship"));
                Status = navigation.MeshWaitText("the ship", progress!.Value);
                return StepOutcome.Running;
            }
        }
        if (now < nextAction) return StepOutcome.Running;

        switch (phase)
        {
            case Phase.Walk:
            {
                Status = "Walking to the railing";
                var distance = Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(target.X, target.Z));
                if (distance < Arrived)
                {
                    navigation.StopMoving();
                    Enter(Phase.Push, now);
                    issued = false;
                    return StepOutcome.Running;
                }
                if (now - phaseSince > WalkTimeout)
                    return Fail("Couldn't walk to the railing in time.");
                if (!issued)
                {
                    if (!navigation.MoveTo([target]))
                        return Fail("MappingTheRealm didn't take the walk to the railing.");
                    issued = true;
                    Wait(now, 400);
                    return StepOutcome.Running;
                }
                if (!navigation.PathIsRunning && !navigation.Starting)
                {
                    // The path ended short of the spot: go again (a nudge from another player, a lag spike).
                    issued = false;
                    Wait(now, 300);
                }
                return StepOutcome.Running;
            }

            case Phase.Push:
            {
                Status = "Stepping up to the railing";
                if (!issued)
                {
                    var start = me.Position;
                    var push = start with { X = start.X + MathF.Sign(start.X) * 3f };
                    mesh.TakeLost(); // only a loss from here on concerns this push
                    navigation.MoveTo([push]);
                    issued = true;
                    lastPosition = start;
                    lastMoved = pushIssuedAt = now;
                    Wait(now, 150);
                    return StepOutcome.Running;
                }
                // A push that hasn't set off yet (waiting for the walk before it to end) isn't stuck or over.
                if (navigation.Starting && now - pushIssuedAt < PushStartLimit)
                {
                    phaseSince = lastMoved = now;
                    return StepOutcome.Running;
                }
                if (Vector3.Distance(me.Position, lastPosition) > 0.02f)
                {
                    lastPosition = me.Position;
                    lastMoved = now;
                }
                if (now - phaseSince > PushTimeout || now - lastMoved > StuckWindow)
                {
                    navigation.StopMoving();
                    if (mesh.TakeLost())
                    {
                        // The mesh went while pushing, which ends the route: push again once it's back.
                        issued = false;
                        Enter(Phase.Push, now);
                        return StepOutcome.Running;
                    }
                    Enter(Phase.Face, now);
                }
                return StepOutcome.Running;
            }

            case Phase.Face:
            {
                Status = "Facing the water";
                var character = (Character*)me.Address;
                if (character != null) character->SetRotation(rotation);
                Enter(Phase.Check, now);
                Wait(now, 300);
                return StepOutcome.Running;
            }

            default: // Check
            {
                var blockers = objects.OfType<IPlayerCharacter>()
                    .Where(p => p.Address != me.Address && Vector3.Distance(p.Position, me.Position) < MinSpacing)
                    .ToList();
                if (blockers.Count == 0 || nudges >= MaxNudges)
                {
                    done = true;
                    Message = blockers.Count == 0 ? "At the railing." : "At the railing (another player is close by).";
                    return blockers.Count == 0 ? StepOutcome.Done : StepOutcome.DoneWithWarning;
                }
                // Slide along the rail, away from whoever is on this spot.
                var centroid = blockers.Aggregate(Vector3.Zero, (sum, p) => sum + p.Position) / blockers.Count;
                var awayZ = me.Position.Z - centroid.Z;
                var dir = MathF.Abs(awayZ) < 0.05f ? (rng.Next(2) == 0 ? -1f : 1f) : MathF.Sign(awayZ);
                nudges++;
                target = Clamp(me.Position with { Z = me.Position.Z + dir * NudgeStep }, me.Position.X > 0);
                Status = "Making room at the railing";
                issued = false;
                Enter(Phase.Walk, now);
                return StepOutcome.Running;
            }
        }
    }

    /// <summary>Standing at the railing now, in one of the fishing regions (or just beside it).</summary>
    public bool AtRail()
    {
        var me = objects.LocalPlayer;
        return me != null && IsAtRail(me.Position);
    }

    /// <summary>Whether a position is at the railing: on the deck's height, by the rail on either side, within the regions' length.</summary>
    public static bool IsAtRail(Vector3 p)
        => MathF.Abs(p.X) >= 6.4f && p.Y > 6f && Regions.Any(r => p.Z >= r.MinZ - 1f && p.Z <= r.MaxZ + 1f && MathF.Sign(p.X) == MathF.Sign(r.MinX));

    public void Pause() => navigation.StopMoving();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => navigation.StopMoving();

    /// <summary>Keeps a spot inside the fishing regions of its side (x stays where it is, only z is clamped).</summary>
    private static Vector3 Clamp(Vector3 p, bool port)
    {
        var regions = Regions.Where(r => port ? r.MinX > 0 : r.MaxX < 0).ToArray();
        if (regions.Length == 0) return p;
        var z = p.Z;
        var nearest = regions.MinBy(r => z < r.MinZ ? r.MinZ - z : z > r.MaxZ ? z - r.MaxZ : 0f);
        return p with { Z = Math.Clamp(z, nearest.MinZ, nearest.MaxZ) };
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        navigation.StopMoving();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = DateTime.MinValue;
        mesh.NewWalk();
    }

    private void Wait(DateTime now, int ms) => nextAction = now + TimeSpan.FromMilliseconds(ms);
}
