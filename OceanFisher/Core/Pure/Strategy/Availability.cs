using System;
using System.Collections.Generic;
using System.Linq;

namespace OceanFisher.Core.Pure;

/// <summary>Which fish can bite right now: spot (main or spectral), time of day, weather, intuition.</summary>
internal sealed class Availability
{
    private readonly IFishData data;

    public Availability(IFishData data) => this.data = data;

    /// <summary>All fish of a fishing spot, once per item.</summary>
    public IReadOnlyList<FishInfo> AtSpot(uint spotId) =>
        data.FishAt(spotId).GroupBy(f => f.ItemId).Select(g => g.First()).ToArray();

    public static bool TimeOk(FishInfo f, TimeOfDay t) => f.Times == null || f.Times.Count == 0 || f.Times.Contains(t);

    /// <summary>Weather rules are ignored in a spectral current and when the weather is unknown.</summary>
    public static bool WeatherOk(FishInfo f, EvalContext c) =>
        c.Spectral || c.WeatherId is not { } w || f.Weather.Allows(w);

    /// <summary>Fish that can bite now: right time (or the intuition time test, see <see cref="EvalContext.IntuitionTimeTest"/>) and weather, and intuition fish only while intuition is active.</summary>
    public IReadOnlyList<FishInfo> Available(EvalContext c) =>
        AtSpot(c.SpotId)
            .Where(f => (TimeOk(f, c.Time) || c.IntuitionTimeTest(f)) && WeatherOk(f, c) && (!f.NeedsIntuition || c.IntuitionFor(f)))
            .ToArray();

    /// <summary>Intuition fish whose time and weather fit (whether or not intuition is active).</summary>
    public IReadOnlyList<FishInfo> IntuitionFish(EvalContext c) =>
        AtSpot(c.SpotId).Where(f => f.NeedsIntuition && (TimeOk(f, c.Time) || c.IntuitionTimeTest(f)) && WeatherOk(f, c)).ToArray();

    public static BaitOption? Option(FishInfo f, uint baitOrFish)
    {
        foreach (var o in f.Baits) if (o.BaitId == baitOrFish) return o;
        foreach (var o in f.Mooches) if (o.BaitId == baitOrFish) return o;
        return null;
    }
}
