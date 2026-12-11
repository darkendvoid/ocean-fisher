using System;
using System.Collections.Generic;
using System.Linq;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Game;

/// <summary>
/// Turns the English text of an IKDPlayerMissionCondition row ("Catch fish with a strong bite (!!)") into a
/// <see cref="Mission"/>. Rows in another language (placeholders) don't parse and give null.
/// </summary>
public static class MissionParser
{
    // IKDContentBonus ids (see DESIGN section 2).
    private const uint Octopodes = 13, Sharks = 14, Jellyfish = 15, Seadragons = 16, Fugu = 20, Crabs = 21, Mantas = 22,
        Shellfish = 40, Squid = 41, Shrimp = 42, PrehistoricWavekin = 55, MantisShrimp = 56;

    // Longest phrases first: "mantis shrimp" must be taken before "shrimp".
    private static readonly (string Word, uint Category)[] Words =
    [
        ("prehistoric wavekin", PrehistoricWavekin), ("mantis shrimp", MantisShrimp),
        ("octopodes", Octopodes), ("octopus", Octopodes), ("sharks", Sharks), ("shark", Sharks),
        ("jellyfish", Jellyfish), ("seadragons", Seadragons), ("seadragon", Seadragons), ("fugu", Fugu),
        ("crabs", Crabs), ("crab", Crabs), ("mantas", Mantas), ("manta", Mantas), ("shellfish", Shellfish),
        ("squid", Squid), ("shrimp", Shrimp),
    ];

    public static Mission? Parse(uint id, string text, int target, int progress)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        var lower = t.ToLowerInvariant();
        if (!lower.StartsWith("catch", StringComparison.Ordinal)) return null;

        if (lower.Contains("weak bite"))
            return new Mission(id, t, MissionKind.Tug, Tug.Weak, 0, Array.Empty<uint>(), target, progress);
        if (lower.Contains("strong bite"))
            return new Mission(id, t, MissionKind.Tug, Tug.Strong, 0, Array.Empty<uint>(), target, progress);
        if (lower.Contains("ferocious bite"))
            return new Mission(id, t, MissionKind.Tug, Tug.Ferocious, 0, Array.Empty<uint>(), target, progress);

        var stars = t.Count(c => c == '★');
        if (stars > 0 && lower.Contains("or higher"))
            return new Mission(id, t, MissionKind.MinStars, Tug.Unknown, stars, Array.Empty<uint>(), target, progress);

        var categories = new List<uint>();
        var rest = lower;
        foreach (var (word, category) in Words)
        {
            if (!rest.Contains(word, StringComparison.Ordinal)) continue;
            if (!categories.Contains(category)) categories.Add(category);
            rest = rest.Replace(word, " ", StringComparison.Ordinal);
        }
        if (categories.Count > 0)
            return new Mission(id, t, MissionKind.Category, Tug.Unknown, 0, categories, target, progress);
        return new Mission(id, t, MissionKind.Unknown, Tug.Unknown, 0, Array.Empty<uint>(), target, progress);
    }
}
