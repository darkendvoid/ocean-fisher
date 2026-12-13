namespace OceanFisher.Core.Pure;

/// <summary>
/// What the "Missing from fish log" goal turns into where there is nothing missing to catch: points once Fisher is at
/// the level cap, experience (the Leveling goal) below it.
/// </summary>
public static class GoalFallback
{
    public const int MaxLevel = 100;

    /// <summary>Leveling below <see cref="MaxLevel"/>, Points at it. An unknown level (0) counts as the cap.</summary>
    public static Goal When(int fisherLevel) => fisherLevel is > 0 and < MaxLevel ? Goal.Leveling : Goal.Points;

    /// <summary>The goal to fish for: the chosen one, unless it is MissingFish and <paramref name="missing"/> is 0.</summary>
    public static Goal For(Goal goal, int missing, int fisherLevel) =>
        goal == Goal.MissingFish && missing == 0 ? When(fisherLevel) : goal;

    public static string Name(Goal goal) => goal switch
    {
        Goal.Leveling => "experience",
        Goal.Points => "points",
        _ => "missing fish",
    };
}
