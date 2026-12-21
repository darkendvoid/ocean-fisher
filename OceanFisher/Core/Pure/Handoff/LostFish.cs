using System;

namespace OceanFisher.Core.Pure;

/// <summary>
/// The game's messages for a fish that got away, a broken line or lost bait, and a count of the casts lost (one
/// cast can bring more than one of them).
/// </summary>
public sealed class LostFish
{
    private DateTime? countedCast;

    /// <summary>Casts lost at this stop.</summary>
    public int ThisStop { get; private set; }

    /// <summary>Whether the LogMessage sheet row says something was lost.</summary>
    public static bool IsLoss(uint logMessageId) => logMessageId is
        1117      // You lose your bait...
        or 1118   // You lose your ... (the item)
        or 1119   // The fish gets away...
        or 1120   // Your line breaks!
        or 3515   // The fish gets away with your ...
        or 3592;  // The fish gets away... You missed your chance!

    /// <param name="castAt">When the line was last cast; null when not known (each message then counts).</param>
    public void Lost(DateTime? castAt)
    {
        if (castAt != null && castAt == countedCast) return;
        countedCast = castAt;
        ThisStop++;
    }

    public void StartStop()
    {
        ThisStop = 0;
        countedCast = null;
    }
}
