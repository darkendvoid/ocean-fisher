using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OceanFisher.Core.Game;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Desynthesizes the ocean fish in the bags (Inventory 1-4) one at a time: only fish of the ocean spots, never
/// legendary (5 stars) ones or anything on the keep list, and only items that yield something (Item.Desynth above
/// zero). Skips with a message when desynthesis isn't unlocked (Culinarian). Each item: the Salvage agent, the
/// SalvageDialog (Desynthesize), the SalvageResult (closed), until the game is free again.
/// </summary>
public sealed unsafe class DesynthRun : IStepRun
{
    private const uint CulinarianJobId = 15;
    private const int MaxItems = 600;
    private static readonly TimeSpan StageTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan IdleWait = TimeSpan.FromSeconds(60);
    /// <summary>Tries of one kind before it is left: a desynthesis the player interrupts (by moving, say) is tried again.</summary>
    private const int MaxTries = 3;

    private enum Phase { WaitFree, Pick, WaitDialog, WaitResult, WaitClear }

    private readonly GameUi ui;
    private readonly ICondition condition;
    private readonly LuminaGameData gameData;
    private readonly IReadOnlySet<uint> keep;
    private readonly Action<LogLevel, string> log;
    private readonly HashSet<uint> skipped = new();
    private readonly Dictionary<uint, int> counts = new();
    private readonly Dictionary<uint, int> failedTries = new();

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private uint current;
    private int total;
    private bool failed;
    private bool done;

    /// <param name="keep">Item ids never to desynthesize (legendary fish are always kept).</param>
    public DesynthRun(GameUi ui, ICondition condition, LuminaGameData gameData, IReadOnlySet<uint>? keep, Action<LogLevel, string> log)
    {
        this.ui = ui;
        this.condition = condition;
        this.gameData = gameData;
        this.keep = keep ?? new HashSet<uint>();
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>Whether the character can desynthesize at all (the Culinarian desynthesis level is above zero).</summary>
    public static bool Unlocked
    {
        get
        {
            var player = GamePlayerState.Instance();
            return player != null && player->GetDesynthesisLevel(CulinarianJobId) > 0;
        }
    }

    public void Start(DateTime now)
    {
        failed = done = false;
        Message = null;
        total = 0;
        current = 0;
        skipped.Clear();
        counts.Clear();
        failedTries.Clear();
        if (!Unlocked)
        {
            done = true;
            Message = "Desynthesis isn't unlocked yet (it comes with Culinarian), so the fish stay in the bags.";
            skippedUnlock = true;
            return;
        }
        skippedUnlock = false;
        bagsFull = false;
        Status = "Desynthesizing fish";
        Enter(Phase.WaitFree, now);
    }

    private bool skippedUnlock;
    private bool bagsFull;

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return skippedUnlock || bagsFull || skipped.Count > 0 ? StepOutcome.DoneWithWarning : StepOutcome.Done;
        if (now < nextAction) return StepOutcome.Running;

        switch (phase)
        {
            case Phase.WaitFree:
            {
                var blocker = Blocker();
                if (blocker == null)
                {
                    Enter(Phase.Pick, now);
                    return StepOutcome.Running;
                }
                Status = $"Waiting to desynthesize: {blocker}";
                if (now - phaseSince > IdleWait) return Fail($"Couldn't start desynthesis ({blocker}).");
                return StepOutcome.Running;
            }

            case Phase.Pick:
            {
                if (total >= MaxItems) return Finish("Stopped after a lot of items (safety limit).");
                if (condition[ConditionFlag.Occupied39] || ui.IsVisible("SalvageResult") || ui.IsVisible("SalvageDialog"))
                {
                    if (now - phaseSince > StageTimeout) return Fail("The desynthesis windows didn't clear.");
                    return StepOutcome.Running;
                }
                var item = NextItem();
                if (item == null) return Finish(null);
                // A desynthesis can yield several items: with no free slot they'd be lost or the game refuses.
                var inv = InventoryManager.Instance();
                if (inv != null && inv->GetEmptySlotsInBag() == 0)
                {
                    bagsFull = true;
                    var text = "The bags are full: stopped desynthesizing (make room and run it again).";
                    log(LogLevel.Warning, text);
                    return Finish(text);
                }
                current = item.Value;
                var name = gameData.ItemName(current);
                Status = $"Desynthesizing {name} ({total + 1})";
                if (!Salvage(current))
                {
                    skipped.Add(current);
                    log(LogLevel.Warning, $"Couldn't start desynthesizing {name}; leaving it.");
                    return StepOutcome.Running;
                }
                Enter(Phase.WaitDialog, now);
                return StepOutcome.Running;
            }

            case Phase.WaitDialog:
            {
                var dialog = ui.Ready("SalvageDialog");
                if (dialog != null)
                {
                    // Desynthesize: [int 0, bool false], without a state update (as the game's own button does).
                    var values = stackalloc AtkValue[2];
                    values[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
                    values[1] = new AtkValue { Type = AtkValueType.Bool, Byte = 0 };
                    dialog->FireCallback(2, values, false);
                    Enter(Phase.WaitResult, now);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > DialogTimeout) return Skip(now, "the desynthesis window didn't open");
                return StepOutcome.Running;
            }

            case Phase.WaitResult:
            {
                var result = ui.Ready("SalvageResult");
                if (result != null)
                {
                    result->Close(true);
                    total++;
                    counts[current] = counts.GetValueOrDefault(current) + 1;
                    failedTries.Remove(current);
                    Enter(Phase.WaitClear, now);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > StageTimeout) return Skip(now, "no result came");
                return StepOutcome.Running;
            }

            default: // WaitClear
            {
                if (ui.Visible("SalvageResult") is var r && r != null) r->Close(true);
                if (!ui.IsVisible("SalvageResult") && !condition[ConditionFlag.Occupied39])
                {
                    Enter(Phase.Pick, now);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > StageTimeout) return Fail("The game stayed busy after a desynthesis.");
                return StepOutcome.Running;
            }
        }
    }

    public void Pause() { }

    public void Resume(DateTime now) => Enter(Phase.WaitFree, now);

    public void Stop()
    {
        var dialog = ui.Visible("SalvageDialog");
        if (dialog != null) dialog->Close(true);
        var result = ui.Visible("SalvageResult");
        if (result != null) result->Close(true);
    }

    private string? Blocker()
    {
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return "changing areas";
        if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95]) return "still in the duty";
        if (condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]) return "in a cutscene";
        if (condition[ConditionFlag.InCombat]) return "in combat";
        if (condition[ConditionFlag.Occupied39]) return "busy";
        return null;
    }

    private bool Candidate(uint itemId)
        => gameData.FishOf(itemId) is { } fish && !fish.Legendary && fish.Desynth > 0 && !fish.Untradable && !keep.Contains(itemId) && !skipped.Contains(itemId);

    /// <summary>The item id of the first desynthesizable fish in the bags, or null.</summary>
    private uint? NextItem()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null) return null;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inventory->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId != 0 && slot->Quantity > 0 && Candidate(slot->ItemId)) return slot->ItemId;
            }
        }
        return null;
    }

    private bool Salvage(uint itemId)
    {
        var agent = AgentSalvage.Instance();
        var inventory = InventoryManager.Instance();
        if (agent == null || inventory == null) return false;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inventory->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->ItemId != itemId || slot->Quantity <= 0) continue;
                agent->SalvageItem(slot);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A desynthesis of <see cref="current"/> that didn't go through: tried again, up to <see cref="MaxTries"/> times in a
    /// row, before the kind is left in the bags. 12:00 voyage of 2026-12-15: the player moved during a desynthesis, and
    /// one interrupted try left every Spectral Megalodon undone.
    /// </summary>
    private StepOutcome Skip(DateTime now, string why)
    {
        var tries = failedTries[current] = failedTries.GetValueOrDefault(current) + 1;
        if (tries < MaxTries)
            log(LogLevel.Info, $"{gameData.ItemName(current)}: {why} (try {tries} of {MaxTries}); trying it again.");
        else
        {
            log(LogLevel.Warning, $"Skipping {gameData.ItemName(current)}: {why} ({MaxTries} tries).");
            skipped.Add(current);
        }
        var dialog = ui.Visible("SalvageDialog");
        if (dialog != null) dialog->Close(true);
        Enter(Phase.WaitClear, now);
        return StepOutcome.Running;
    }

    private StepOutcome Finish(string? note)
    {
        done = true;
        var kinds = counts.Count;
        Message = total == 0
            ? "No fish to desynthesize."
            : $"Desynthesized {total} fish ({kinds} kinds){(skipped.Count > 0 ? $", {skipped.Count} kinds skipped" : "")}.";
        if (note != null) Message += " " + note;
        return skipped.Count > 0 || bagsFull ? StepOutcome.DoneWithWarning : StepOutcome.Done;
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        Stop();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = now + TimeSpan.FromMilliseconds(next == Phase.Pick ? 150 : 0);
    }
}
