using System;
using System.Linq;
using OceanFisher.Core.Game;
using PureIds = OceanFisher.Core.Pure.FishingIds;

namespace OceanFisher.Core.Voyages;

/// <summary>Which baits a voyage will have: the ones in the bags and the ones the plugin buys on the way.</summary>
public static class BaitPolicy
{
    public static readonly uint[] OceanBaits = [29714, 29715, 29716];
    public static readonly uint[] SyneyhilBaits = [2587, 2591, 2603, 2606, 2613];
    public static readonly uint[] UnbuyableBaits = [2619, 12704, 27590, 36593];

    /// <summary>An ocean bait (sold at the Limsa bait merchant, or the Versatile Lure).</summary>
    public static bool IsOcean(uint id) => OceanBaits.Contains(id) || PureIds.IsOceanBait(id);

    /// <summary>
    /// True when the bait is in the bags or will be bought: ocean baits whose stock target is above 0, and
    /// Syneyhil's baits when buying special baits is on with a target above 0. Game thread (it reads the bags).
    /// </summary>
    public static bool WillHave(Configuration config, uint id)
    {
        if (NpcScreens.Count(id) > 0) return true;
        if (id == PureIds.Ragworm) return config.RagwormTarget > 0;
        if (id == PureIds.Krill) return config.KrillTarget > 0;
        if (id == PureIds.PlumpWorm) return config.PlumpWormTarget > 0;
        if (IsOcean(id)) return true;
        return SyneyhilBaits.Contains(id) && config.BuySpecialBaits && config.SpecialBaitTarget > 0;
    }
}
