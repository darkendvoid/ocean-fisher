using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace OceanFisher.Core.Pure;

/// <summary>
/// Fish strategy data loaded from the embedded <c>ocean-fish.json</c> (built by tools/build_fish_data.py).
/// Implements <see cref="IFishData"/>; values learned in play replace the estimated defaults.
/// </summary>
public sealed class FishDatabase : IFishData
{
    private readonly object gate = new();
    private readonly List<FishInfo> all;
    private readonly Dictionary<uint, FishInfo> byItem = new();
    private readonly Dictionary<uint, List<FishInfo>> bySpot = new();
    private readonly Dictionary<(uint Spot, uint Bait), BaitPool> pools = new();
    private readonly Dictionary<uint, uint[]> categories = new();

    private FishDatabase(List<FishInfo> fish, List<BaitPool> poolList, Dictionary<uint, uint[]> cats)
    {
        all = fish;
        categories = cats;
        foreach (var f in fish)
        {
            if (!byItem.ContainsKey(f.ItemId)) byItem[f.ItemId] = f;
            if (!bySpot.TryGetValue(f.FishingSpotId, out var l)) bySpot[f.FishingSpotId] = l = new List<FishInfo>();
            l.Add(f);
        }
        foreach (var p in poolList) pools[(p.FishingSpotId, p.BaitId)] = p;
    }

    public string GameVersion { get; private set; } = "";

    public IReadOnlyList<FishInfo> AllFish
    {
        get { lock (gate) return all.ToArray(); }
    }

    public IReadOnlyCollection<uint> Spots
    {
        get { lock (gate) return bySpot.Keys.OrderBy(x => x).ToArray(); }
    }

    public static FishDatabase Load(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var fish = new List<FishInfo>();
        foreach (var e in root.GetProperty("fish").EnumerateArray())
            fish.Add(ParseFish(e));

        var poolList = new List<BaitPool>();
        foreach (var e in root.GetProperty("pools").EnumerateArray())
        {
            var catches = new Dictionary<uint, int>();
            foreach (var c in e.GetProperty("catches").EnumerateObject())
                catches[uint.Parse(c.Name)] = c.Value.GetInt32();
            poolList.Add(new BaitPool(e.GetProperty("spot").GetUInt32(), e.GetProperty("bait").GetUInt32(),
                catches, e.GetProperty("escapes").GetInt32()));
        }

        var cats = new Dictionary<uint, uint[]>();
        foreach (var e in root.GetProperty("fish").EnumerateArray())
        {
            var id = e.GetProperty("itemId").GetUInt32();
            if (!cats.ContainsKey(id))
                cats[id] = e.GetProperty("categories").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
        }

        return new FishDatabase(fish, poolList, cats)
        {
            GameVersion = root.TryGetProperty("gameVersion", out var gv) ? gv.GetString() ?? "" : "",
        };
    }

    private static FishInfo ParseFish(JsonElement e)
    {
        var w = e.GetProperty("weather");
        var wkind = (WeatherRuleKind)w.GetProperty("kind").GetInt32();
        var wids = w.GetProperty("ids").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
        IReadOnlyList<TimeOfDay>? times = null;
        if (e.GetProperty("times").ValueKind == JsonValueKind.Array)
            times = e.GetProperty("times").EnumerateArray().Select(x => (TimeOfDay)x.GetInt32()).ToArray();
        return new FishInfo(
            e.GetProperty("itemId").GetUInt32(),
            e.GetProperty("name").GetString() ?? "",
            e.GetProperty("spot").GetUInt32(),
            e.GetProperty("spectral").GetBoolean(),
            e.GetProperty("stars").GetInt32(),
            (Tug)e.GetProperty("tug").GetInt32(),
            (Hookset)e.GetProperty("hookset").GetInt32(),
            e.GetProperty("points").GetInt32(),
            e.GetProperty("pointsKnown").GetBoolean(),
            e.GetProperty("dh").GetInt32(),
            e.GetProperty("th").GetInt32(),
            ParseOptions(e.GetProperty("baits")),
            ParseOptions(e.GetProperty("mooches")),
            e.GetProperty("moochOnly").GetBoolean(),
            e.GetProperty("intuition").EnumerateArray()
                .Select(x => new IntuitionRequirement(x.GetProperty("id").GetUInt32(), x.GetProperty("count").GetInt32()))
                .ToArray(),
            e.GetProperty("intuitionSeconds").GetInt32(),
            times,
            wkind == WeatherRuleKind.Any ? WeatherRule.AnyWeather : new WeatherRule(wkind, wids),
            e.GetProperty("legendary").GetBoolean());
    }

    private static IReadOnlyList<BaitOption> ParseOptions(JsonElement arr)
    {
        var list = new List<BaitOption>();
        foreach (var b in arr.EnumerateArray())
        {
            BiteWindow? bite = null;
            var min = b.GetProperty("min");
            var max = b.GetProperty("max");
            if (min.ValueKind == JsonValueKind.Number)
                bite = new BiteWindow(min.GetSingle(), max.ValueKind == JsonValueKind.Number ? max.GetSingle() : null);
            list.Add(new BaitOption(b.GetProperty("id").GetUInt32(), bite, b.GetProperty("best").GetBoolean()));
        }
        return list;
    }

    public FishInfo? Fish(uint itemId)
    {
        lock (gate) return byItem.TryGetValue(itemId, out var f) ? f : null;
    }

    public IReadOnlyList<FishInfo> FishAt(uint fishingSpotId)
    {
        lock (gate) return bySpot.TryGetValue(fishingSpotId, out var l) ? l.ToArray() : Array.Empty<FishInfo>();
    }

    public BaitPool? Pool(uint fishingSpotId, uint baitId)
    {
        lock (gate) return pools.TryGetValue((fishingSpotId, baitId), out var p) ? p : null;
    }

    public IReadOnlyList<uint> BonusCategories(uint itemId)
    {
        lock (gate) return categories.TryGetValue(itemId, out var c) ? c : Array.Empty<uint>();
    }

    /// <summary>
    /// Replace points and the Double/Triple Hook yields of a fish (every spot it appears in) with values
    /// observed in play. Learned values always win over the estimates. Non-positive arguments are ignored.
    /// </summary>
    public void ApplyLearned(uint itemId, int points, int dhYield, int thYield)
    {
        lock (gate)
        {
            for (var i = 0; i < all.Count; i++)
            {
                var f = all[i];
                if (f.ItemId != itemId) continue;
                var n = f with
                {
                    Points = points > 0 ? points : f.Points,
                    PointsKnown = points > 0 || f.PointsKnown,
                    DoubleHookYield = dhYield > 0 ? dhYield : f.DoubleHookYield,
                    TripleHookYield = thYield > 0 ? thYield : f.TripleHookYield,
                };
                all[i] = n;
                var spotList = bySpot[f.FishingSpotId];
                spotList[spotList.IndexOf(f)] = n;
                if (ReferenceEquals(byItem[itemId], f) || byItem[itemId] == f) byItem[itemId] = n;
            }
        }
    }
}
