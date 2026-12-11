using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using OceanFisher.Core.Game;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Changes gearset: either to a Fisher gearset (<see cref="ToFisher"/>; the gearset worn before is kept in
/// <see cref="PreviousIndex"/> for restoring) or back to a given gearset index (<see cref="Restore"/>). Waits for
/// the character to be free, equips, and checks that it took, trying a few times.
/// </summary>
public sealed unsafe class GearsetRun : IStepRun
{
    public const uint FisherJobId = 18;
    private const int MaxTries = 3;
    private static readonly TimeSpan WaitFree = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckAfter = TimeSpan.FromSeconds(3);

    private readonly PlayerReadiness readiness;
    private readonly bool toFisher;
    private readonly int wantedIndex;
    private readonly Action<LogLevel, string> log;
    private DateTime startedAt;
    private DateTime nextAction;
    private DateTime? equippedAt;
    private int tries;
    private int index = -1;
    private bool failed;
    private bool done;

    private GearsetRun(PlayerReadiness readiness, bool toFisher, int wantedIndex, Action<LogLevel, string> log)
    {
        this.readiness = readiness;
        this.toFisher = toFisher;
        this.wantedIndex = wantedIndex;
        this.log = log;
    }

    /// <summary>Switch to a Fisher gearset (the preferred index if it is one, else the best Fisher gearset).</summary>
    public static GearsetRun ToFisher(PlayerReadiness readiness, Action<LogLevel, string> log, int preferredIndex = -1)
        => new(readiness, true, preferredIndex, log);

    /// <summary>Switch back to the gearset at this index (does nothing when it is -1, missing, or already worn).</summary>
    public static GearsetRun Restore(PlayerReadiness readiness, Action<LogLevel, string> log, int index)
        => new(readiness, false, index, log);

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>The gearset worn when the run started (-1 when none); restore it with <see cref="Restore"/>.</summary>
    public int PreviousIndex { get; private set; } = -1;

    /// <summary>The gearset index in use now, or -1.</summary>
    public static int CurrentIndex
    {
        get
        {
            var module = RaptureGearsetModule.Instance();
            return module == null ? -1 : module->CurrentGearsetIndex;
        }
    }

    public static bool IsFisher
    {
        get
        {
            var player = GamePlayerState.Instance();
            return player != null && player->CurrentClassJobId == FisherJobId;
        }
    }

    /// <summary>The Fisher gearset to wear: the preferred one if it is, else the one with the highest item level.</summary>
    public static int FindFisherGearset(int preferred = -1)
    {
        var module = RaptureGearsetModule.Instance();
        if (module == null) return -1;
        bool IsFisherSet(int i)
        {
            if (i < 0 || i >= module->Entries.Length) return false;
            var entry = module->GetGearset(i);
            return entry != null && entry->Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists) && entry->ClassJob == FisherJobId;
        }
        if (IsFisherSet(preferred)) return preferred;
        var best = -1;
        short bestLevel = -1;
        for (var i = 0; i < module->Entries.Length; i++)
        {
            if (!IsFisherSet(i)) continue;
            var level = module->GetGearset(i)->ItemLevel;
            if (level > bestLevel)
            {
                best = i;
                bestLevel = level;
            }
        }
        return best;
    }

    public void Start(DateTime now)
    {
        failed = done = false;
        Message = null;
        startedAt = now;
        nextAction = DateTime.MinValue;
        equippedAt = null;
        tries = 0;
        PreviousIndex = CurrentIndex;

        if (toFisher)
        {
            if (IsFisher)
            {
                done = true;
                Message = "Already a Fisher.";
                return;
            }
            index = FindFisherGearset(wantedIndex);
            if (index < 0)
            {
                Message = "No Fisher gearset found: make a gearset for Fisher first.";
                failed = true;
                return;
            }
        }
        else
        {
            index = wantedIndex;
            var module = RaptureGearsetModule.Instance();
            if (index < 0 || module == null || !module->IsValidGearset(index))
            {
                done = true;
                Message = "No gearset to go back to.";
                return;
            }
            if (CurrentIndex == index)
            {
                done = true;
                Message = "Already wearing that gearset.";
                return;
            }
        }
        Status = toFisher ? "Switching to the Fisher gearset" : "Restoring the gearset";
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        readiness.Track(now);

        if (equippedAt is { } at)
        {
            if (Worn())
            {
                done = true;
                Message = toFisher ? $"Wearing Fisher gearset {index + 1}." : $"Restored gearset {index + 1}.";
                return StepOutcome.Done;
            }
            if (now - at < CheckAfter) return StepOutcome.Running;
            if (tries >= MaxTries) return Fail($"The game wouldn't switch to gearset {index + 1}.");
            equippedAt = null;
        }
        if (now < nextAction) return StepOutcome.Running;

        var blocker = readiness.Blocker(now);
        if (blocker != null)
        {
            Status = $"Before changing gear: {blocker}";
            if (now - startedAt > WaitFree) return Fail($"Couldn't change gearset ({blocker}).");
            return StepOutcome.Running;
        }

        var module = RaptureGearsetModule.Instance();
        if (module == null) return Fail("The gearset module isn't available.");
        tries++;
        var result = module->EquipGearset(index);
        DebugLog.Write("EquipGearset({Index}) = {Result}", index, result);
        equippedAt = now;
        nextAction = now + CheckAfter;
        return StepOutcome.Running;
    }

    public void Pause() { }

    public void Resume(DateTime now) => Start(now);

    public void Stop() { }

    private bool Worn() => toFisher ? IsFisher && CurrentIndex == index : CurrentIndex == index;

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        return StepOutcome.Failed;
    }
}
