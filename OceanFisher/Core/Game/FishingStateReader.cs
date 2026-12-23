using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using OceanFisher.Core.Pure;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace OceanFisher.Core.Game;

/// <summary>
/// Builds the <see cref="FishingSnapshot"/> the strategy decides from, once a frame: GP and level, the stop and
/// the spectral current, bait and inventory, statuses (Fisher's Intuition, Identical Cast, Angler's Art), the
/// actions that can be used right now, the missions, and what has been landed at this stop. Game thread only.
/// </summary>
public sealed unsafe class FishingStateReader : IDisposable
{
    private readonly IObjectTable objects;
    private readonly OceanState ocean;
    private readonly FishingHooks hooks;
    private readonly LuminaGameData gameData;
    private readonly IFishData fishData;
    private readonly FishingReaderOptions options;
    private readonly Dictionary<uint, int> caught = new();
    private int lastZone = -1;
    private bool? lastSpectral;
    private uint lastRoute;
    private bool wasIntuitive;
    private DateTime intuitionGainedAt = DateTime.MinValue;
    private HashSet<uint> requirementFish = new();
    private static readonly TimeSpan GainRace = TimeSpan.FromMilliseconds(500);

    public FishingStateReader(IObjectTable objects, OceanState ocean, FishingHooks hooks, LuminaGameData gameData, IFishData fishData,
        FishingReaderOptions? options = null)
    {
        this.objects = objects;
        this.ocean = ocean;
        this.hooks = hooks;
        this.gameData = gameData;
        this.fishData = fishData;
        this.options = options ?? FishingReaderOptions.Default;
        hooks.Caught += OnCaught;
    }

    /// <summary>The fish most recently landed (null before the first catch of the stop).</summary>
    public uint? LastCatch { get; private set; }

    /// <summary>Whether <see cref="LastCatch"/> was large-sized (Mooch takes those; average ones need Mooch II or Makeshift Bait).</summary>
    public bool? LastCatchLarge { get; private set; }

    /// <summary>Fish landed in this fishing hole (the stop, or its spectral current), by item id.</summary>
    public IReadOnlyDictionary<uint, int> CaughtThisStop => caught;

    public void Dispose() => hooks.Caught -= OnCaught;

    private bool moochRefused;
    private readonly HashSet<uint> refusedActions = new();

    /// <summary>
    /// The game keeps refusing this action (e.g. Surface Slap already used on this catch): leave it out of the usable
    /// actions until the next catch, so the strategy picks something else instead of asking again and again.
    /// </summary>
    public void ActionRefused(uint actionId) => refusedActions.Add(actionId);
    private Dictionary<uint, int>? earnedBy;
    private Dictionary<uint, int>? endedCurrent;   // for the intuition report only
    private bool makeshiftSinceCatch;
    private bool lastCatchUnderMakeshift;

    /// <summary>Neither mooch can be used on the last catch: the strategy should stop planning on one until the next catch.</summary>
    public void MoochRefused() => moochRefused = true;

    private void OnCaught(uint itemId, int amount, bool isLarge)
    {
        LastCatch = itemId;
        LastCatchLarge = isLarge;
        // Makeshift Bait counts for casts started under it: seen up at any time since the catch before, it may have.
        lastCatchUnderMakeshift = makeshiftSinceCatch;
        makeshiftSinceCatch = false;
        moochRefused = false;
        refusedActions.Clear();
        DebugLog.Write("Landed {Fish} x{Amount}{Size}", fishData.Fish(itemId >= FishingIds.HqOffset ? itemId - FishingIds.HqOffset : itemId)?.Name ?? itemId.ToString(),
            Math.Max(1, amount), isLarge ? " (large)" : "");
        // The catch that earned Fisher's Intuition can be reported just after the status shows up: it already
        // counted towards that requirement, so it mustn't count again towards the next one.
        if (DateTime.Now - intuitionGainedAt < GainRace && requirementFish.Contains(itemId))
        {
            if (earnedBy != null) earnedBy[itemId] = earnedBy.GetValueOrDefault(itemId) + Math.Max(1, amount);
            return;
        }
        caught[itemId] = caught.GetValueOrDefault(itemId) + Math.Max(1, amount);
    }

    /// <summary>Forgets what was landed (called on its own at a new stop and when Fisher's Intuition is gained).</summary>
    public void ResetCaught()
    {
        caught.Clear();
        earnedBy = null;
        endedCurrent = null;
        LastCatch = null;
        LastCatchLarge = null;
        lastCatchUnderMakeshift = false;
        lastSpectral = null;
        moochRefused = false;
        refusedActions.Clear();
    }

    /// <summary>The snapshot for this frame, or null when not aboard (or the route isn't known).</summary>
    public FishingSnapshot? Read(Goal goal, DateTime now)
    {
        ocean.Update(now);
        if (!ocean.Aboard) return null;
        var me = objects.LocalPlayer;
        if (me == null) return null;
        var stop = ocean.Stop;
        if (stop == null) return null;

        var zone = ocean.Zone;
        if (zone != lastZone || ocean.RouteId != lastRoute)
        {
            lastZone = zone;
            lastRoute = ocean.RouteId;
            ResetCaught();
        }
        else if (lastSpectral is { } was && was != ocean.Spectral)
        {
            endedCurrent = was ? new Dictionary<uint, int>(caught) : null;
            // A spectral current starting or ending moves us to another fishing hole, and the game starts every
            // intuition requirement over (1/3 Crimson Kelp before the current counts for nothing in it).
            if (caught.Count > 0)
            {
                DebugLog.Write("Spectral current {State}: intuition requirement counts start over", ocean.Spectral ? "started" : "ended");
                caught.Clear();
            }
        }
        lastSpectral = ocean.Spectral;

        float intuitionLeft = 0, identicalLeft = 0;
        var slapped = false;
        var makeshift = false;
        bool chum = false, prize = false;
        var anglersArt = 0;
        foreach (var s in me.StatusList)
        {
            switch (s.StatusId)
            {
                case FishingIds.StatusFishersIntuition: intuitionLeft = Math.Max(intuitionLeft, s.RemainingTime); break;
                // Presence is what counts: the status may carry no timer while it waits for the next cast.
                case FishingIds.StatusIdenticalCast: identicalLeft = Math.Max(identicalLeft, Math.Max(s.RemainingTime, 0.1f)); break;
                case FishingIds.StatusSurfaceSlap: slapped = true; break;
                case FishingIds.StatusMakeshiftBait: makeshift = true; break;
                case FishingIds.StatusChum: chum = true; break;
                case FishingIds.StatusPrizeCatch: prize = true; break;
                case FishingIds.StatusAnglersArt: anglersArt = Math.Max(anglersArt, s.Param); break;
            }
        }
        if (makeshift) makeshiftSinceCatch = true;
        var intuitive = intuitionLeft > 0;
        if (intuitive && !wasIntuitive)
        {
            earnedBy = new Dictionary<uint, int>(caught);
            caught.Clear();
            intuitionGainedAt = now;
        }
        else if (!intuitive) earnedBy = null;
        wasIntuitive = intuitive;
        requirementFish = RequirementFish(stop);

        var handler = Handler();
        var player = GamePlayerState.Instance();
        var laterStops = ocean.Route is { } route ? route.Stops.Skip(zone + 1).ToArray() : Array.Empty<StopInfo>();
        return new FishingSnapshot(
            goal, stop, ocean.Spectral, ocean.WeatherId, ocean.SecondsLeftInZone, ocean.SecondsLeftInSpectral(now),
            (int)me.CurrentGp, (int)me.MaxGp, me.Level,
            ReadInventory(stop, laterStops),
            player == null ? 0 : player->FishingBait,
            intuitive, intuitionLeft,
            new Dictionary<uint, int>(caught),
            LastCatch,
            !moochRefused && handler != null && handler->CanMoochPreviousCatch,
            !moochRefused && handler != null && handler->CanMooch2PreviousCatch,
            handler != null && handler->CanIdenticalCastPreviousCatch,
            identicalLeft > 0, anglersArt,
            ReadUsableActions(me.Level),
            ocean.Missions(),
            IsInFishLog)
        {
            IntuitionEarnedBy = earnedBy == null ? null : new Dictionary<uint, int>(earnedBy),
            CaughtInEndedCurrent = endedCurrent,
            IntuitionSettled = !intuitive || now - intuitionGainedAt >= GainRace + TimeSpan.FromMilliseconds(150),
            CanSurfaceSlap = handler != null && handler->CanSurfaceSlapPreviousCatch,
            SurfaceSlapActive = slapped,
            MakeshiftBaitActive = makeshift,
            LastCatchLarge = LastCatchLarge,
            LastCatchUnderMakeshift = lastCatchUnderMakeshift,
            SpectralDoneThisStop = ocean.SpectralDoneThisStop,
            NextSpectralSeconds = ocean.NextSpectralSeconds,
            ChumActive = chum,
            PrizeCatchActive = prize,
            LaterStops = laterStops,
        };
    }

    /// <summary>The fishing event handler, or null outside fishing.</summary>
    public static FishingEventHandler* Handler()
    {
        var framework = EventFramework.Instance();
        return framework == null ? null : framework->EventHandlerModule.FishingEventHandler;
    }

    /// <summary>True when the fish is already in the fish log, or can't be (not logged, unknown): nothing to catch it for.</summary>
    public bool IsInFishLog(uint itemId)
    {
        // Without the fish tables nothing is known: say "not caught" so goals don't silently see a finished log
        // (see <see cref="LuminaGameData.FishMetaAvailable"/>), rather than "everything caught".
        if (!gameData.FishMetaAvailable) return false;
        var meta = gameData.FishOf(itemId);
        if (meta == null || !meta.IsInLog || meta.FishParameterId == 0) return true;
        var player = GamePlayerState.Instance();
        return player == null || player->IsFishCaught(meta.FishParameterId);
    }

    private HashSet<uint> RequirementFish(StopInfo stop)
    {
        var set = new HashSet<uint>();
        foreach (var spot in new[] { stop.MainSpotId, stop.SpectralSpotId })
            foreach (var f in fishData.FishAt(spot))
                foreach (var r in f.Intuition) set.Add(r.ItemId);
        return set;
    }

    private Dictionary<uint, int> ReadInventory(StopInfo stop, IReadOnlyList<StopInfo> laterStops)
    {
        var ids = new HashSet<uint>(options.ExtraItemIds);
        foreach (var id in options.CordialIds)
        {
            ids.Add(id);
            ids.Add(id + FishingIds.HqOffset);
        }
        // The later stops' baits too: the mission look-ahead counts what they can catch.
        foreach (var spot in laterStops.Prepend(stop).SelectMany(x => new[] { x.MainSpotId, x.SpectralSpotId }))
        {
            foreach (var f in fishData.FishAt(spot))
                foreach (var b in f.Baits)
                    ids.Add(b.BaitId);
        }
        var counts = new Dictionary<uint, int>();
        var inventory = InventoryManager.Instance();
        if (inventory == null) return counts;
        foreach (var id in ids)
        {
            if (id >= FishingIds.HqOffset) continue; // counted with the normal id below
            var n = inventory->GetInventoryItemCount(id) + inventory->GetInventoryItemCount(id, true);
            if (n > 0) counts[id] = n;
        }
        // Cordials are counted by quality too: the HQ one is usable under id + 1,000,000.
        foreach (var id in options.CordialIds)
        {
            var hq = inventory->GetInventoryItemCount(id, true);
            if (hq > 0) counts[id + FishingIds.HqOffset] = hq;
        }
        return counts;
    }

    private HashSet<uint> ReadUsableActions(int level)
    {
        var set = new HashSet<uint>();
        var manager = ActionManager.Instance();
        if (manager == null) return set;
        var ui = UIState.Instance();
        // Fishing actions the character has unlocked and that aren't recharging, whatever the line and the GP are doing
        // (the strategy weighs GP and phase; the executor still asks the game before acting).
        foreach (var id in FishingIds.Actions)
        {
            if (refusedActions.Contains(id)) continue;
            if (gameData.ActionUnlock(id) is { } unlock)
            {
                if (level < unlock.Level) continue;
                if (unlock.UnlockLink != 0 && (ui == null || !ui->IsUnlockLinkUnlockedOrQuestCompleted(unlock.UnlockLink))) continue;
                if (manager->IsRecastTimerActive(ActionType.Action, id)) continue;
                set.Add(id);
            }
            else if (manager->GetActionStatus(ActionType.Action, id) == 0)
            {
                set.Add(id); // the sheet couldn't be read: fall back to what the game says right now
            }
        }
        // Cordials: an item id in the set means "you have it and it can be used now" (HQ under id + 1,000,000).
        var inventory = InventoryManager.Instance();
        if (inventory != null)
        {
            foreach (var id in options.CordialIds)
            {
                if (!refusedActions.Contains(id) && inventory->GetInventoryItemCount(id) > 0 && manager->GetActionStatus(ActionType.Item, id, 0xE0000000uL, true, true, null) == 0)
                    set.Add(id);
                var hq = id + FishingIds.HqOffset;
                if (!refusedActions.Contains(hq) && inventory->GetInventoryItemCount(id, true) > 0 && manager->GetActionStatus(ActionType.Item, hq, 0xE0000000uL, true, true, null) == 0)
                    set.Add(hq);
            }
        }
        return set;
    }
}
