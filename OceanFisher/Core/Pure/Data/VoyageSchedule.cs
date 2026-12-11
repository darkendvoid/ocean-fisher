using System;
using System.Collections.Generic;

namespace OceanFisher.Core.Pure;

/// <summary>Ocean fishing voyage schedule (pure). Slot n boards at 57600 + n * 7200 Unix seconds.</summary>
public static class VoyageSchedule
{
    public const long Epoch = 57600;
    public const long SlotSeconds = 7200;
    public const long BoardingSeconds = 900;

    /// <summary>Slot whose period contains <paramref name="nowUnix"/> (floor, also for times before the epoch).</summary>
    public static long SlotAt(long nowUnix) => FloorDiv(nowUnix - Epoch, SlotSeconds);

    public static long BoardingStart(long slot) => Epoch + slot * SlotSeconds;

    /// <summary>Seconds until the next boarding opens (0 while a boarding window is open).</summary>
    public static long SecondsUntilBoarding(long nowUnix)
    {
        var slot = SlotAt(nowUnix);
        if (nowUnix < BoardingStart(slot) + BoardingSeconds) return 0;
        return BoardingStart(slot + 1) - nowUnix;
    }

    /// <summary>The route of one line for a slot, or null if the table/route is missing.</summary>
    public static RouteInfo? RouteFor(long slot, bool indigo,
        IReadOnlyDictionary<uint, RouteInfo> routes, IReadOnlyList<(uint Indigo, uint Second)> table)
    {
        if (table.Count == 0) return null;
        var row = table[(int)(((slot % table.Count) + table.Count) % table.Count)];
        return routes.TryGetValue(indigo ? row.Indigo : row.Second, out var r) ? r : null;
    }

    /// <summary>
    /// The next <paramref name="count"/> slots starting with the one whose boarding window is open now (or
    /// the next to board). Per slot the Indigo line comes first, then the second line, when requested.
    /// </summary>
    public static IReadOnlyList<Voyage> Upcoming(long nowUnix, int count, bool indigo, bool secondLine,
        IReadOnlyDictionary<uint, RouteInfo> routes, IReadOnlyList<(uint Indigo, uint Second)> table)
    {
        var result = new List<Voyage>();
        if (count <= 0 || table.Count == 0 || (!indigo && !secondLine)) return result;
        var slot = SlotAt(nowUnix);
        if (nowUnix >= BoardingStart(slot) + BoardingSeconds) slot++;   // window closed: start at the next one
        var limit = slot + count + table.Count;   // guard against tables whose routes are all missing
        while (result.Count < count && slot <= limit)
        {
            var start = BoardingStart(slot);
            if (indigo && RouteFor(slot, true, routes, table) is { } a) result.Add(new Voyage(start, a));
            if (result.Count < count && secondLine && RouteFor(slot, false, routes, table) is { } b)
                result.Add(new Voyage(start, b));
            slot++;
        }
        return result;
    }

    private static long FloorDiv(long a, long b) => a / b - (a % b != 0 && (a < 0) != (b < 0) ? 1 : 0);
}
