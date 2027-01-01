using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Game;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

/// <summary>Where TravelRun should end up: a zone, a spot in it and the city aetheryte to teleport to first.</summary>
public sealed record TravelTarget(string Name, uint Territory, Vector3 Position, uint MainAetheryteId)
{
    /// <summary>Limsa Lominsa Lower Decks, at Dryskthota (-409.9, 4.0, 76.0), via the aetheryte plaza (aetheryte 8).</summary>
    public static TravelTarget LimsaDock { get; } = new("Limsa Lominsa Lower Decks", 129, new Vector3(-409.9f, 4.0f, 76.0f), 8);
}

/// <summary>
/// Gets the character to a zone and the aethernet shard nearest a target spot: teleports to the city's aetheryte
/// with Lifestream, then takes the aethernet to the attuned shard nearest the spot (when that is nearer than the
/// aetheryte). Does nothing when already in the zone and not much further from the spot than the shard is.
/// </summary>
public sealed class TravelRun : IStepRun
{
    /// <summary>In the zone and within this much more than the best arrival point is from the spot: just walk.</summary>
    private const float WalkRatherThanTeleport = 100f;

    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly PlayerReadiness readiness;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly TravelTarget target;
    private readonly Action<LogLevel, string> log;
    private IStepRun? current;
    private bool failed;
    private bool done;

    public TravelRun(LifestreamIpc lifestream, NavigationIpc navigation, PlayerReadiness readiness, IClientState clientState,
        ICondition condition, IObjectTable objects, IDataManager data, TravelTarget target, Action<LogLevel, string> log)
    {
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.readiness = readiness;
        this.clientState = clientState;
        this.condition = condition;
        this.objects = objects;
        this.data = data;
        this.target = target;
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        failed = done = false;
        current = null;
        Message = null;
        var me = objects.LocalPlayer;
        if (me == null)
        {
            Fail("The character isn't loaded.");
            return;
        }

        var points = AetherPoints.InTerritory(data, target.Territory);
        var best = AetherPoints.Best(points, target.Position, out var bestDistance);
        var here = clientState.TerritoryType == target.Territory;
        var myDistance = Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(target.Position.X, target.Position.Z));
        if (best == null && !here)
        {
            Fail($"No attuned aetheryte in {target.Name}, so it can't be reached.");
            return;
        }
        if (here && (best == null || myDistance <= bestDistance + WalkRatherThanTeleport))
        {
            done = true;
            Message = $"Already near {target.Name}.";
            return;
        }

        var legs = new List<IStepRun>();
        var main = points.Find(p => p.AetheryteId == best!.MainId) ?? best!;
        legs.Add(new LifestreamLegRun(lifestream, navigation, readiness, clientState, condition, objects,
            $"the {main.Name} aetheryte", () => lifestream.Teleport(main.AetheryteId), () => At(main), log));
        if (!best!.IsMain)
        {
            legs.Add(new LifestreamLegRun(lifestream, navigation, readiness, clientState, condition, objects,
                $"{best.Name} (aethernet)", () => lifestream.AethernetTo(best.PlaceNameId), () => At(best), log));
        }
        current = legs.Count == 1 ? legs[0] : new ChainRun(legs, (_, m) => log(LogLevel.Info, m));
        current.Start(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        if (current == null) return StepOutcome.Running;
        var outcome = current.Tick(now);
        Status = current.Status;
        if (outcome == StepOutcome.Failed)
        {
            Fail(current.Message ?? $"Couldn't get to {target.Name}.");
            return StepOutcome.Failed;
        }
        if (outcome is StepOutcome.Done or StepOutcome.DoneWithWarning)
        {
            done = true;
            Message = $"Arrived near {target.Name}.";
            return StepOutcome.Done;
        }
        return StepOutcome.Running;
    }

    public void Pause() => current?.Pause();

    public void Resume(DateTime now) => current?.Resume(now);

    public void Stop() => current?.Stop();

    private bool At(AetherPoint p)
    {
        var me = objects.LocalPlayer;
        return me != null && clientState.TerritoryType == p.Territory
               && Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), p.Position) < 35f;
    }

    private void Fail(string message)
    {
        Message = message;
        failed = true;
    }
}

/// <summary>
/// One Lifestream journey: sets it off, waits until the character is there and Lifestream is done, and tries
/// again (up to three times) when it stops short. Adapted from Automator's TravelStepRun.
/// </summary>
internal sealed class LifestreamLegRun : IStepRun
{
    private const int MaxTries = 3;
    private static readonly TimeSpan TryTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QuietToGiveUp = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StuckToGiveUp = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PrepareLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ArriveLimit = TimeSpan.FromSeconds(60);

    private enum Phase { Preparing, Travelling, Arriving }

    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly PlayerReadiness readiness;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly string where;
    private readonly Func<bool> go;
    private readonly Func<bool> isThere;
    private readonly Action<LogLevel, string> log;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime notBefore;
    private int tries;
    private bool seenBusy;
    private bool failed;
    private DateTime? arrivedAt;
    private DateTime? quietSince;
    private DateTime? stuckSince;
    private uint lastTerritory;

    public LifestreamLegRun(LifestreamIpc lifestream, NavigationIpc navigation, PlayerReadiness readiness, IClientState clientState,
        ICondition condition, IObjectTable objects, string where, Func<bool> go, Func<bool> isThere, Action<LogLevel, string> log)
    {
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.readiness = readiness;
        this.clientState = clientState;
        this.condition = condition;
        this.objects = objects;
        this.where = where;
        this.go = go;
        this.isThere = isThere;
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        Status = $"Going to {where}";
        failed = false;
        tries = 0;
        if (isThere())
        {
            Enter(Phase.Arriving, now);
            return;
        }
        BeginTry(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        readiness.Track(now);
        var busy = lifestream.Busy;
        if (busy == null)
        {
            Message = "Lifestream stopped answering (unloaded?).";
            failed = true;
            return StepOutcome.Failed;
        }

        switch (phase)
        {
            case Phase.Preparing:
            {
                if (now < notBefore)
                {
                    Status = $"Going to {where}: trying again in a moment (try {tries} of {MaxTries})";
                    return StepOutcome.Running;
                }
                var waitingOn = readiness.Blocker(now);
                if (waitingOn != null && now - phaseSince < PrepareLimit)
                {
                    Status = $"Before going to {where}: {waitingOn}";
                    return StepOutcome.Running;
                }
                Status = $"Going to {where} (try {tries} of {MaxTries})";
                if (!go()) return Retry(now, "Lifestream didn't take the travel request");
                seenBusy = false;
                quietSince = null;
                stuckSince = null;
                lastTerritory = clientState.TerritoryType;
                Enter(Phase.Travelling, now);
                return StepOutcome.Running;
            }

            case Phase.Travelling:
            {
                if (isThere() && busy == false && !BetweenAreas())
                {
                    Enter(Phase.Arriving, now);
                    return StepOutcome.Running;
                }
                var territory = clientState.TerritoryType;
                var idle = !BetweenAreas() && !navigation.Moving && territory == lastTerritory && readiness.Blocker(now) == null;
                stuckSince = busy == true && idle ? stuckSince ?? now : null;
                if (stuckSince is { } s && now - s > StuckToGiveUp)
                    return Retry(now, $"Lifestream was busy but the character stood still for {StuckToGiveUp.TotalSeconds:0} seconds");
                var active = busy == true || BetweenAreas() || navigation.Moving || territory != lastTerritory || readiness.Blocker(now) != null;
                lastTerritory = territory;
                if (active)
                {
                    seenBusy |= busy == true || BetweenAreas() || navigation.Moving;
                    quietSince = null;
                    Status = $"Going to {where} (try {tries} of {MaxTries})";
                }
                else
                {
                    quietSince ??= now;
                }
                var quietFor = quietSince is { } q ? now - q : TimeSpan.Zero;
                var gaveUp = quietFor > QuietToGiveUp && (seenBusy || now - phaseSince > StartGrace);
                var tooLong = now - phaseSince > TryTimeout;
                if (!gaveUp && !tooLong) return StepOutcome.Running;
                return Retry(now, tooLong ? $"took over {TryTimeout.TotalMinutes:0} minutes" : $"Lifestream stopped short of it for {QuietToGiveUp.TotalSeconds:0} seconds");
            }

            default: // Arriving
            {
                if (!isThere() || busy == true || BetweenAreas())
                {
                    arrivedAt = null;
                    if (now - phaseSince > ArriveLimit)
                    {
                        if (!isThere()) return Retry(now, $"not there after {ArriveLimit.TotalSeconds:0} seconds");
                        lifestream.Abort();
                        Message = $"Arrived at {where} (Lifestream was still busy; stopped it).";
                        return StepOutcome.Done;
                    }
                    return StepOutcome.Running;
                }
                arrivedAt ??= now;
                if (now - arrivedAt < Settle) return StepOutcome.Running;
                Message = tries == 0 ? $"Already at {where}." : $"Arrived at {where}.";
                return StepOutcome.Done;
            }
        }
    }

    public void Pause()
    {
        if (phase == Phase.Travelling) lifestream.Abort();
    }

    public void Resume(DateTime now)
    {
        if (phase != Phase.Travelling) return;
        tries--;
        BeginTry(now);
    }

    public void Stop()
    {
        if (phase == Phase.Travelling) lifestream.Abort();
    }

    private StepOutcome Retry(DateTime now, string why)
    {
        if (tries >= MaxTries)
        {
            lifestream.Abort();
            Message = $"Couldn't get to {where} after {MaxTries} tries ({why}).";
            failed = true;
            return StepOutcome.Failed;
        }
        log(LogLevel.Warning, $"Going to {where} failed ({why}), try {tries} of {MaxTries}; trying again");
        BeginTry(now);
        return StepOutcome.Running;
    }

    private void BeginTry(DateTime now)
    {
        notBefore = tries > 0 ? now + RetryPause : now;
        tries++;
        lifestream.Abort();
        navigation.StopMoving();
        arrivedAt = null;
        Enter(Phase.Preparing, now);
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private bool BetweenAreas() => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
}
