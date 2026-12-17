using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using OceanFisher.Core.Pure;

namespace OceanFisher;

/// <summary>Which line(s) of voyages to join.</summary>
public enum RouteLine
{
    Auto = 0,
    Indigo = 1,
    SecondLine = 2,
}

/// <summary>What the plugin has learned in play about one fish (points per fish, Double / Triple Hook yields).</summary>
[Serializable]
public sealed class LearnedFishEntry
{
    public int Points { get; set; }
    public int DoubleHookYield { get; set; }
    public int TripleHookYield { get; set; }
    public int Samples { get; set; }

    // Raw yield observations (fish landed per Double / Triple Hook). A yield is only applied once there are enough.
    public int DoubleSum { get; set; }
    public int DoubleCount { get; set; }
    public int TripleSum { get; set; }
    public int TripleCount { get; set; }

}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // Goal and schedule
    public Goal Goal { get; set; } = Goal.Points;
    public RouteLine Line { get; set; } = RouteLine.Auto;
    public bool AutoJoin { get; set; }
    public int LeadMinutes { get; set; } = 3;

    // Hand-off
    public bool PauseAutomator { get; set; } = true;
    public bool DisableAutoHook { get; set; } = true;
    public bool SwitchGearset { get; set; } = true;
    /// <summary>Before a voyage, Repair All when any equipped item is below <see cref="Core.Pure.RepairPlanner.DefaultThreshold"/>%.</summary>
    public bool RepairGear { get; set; } = true;
    public bool RestoreGearset { get; set; } = true;

    // Bait (target stock per ocean bait)
    public int RagwormTarget { get; set; } = 99;
    public int KrillTarget { get; set; } = 99;
    public int PlumpWormTarget { get; set; } = 99;
    public bool BuySpecialBaits { get; set; } = true;
    public int SpecialBaitTarget { get; set; } = 20;

    // Actions
    public bool UseDoubleHook { get; set; } = true;
    public bool UseTripleHook { get; set; } = true;
    public bool UseIdenticalCast { get; set; } = true;
    public bool UseMakeshiftBait { get; set; } = true;
    public bool UsePrizeCatch { get; set; } = true;
    public bool UseChum { get; set; } = true;
    public bool UseThaliaksFavor { get; set; } = true;
    public bool UseCordials { get; set; } = true;
    public bool ChaseBlueFishInPointsMode { get; set; } = true;
    public bool FishForSpectralCurrent { get; set; } = true;
    public int TripleHookMinValue { get; set; } = 700;
    public int DoubleHookMinValue { get; set; } = 200;

    // After the voyage
    public bool DesynthAfterVoyage { get; set; } = true;

    /// <summary>Aboard, sell fish the desynthesis would take to the ship's merchant when the bags run short of room.</summary>
    public bool SellFishForRoom { get; set; } = true;

    /// <summary>Item ids never desynthesized (legendary fish are always kept).</summary>
    public List<uint> KeepItemIds { get; set; } = new();

    /// <summary>Seconds the end-of-voyage results stay on screen before they are closed.</summary>
    public int ResultsSeconds { get; set; } = 15;

    /// <summary>Keep the character from being flagged AFK while a run is under way.</summary>
    public bool PreventAfk { get; set; } = true;

    // Interface
    public bool ShowOverlay { get; set; } = true;
    public bool DebugLogging { get; set; }
    public bool MainWindowOpen { get; set; }

    /// <summary>The main window was minimized to the small floating status window.</summary>
    public bool MainWindowMinimized { get; set; }

    /// <summary>Points and yields observed in play, by fish item id.</summary>
    public Dictionary<uint, LearnedFishEntry> LearnedFish { get; set; } = new();

    /// <summary>
    /// The best voyage total (the results window's) by route id: with no missing fish available, the Missing goal's
    /// points fallback takes the route with the lowest one, or one never recorded.
    /// </summary>
    public Dictionary<uint, int> RouteBestPoints { get; set; } = new();

    /// <summary>A key that changes when any setting the fishing strategy reads changes (the settings record itself compares by reference).</summary>
    public string StrategyKey()
        => $"{UseDoubleHook}{UseTripleHook}{UseIdenticalCast}{UseMakeshiftBait}{UsePrizeCatch}{UseChum}{UseThaliaksFavor}{UseCordials}{ChaseBlueFishInPointsMode}{FishForSpectralCurrent}|{TripleHookMinValue}|{DoubleHookMinValue}";

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
