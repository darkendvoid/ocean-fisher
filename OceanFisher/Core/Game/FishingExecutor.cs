using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using OceanFisher.Core.Pure;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace OceanFisher.Core.Game;

/// <summary>Where the line is, as far as the executor can tell from the game's fishing handler.</summary>
public enum FishingPhase
{
    /// <summary>No fishing handler (not aboard, or the game hasn't made it yet).</summary>
    NotFishing,

    /// <summary>Line out of the water and a new action is possible (cast, mooch, change bait...).</summary>
    Ready,

    /// <summary>Line in the water, nothing has bitten.</summary>
    LineInWater,

    /// <summary>Something bit: hook it now.</summary>
    Bite,

    /// <summary>Casting, reeling in, hooking, quitting: wait.</summary>
    Busy,
}

/// <summary>What happened to a request to do something.</summary>
public enum ExecResult
{
    /// <summary>The game was told to do it.</summary>
    Issued,

    /// <summary>Nothing to do (e.g. a wait, or the bait is already on).</summary>
    Nothing,

    /// <summary>Held back: too soon after the last command, or the same one is still being awaited.</summary>
    Throttled,

    /// <summary>The character can't act now (loading, cutscene...).</summary>
    Blocked,

    /// <summary>The game says that action can't be used right now.</summary>
    Unavailable,

    /// <summary>The game refused the command.</summary>
    Failed,
}

/// <summary>
/// Carries out what the strategy decided: one fishing action or one hook decision at a time, never faster than
/// every 300 ms, and the same command again only after the state has changed or 1.5 s have passed. Records when
/// the line was cast, with which bait (or mooch fish) and whether in a spectral current. Call
/// <see cref="Update"/> every frame. Game thread only.
/// </summary>
public sealed unsafe class FishingExecutor : IDisposable
{
    private static readonly TimeSpan MinGap = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan OwnCastWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RepeatAfter = TimeSpan.FromMilliseconds(1500);

    private readonly ICondition condition;
    private readonly OceanState ocean;
    private readonly FishingHooks hooks;
    private readonly IPluginLog log;
    private DateTime lastCommandAt = DateTime.MinValue;
    private string? lastKey;
    private DateTime lastKeyAt = DateTime.MinValue;
    private FishingState lastKeyState;
    private uint lastKeyBait;
    private FishingState lastState;
    private uint lastCaughtItem;
    private DateTime lastOwnCastAt = DateTime.MinValue;

    public FishingExecutor(ICondition condition, OceanState ocean, FishingHooks hooks, IPluginLog log)
    {
        this.condition = condition;
        this.ocean = ocean;
        this.hooks = hooks;
        this.log = log;
        hooks.Caught += OnCaught;
    }

    /// <summary>When the line was last cast (null when it is not out, or never).</summary>
    public DateTime? CastAt { get; private set; }

    /// <summary>When the latest cast went out, kept after the line is back (for the game's messages about it).</summary>
    public DateTime? LastCastAt { get; private set; }

    /// <summary>The bait id, or for a mooch the item id of the fish mooched from, of the cast in the water.</summary>
    public uint CastBaitOrMoochFish { get; private set; }

    /// <summary>The cast went out while a spectral current was on.</summary>
    public bool CastInSpectral { get; private set; }

    /// <summary>The cast went out with Chum up: its fish bites 40% sooner (set by the runner, which reads the status).</summary>
    public bool CastUnderChum { get; set; }

    /// <summary>
    /// Seconds since the cast on the clock the bite windows are given in: under Chum the wait after the cast is shorter
    /// than usual, so it is scaled back (<see cref="Pure.FishingIds.UsualBite"/>) to compare it with the usual windows.
    /// </summary>
    public float BiteClock(DateTime now) =>
        CastUnderChum ? Pure.FishingIds.UsualBite(SecondsSinceCast(now)) : SecondsSinceCast(now);

    /// <summary>How far off <see cref="BiteClock"/> may be either way (only under Chum, whose effect is known within a range).</summary>
    public float BiteSpread(DateTime now) => CastUnderChum ? Pure.FishingIds.ChumSpread(SecondsSinceCast(now)) : 0;

    /// <summary>When the line last settled in the water (null when it is not).</summary>
    public DateTime? LineInWaterAt { get; private set; }

    /// <summary>The last command issued, for the debug log and the UI.</summary>
    public string LastCommand { get; private set; } = "";

    public FishingState? State
    {
        get
        {
            var h = FishingStateReader.Handler();
            return h == null ? null : h->State;
        }
    }

    public FishingPhase Phase
    {
        get
        {
            var h = FishingStateReader.Handler();
            if (h == null) return FishingPhase.NotFishing;
            return h->State switch
            {
                FishingState.None or FishingState.PoleReady => FishingPhase.Ready,
                FishingState.LineInWater => FishingPhase.LineInWater,
                FishingState.Bite => FishingPhase.Bite,
                _ => FishingPhase.Busy,
            };
        }
    }

    public float SecondsSinceCast(DateTime now) => CastAt is { } at ? (float)(now - at).TotalSeconds : 0f;

    public void Dispose() => hooks.Caught -= OnCaught;

    private void OnCaught(uint itemId, int amount, bool isLarge) => lastCaughtItem = itemId;

    /// <summary>Keeps track of the line: forgets the cast once the line is out of the water, notes when it landed.</summary>
    public void Update(DateTime now)
    {
        var h = FishingStateReader.Handler();
        var state = h == null ? FishingState.None : h->State;
        if (state != lastState)
        {
            if (state == FishingState.CastingOut)
            {
                // A new cast: the previous bite's strength means nothing now. If we didn't make it (by hand, by
                // AutoHook), note when and with what it went out.
                hooks.ClearTug();
                if (now - lastOwnCastAt > OwnCastWindow) AdoptCast(now, h);
            }
            else if (state == FishingState.LineInWater && CastAt == null)
            {
                // The line is in the water and we never saw it go out (plugin started mid-cast).
                hooks.ClearTug();
                AdoptCast(now, h);
            }
            if (state == FishingState.LineInWater) LineInWaterAt = now;
            if (lastState is FishingState.LineInWater or FishingState.Bite or FishingState.Hooking
                && state is FishingState.PoleReady or FishingState.None or FishingState.PullingPoleIn or FishingState.Quitting)
            {
                // The line is back: the cast is over.
                CastAt = null;
                LineInWaterAt = null;
            }
            lastState = state;
        }
    }

    /// <summary>Takes over a cast somebody else made: its start, bait (or mooch fish) and whether the current was on.</summary>
    private void AdoptCast(DateTime now, FishingEventHandler* h)
    {
        CastAt = LastCastAt = now;
        CastInSpectral = ocean.Spectral;
        CastUnderChum = false;
        var mooch = h != null && (h->CurrentCastBaitFlags & FishingBaitFlags.Mooch) != 0;
        CastBaitOrMoochFish = mooch && lastCaughtItem != 0 ? lastCaughtItem : CurrentBait();
        DebugLog.Write("Adopted a cast made elsewhere ({Bait})", CastBaitOrMoochFish);
    }

    /// <summary>Not loading, in a cutscene, knocked out or otherwise unable to act.</summary>
    public bool CanAct()
    {
        // No handler check: the game may only create the fishing handler with the first cast.
        return !(condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]
                 || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]
                 || condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.OccupiedInQuestEvent]
                 || condition[ConditionFlag.OccupiedSummoningBell] || condition[ConditionFlag.Unconscious]
                 || condition[ConditionFlag.Occupied39]);
    }

    /// <summary>Carries out one action from the strategy.</summary>
    public ExecResult Execute(FishingAction action, DateTime now)
    {
        switch (action)
        {
            case WaitAction:
                return ExecResult.Nothing;
            case ChangeBait cb:
                return ChangeBait(cb.BaitId, now);
            case Cast:
                return Gate("cast", now, () => UseAction(FishingIds.Cast, now, "Cast", cast: true, moochFish: 0));
            case Mooch:
                return Gate("mooch", now, () => UseMooch(now));
            case UseFishingAction ua:
                return Gate($"action{ua.ActionId}", now, () => UseAction(ua.ActionId, now, FishingIds.AbilityName(ua.ActionId), cast: false, moochFish: 0));
            case UseItem ui:
                return Gate($"item{ui.ItemId}", now, () => UseItem(ui.ItemId, now));
            case ReelIn:
                return Gate("rest", now, () => UseAction(FishingIds.Rest, now, "Rest (reel in)", cast: false, moochFish: 0));
            default:
                return ExecResult.Nothing;
        }
    }

    /// <summary>Carries out the strategy's answer to a bite.</summary>
    public ExecResult Execute(HookDecision decision, DateTime now)
    {
        var (id, name) = decision.Kind switch
        {
            HookKind.DoubleHook => (FishingIds.DoubleHook, "Double Hook"),
            HookKind.TripleHook => (FishingIds.TripleHook, "Triple Hook"),
            HookKind.PrecisionHookset => (FishingIds.PrecisionHookset, "Precision Hookset"),
            HookKind.PowerfulHookset => (FishingIds.PowerfulHookset, "Powerful Hookset"),
            HookKind.LetGo => (FishingIds.Rest, "Rest (let go)"),
            _ => (FishingIds.Hook, "Hook"),
        };
        return Gate($"hook{id}", now, () => UseAction(id, now, name, cast: false, moochFish: 0));
    }

    /// <summary>Wipes the throttle (after something outside the executor changed the situation).</summary>
    public void Reset()
    {
        lastKey = null;
        lastCommandAt = DateTime.MinValue;
        CastAt = null;
        LineInWaterAt = null;
    }

    private ExecResult Gate(string key, DateTime now, Func<ExecResult> run)
    {
        if (!CanAct()) return ExecResult.Blocked;
        if (now - lastCommandAt < MinGap) return ExecResult.Throttled;
        var state = State ?? FishingState.None;
        var bait = CurrentBait();
        if (key == lastKey && state == lastKeyState && bait == lastKeyBait && now - lastKeyAt < RepeatAfter)
            return ExecResult.Throttled;
        var result = run();
        if (result == ExecResult.Issued || result == ExecResult.Failed)
        {
            lastCommandAt = now;
            lastKey = key;
            lastKeyAt = now;
            lastKeyState = state;
            lastKeyBait = bait;
        }
        return result;
    }

    private ExecResult ChangeBait(uint baitId, DateTime now)
    {
        if (CurrentBait() == baitId) return ExecResult.Nothing;
        // The line is going out (the game still reads "ready" for a moment after the cast): a change now would swap
        // the bait under the cast. The next choice comes when the line is back (a cast that never left: after 4 s).
        // 22:00 voyage of 2026-12-14: a missing-fish long shot fell under its 10% 0.3 s after its cast.
        if (CastAt is { } at && now - at < OwnCastWindow) return ExecResult.Throttled;
        return Gate($"bait{baitId}", now, () =>
        {
            LastCommand = $"Change bait to {baitId}";
            if (!GameMain.ExecuteCommand(701, 4, (int)baitId, 0, 0))
            {
                log.Warning("The game refused the bait change to {Bait}", baitId);
                return ExecResult.Failed;
            }
            DebugLog.Write("Changed bait to {Bait}", baitId);
            return ExecResult.Issued;
        });
    }

    private ExecResult UseAction(uint actionId, DateTime now, string name, bool cast, uint moochFish)
    {
        var manager = ActionManager.Instance();
        if (manager == null) return ExecResult.Failed;
        if (manager->GetActionStatus(ActionType.Action, actionId) != 0) return ExecResult.Unavailable;
        // Note the bait before the call: it is what the cast will use (a mooch uses the fish).
        var bait = CurrentBait();
        if (!manager->UseAction(ActionType.Action, actionId)) return ExecResult.Failed;
        LastCommand = name;
        if (cast)
        {
            CastAt = LastCastAt = now;
            lastOwnCastAt = now;
            LineInWaterAt = null;
            CastBaitOrMoochFish = moochFish != 0 ? moochFish : bait;
            CastInSpectral = ocean.Spectral;
            hooks.ClearTug();
        }
        DebugLog.Write("Used {Action}", name);
        return ExecResult.Issued;
    }

    /// <summary>The game's status code for an action right now (0: it can be used), for the log when one is refused.</summary>
    public uint ActionStatus(uint actionId)
    {
        var manager = ActionManager.Instance();
        return manager == null ? uint.MaxValue : manager->GetActionStatus(ActionType.Action, actionId);
    }

    /// <summary>Why the last mooch couldn't be made: the game's status codes for Mooch and Mooch II and the handler's flags.</summary>
    public string LastMoochRefusal { get; private set; } = "";

    /// <summary>
    /// Mooches the last catch with whichever of Mooch and Mooch II the game allows right now. Mooch comes first: it has
    /// no recast, while Mooch II's long one is better kept for when Mooch can't be used. The handler's mooch flags don't
    /// say which of the two will work (Mooch was refused for a whole opportunity once while its flag was set), so the
    /// game's own action status decides.
    /// </summary>
    private ExecResult UseMooch(DateTime now)
    {
        var manager = ActionManager.Instance();
        if (manager == null) return ExecResult.Failed;
        var mooch = manager->GetActionStatus(ActionType.Action, FishingIds.Mooch);
        if (mooch == 0) return UseAction(FishingIds.Mooch, now, "Mooch", cast: true, moochFish: lastCaughtItem);
        var mooch2 = manager->GetActionStatus(ActionType.Action, FishingIds.MoochII);
        if (mooch2 == 0)
        {
            DebugLog.Write("Mooch refused (status {Status}); using Mooch II", mooch);
            return UseAction(FishingIds.MoochII, now, "Mooch II", cast: true, moochFish: lastCaughtItem);
        }
        var h = FishingStateReader.Handler();
        LastMoochRefusal = h == null
            ? $"Mooch status {mooch}, Mooch II status {mooch2}, no fishing handler"
            : $"Mooch status {mooch}, Mooch II status {mooch2}, flags {h->CanMoochPreviousCatch}/{h->CanMooch2PreviousCatch}";
        return ExecResult.Unavailable;
    }

    private ExecResult UseItem(uint itemId, DateTime now)
    {
        var manager = ActionManager.Instance();
        if (manager == null) return ExecResult.Failed;
        if (manager->GetActionStatus(ActionType.Item, itemId) != 0) return ExecResult.Unavailable;
        // The game answers no to a cordial it then uses anyway (5 Hi-Cordials went on 2026-12-14, each "refused"):
        // the runner checks the cordial count instead of trusting the answer (see VoyageRunner.CheckCordial).
        var answer = manager->UseAction(ActionType.Item, itemId, 0xE0000000uL, 65535);
        LastCommand = $"Item {itemId}";
        DebugLog.Write("Used item {Item} (the game's answer: {Answer})", itemId, answer ? "yes" : "no");
        return ExecResult.Issued;
    }

    private static uint CurrentBait()
    {
        var player = GamePlayerState.Instance();
        return player == null ? 0 : player->FishingBait;
    }
}
