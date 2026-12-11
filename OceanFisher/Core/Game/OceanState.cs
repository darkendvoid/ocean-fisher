using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Game;

/// <summary>Points the game gave for a fish this voyage, per fish landed (for learning unknown values).</summary>
public sealed record LearnedPoints(uint ItemId, int Points, int Landed);

/// <summary>
/// Null-safe view of the game's ocean fishing director: which route and stop, the status, the spectral current
/// (our own start time and an estimate of its end), the weather, time left in the zone, the missions, and what
/// each fish earned so far. Call <see cref="Update"/> once per frame. Game thread only.
/// </summary>
public sealed unsafe class OceanState
{
    /// <summary>How long a spectral current lasts, about, unless the zone ends first.</summary>
    public const float SpectralSeconds = 120f;

    private readonly LuminaGameData gameData;
    private bool wasSpectral;
    private bool observedInactive;
    private int lastZone = -1;

    public OceanState(LuminaGameData gameData) => this.gameData = gameData;

    /// <summary>The director, or null when not on a voyage.</summary>
    public InstanceContentOceanFishing* Ocean
    {
        get
        {
            var framework = EventFramework.Instance();
            return framework == null ? null : framework->GetInstanceContentOceanFishing();
        }
    }

    public bool Aboard => Ocean != null;

    public uint RouteId => Ocean is var o && o != null ? o->CurrentRoute : 0;

    /// <summary>0-2, or -1 when not aboard.</summary>
    public int Zone => Ocean is var o && o != null ? (int)o->CurrentZone : -1;

    public InstanceContentOceanFishing.OceanFishingStatus? Status => Ocean is var o && o != null ? o->Status : null;

    public bool Fishing => Status == InstanceContentOceanFishing.OceanFishingStatus.Fishing;

    public bool Finished => Status == InstanceContentOceanFishing.OceanFishingStatus.Finished;

    public bool Spectral => Ocean is var o && o != null && o->SpectralCurrentActive;

    public uint WeatherId => Ocean is var o && o != null ? o->WeatherId : 0;

    /// <summary>When we saw the current spectral current begin (null when none).</summary>
    public DateTime? SpectralStart { get; private set; }

    /// <summary>
    /// True when we saw the current begin (inactive, then active, in this zone). False when it was already on when
    /// we first looked (plugin loaded or started mid-current): its start, and so its end, are only a guess.
    /// </summary>
    public bool SpectralStartKnown { get; private set; }

    /// <summary>Seconds left in this zone: the director's time left minus its time offset, never negative.</summary>
    public float SecondsLeftInZone
    {
        get
        {
            var o = Ocean;
            if (o == null) return 0;
            return Math.Max(0f, o->ContentTimeLeft - o->TimeOffset);
        }
    }

    /// <summary>Estimated seconds left of the spectral current (0 when none): about 120 s from its start, capped at the zone's end.</summary>
    public float SecondsLeftInSpectral(DateTime now)
    {
        if (!Spectral || SpectralStart is not { } start) return 0;
        // Seen mid-current: it could be nearly over, so assume at most a minute is left.
        var left = SpectralStartKnown ? SpectralSeconds - (float)(now - start).TotalSeconds : Math.Min(60f, SpectralSeconds - (float)(now - start).TotalSeconds);
        return Math.Max(0f, Math.Min(left, SecondsLeftInZone));
    }

    /// <summary>The route the voyage is on, from the game tables.</summary>
    public RouteInfo? Route => gameData.Route(RouteId);

    /// <summary>The stop being fished, from the route and the zone.</summary>
    public StopInfo? Stop
    {
        get
        {
            var route = Route;
            var zone = Zone;
            return route != null && zone >= 0 && zone < route.Stops.Count ? route.Stops[zone] : null;
        }
    }

    /// <summary>Tracks the spectral current's start and resets it when the zone changes.</summary>
    public void Update(DateTime now)
    {
        var o = Ocean;
        if (o == null)
        {
            wasSpectral = false;
            observedInactive = false;
            SpectralStartKnown = false;
            SpectralStart = null;
            lastZone = -1;
            return;
        }
        var zone = (int)o->CurrentZone;
        if (zone != lastZone)
        {
            lastZone = zone;
            wasSpectral = false;
            observedInactive = false;
            SpectralStartKnown = false;
            SpectralStart = null;
        }
        var spectral = o->SpectralCurrentActive;
        if (spectral && !wasSpectral)
        {
            SpectralStart = now;
            SpectralStartKnown = observedInactive;
        }
        else if (!spectral)
        {
            SpectralStart = null;
            SpectralStartKnown = false;
            observedInactive = true;
        }
        wasSpectral = spectral;
    }

    /// <summary>The voyage's three missions (those the game gave us in English text we understand).</summary>
    public IReadOnlyList<Mission> Missions()
    {
        var list = new List<Mission>(3);
        var o = Ocean;
        if (o == null) return list;
        Add(list, o->Mission1Type, o->Mission1Progress);
        Add(list, o->Mission2Type, o->Mission2Progress);
        Add(list, o->Mission3Type, o->Mission3Progress);
        return list;
    }

    private void Add(List<Mission> list, uint rowId, int progress)
    {
        if (rowId == 0 || !gameData.Missions.TryGetValue(rowId, out var row)) return;
        if (MissionParser.Parse(rowId, row.Text, row.Target, progress) is { } mission) list.Add(mission);
    }

    /// <summary>Points the voyage has earned so far, summed over the fish table.</summary>
    public int PointsSoFar()
    {
        var o = Ocean;
        if (o == null) return 0;
        long total = 0;
        foreach (var f in o->FishData) total += f.TotalPoints;
        return (int)Math.Min(int.MaxValue, total);
    }

    /// <summary>Experience the result window reports for this voyage (0 until the game has filled it in).</summary>
    public long ResultExperience()
    {
        var o = Ocean;
        return o == null ? 0 : o->IndividualResult.ExperiencePoints;
    }

    /// <summary>
    /// Total points (bonuses included) the result window reports for this voyage; 0 until it is filled in or when the
    /// value doesn't make sense. ClientStructs maps the field as a uint, but in game only its low 16 bits are the score
    /// (the upper half is another field), so it's read as a ushort and checked against the fish points.
    /// </summary>
    public int ResultPoints()
    {
        var o = Ocean;
        if (o == null) return 0;
        var score = (int)(o->IndividualResult.TotalPoints & 0xFFFF);
        var fishPoints = PointsSoFar();
        // Bonuses multiply the fish points; the total can't be below them, nor wildly above them.
        if (score <= 0 || score < fishPoints || (fishPoints > 0 && score > fishPoints * 4)) return 0;
        return score;
    }

    /// <summary>For each fish landed this voyage (all three zones together): points per fish (total points over fish landed).</summary>
    public IReadOnlyList<LearnedPoints> LearnedPoints()
    {
        var list = new List<LearnedPoints>();
        var o = Ocean;
        if (o == null) return list;
        var totals = new Dictionary<uint, (long Points, int Landed)>();
        foreach (var f in o->FishData)
        {
            var landed = f.NqAmount + f.HqAmount;
            if (f.ItemId == 0 || landed <= 0 || f.TotalPoints == 0) continue;
            var t = totals.GetValueOrDefault(f.ItemId);
            totals[f.ItemId] = (t.Points + f.TotalPoints, t.Landed + landed);
        }
        foreach (var (id, t) in totals)
            list.Add(new LearnedPoints(id, (int)Math.Round(t.Points / (double)t.Landed), t.Landed));
        return list;
    }
}
