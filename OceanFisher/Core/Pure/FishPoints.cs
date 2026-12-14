namespace OceanFisher.Core.Pure;

/// <summary>Points arithmetic: a large-sized fish is worth double (every stop score of 2026-12-12/13 matches that).</summary>
internal static class FishPoints
{
    /// <summary>
    /// The points one average-sized fish is worth, from the game's points total for it in a stop. The game's count of
    /// fish landed doesn't say which were large, so our own catches do: null when they don't add up to the game's count
    /// (a catch we didn't see), since the split between sizes is then unknown.
    /// </summary>
    public static int? PerFish(long total, int gameLanded, int ourLanded, int ourLarge)
    {
        if (total <= 0 || gameLanded <= 0 || ourLanded != gameLanded || ourLarge < 0 || ourLarge > ourLanded) return null;
        return (int)System.Math.Round(total / (double)(ourLanded + ourLarge));
    }
}
