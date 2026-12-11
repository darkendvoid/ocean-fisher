using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace OceanFisher.Core.Pure;

/// <summary>Static metadata of one ocean fish from the game sheets.</summary>
public sealed record GameFishMeta(
    uint ItemId, string Name, uint FishParameterId, bool InLog, int Stars, int Rarity, uint Desynth,
    uint PartyBonus, uint IndividualBonus)
{
    public bool Legendary => Stars == 5;
}

/// <summary>
/// The game's ocean-fishing data (routes, route table, missions, bonuses, fish metadata) loaded from
/// tools/sources/game-ocean.json. The plugin builds the same contract types from Lumina at runtime.
/// </summary>
public sealed class OceanGameSnapshot
{
    public const int FirstSecondLineRoute = 13;

    public string GameVersion { get; init; } = "";
    public IReadOnlyDictionary<uint, RouteInfo> Routes { get; init; } = new Dictionary<uint, RouteInfo>();
    /// <summary>Row i = (Indigo route id, second line route id) for slot i % Count.</summary>
    public IReadOnlyList<(uint Indigo, uint Second)> RouteTable { get; init; } = Array.Empty<(uint, uint)>();
    public IReadOnlyDictionary<uint, Mission> Missions { get; init; } = new Dictionary<uint, Mission>();
    /// <summary>IKDContentBonus id -> score multiplier percent (110 = +10 %).</summary>
    public IReadOnlyDictionary<uint, int> BonusMultipliers { get; init; } = new Dictionary<uint, int>();
    public IReadOnlyDictionary<uint, GameFishMeta> Fish { get; init; } = new Dictionary<uint, GameFishMeta>();
    /// <summary>FishingSpot id -> (IKD spot id, spectral, place name, fish item ids).</summary>
    public IReadOnlyDictionary<uint, SpotInfo> Spots { get; init; } = new Dictionary<uint, SpotInfo>();

    public sealed record SpotInfo(uint FishingSpotId, uint IkdSpotId, bool Spectral, string Name, IReadOnlyList<uint> Fish);

    public static OceanGameSnapshot Load(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var spots = new Dictionary<uint, SpotInfo>();
        var ikdMain = new Dictionary<uint, uint>();
        var ikdSub = new Dictionary<uint, uint>();
        var ikdName = new Dictionary<uint, string>();
        foreach (var s in root.GetProperty("spots").EnumerateArray())
        {
            var ikd = s.GetProperty("ikdSpot").GetUInt32();
            var fs = s.GetProperty("fishingSpot").GetUInt32();
            var spectral = s.GetProperty("spectral").GetBoolean();
            var name = s.GetProperty("name").GetString() ?? "";
            spots[fs] = new SpotInfo(fs, ikd, spectral, name,
                s.GetProperty("fish").EnumerateArray().Select(x => x.GetUInt32()).ToArray());
            if (spectral) ikdSub[ikd] = fs;
            else { ikdMain[ikd] = fs; ikdName[ikd] = name; }
        }

        var table = new List<(uint, uint)>();
        foreach (var row in root.GetProperty("routeTable").EnumerateArray())
            table.Add((row[0].GetUInt32(), row[1].GetUInt32()));
        var indigo = new HashSet<uint>(table.Select(t => t.Item1));

        var routes = new Dictionary<uint, RouteInfo>();
        foreach (var r in root.GetProperty("routes").EnumerateArray())
        {
            var id = r.GetProperty("id").GetUInt32();
            var spotIds = r.GetProperty("spots").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            var times = r.GetProperty("times").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            var stops = new List<StopInfo>();
            for (var i = 0; i < spotIds.Length; i++)
            {
                var ikd = spotIds[i];
                if (!ikdMain.TryGetValue(ikd, out var main) || !ikdSub.TryGetValue(ikd, out var sub))
                    throw new InvalidDataException($"Route {id}: IKDSpot {ikd} has no main/spectral fishing spot");
                stops.Add(new StopInfo(i, ikd, main, sub, (TimeOfDay)times[i], ikdName[ikd]));
            }
            routes[id] = new RouteInfo(id, r.GetProperty("name").GetString() ?? "", indigo.Contains(id), stops,
                r.GetProperty("prerequisiteQuest").GetUInt32());
        }

        var missions = new Dictionary<uint, Mission>();
        foreach (var m in root.GetProperty("missions").EnumerateArray())
        {
            var id = m.GetProperty("id").GetUInt32();
            missions[id] = ParseMission(id, m.GetProperty("text").GetString() ?? "", m.GetProperty("target").GetInt32());
        }

        var bonuses = new Dictionary<uint, int>();
        foreach (var b in root.GetProperty("bonuses").EnumerateArray())
            bonuses[b.GetProperty("id").GetUInt32()] = b.GetProperty("multiplier").GetInt32();

        var fish = new Dictionary<uint, GameFishMeta>();
        foreach (var f in root.GetProperty("fish").EnumerateArray())
        {
            var id = f.GetProperty("itemId").GetUInt32();
            fish[id] = new GameFishMeta(id, f.GetProperty("name").GetString() ?? "",
                f.GetProperty("fishParameterId").GetUInt32(), f.GetProperty("inLog").GetBoolean(),
                f.GetProperty("oceanStars").GetInt32(), f.GetProperty("rarity").GetInt32(),
                f.GetProperty("desynth").GetUInt32(), f.GetProperty("partyBonus").GetUInt32(),
                f.GetProperty("individualBonus").GetUInt32());
        }

        return new OceanGameSnapshot
        {
            GameVersion = root.TryGetProperty("gameVersion", out var gv) ? gv.GetString() ?? "" : "",
            Routes = routes,
            RouteTable = table,
            Missions = missions,
            BonusMultipliers = bonuses,
            Fish = fish,
            Spots = spots,
        };
    }

    /// <summary>
    /// Parse an IKDPlayerMissionCondition row (English text, <c>Unknown1</c> = target). Anything that is
    /// not recognised (e.g. the Japanese placeholder rows) becomes <see cref="MissionKind.Unknown"/>.
    /// </summary>
    public static Mission ParseMission(uint id, string text, int target, int progress = 0)
    {
        Mission Make(MissionKind kind, Tug tug = Tug.Unknown, int stars = 0, params uint[] cats) =>
            new(id, text ?? "", kind, tug, stars, cats, target, progress);

        var t = (text ?? "").Trim();
        switch (t)
        {
            case "Catch fish with a weak bite (!)": return Make(MissionKind.Tug, Tug.Weak);
            case "Catch fish with a strong bite (!!)": return Make(MissionKind.Tug, Tug.Strong);
            case "Catch fish with a ferocious bite (!!!)": return Make(MissionKind.Tug, Tug.Ferocious);
            // IKDContentBonus ids: 13 octopodes, 14 sharks, 15 jellyfish, 16 seadragons, 20 fugu, 21 crabs,
            // 22 mantas, 40 shellfish, 41 squid, 42 shrimp, 55 prehistoric wavekin, 56 mantis shrimp
            case "Catch jellyfish or crabs": return Make(MissionKind.Category, cats: new uint[] { 15, 21 });
            case "Catch sharks": return Make(MissionKind.Category, cats: new uint[] { 14 });
            case "Catch crabs": return Make(MissionKind.Category, cats: new uint[] { 21 });
            case "Catch fugu": return Make(MissionKind.Category, cats: new uint[] { 20 });
            case "Catch shrimp or squid": return Make(MissionKind.Category, cats: new uint[] { 42, 41 });
            case "Catch shrimp or shellfish": return Make(MissionKind.Category, cats: new uint[] { 42, 40 });
            case "Catch mantis shrimp or prehistoric wavekin": return Make(MissionKind.Category, cats: new uint[] { 56, 55 });
        }
        if (t.StartsWith("Catch fish rated ", StringComparison.Ordinal) && t.EndsWith(" or higher", StringComparison.Ordinal))
        {
            var stars = t.Count(c => c == '★');
            if (stars > 0) return Make(MissionKind.MinStars, stars: stars);
        }
        return Make(MissionKind.Unknown);
    }
}
