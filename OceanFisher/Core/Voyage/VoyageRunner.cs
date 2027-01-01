using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;
using OceanFisher.Core.Runs;
using OceanFisher.Integrations;
using PureIds = OceanFisher.Core.Pure.FishingIds;

namespace OceanFisher.Core.Voyages;

/// <summary>Where a voyage is, from the first hand-off to the hand-back.</summary>
public enum VoyagePhase
{
    Idle,
    HandOff,
    Gearset,
    TravelToDock,
    Repair,
    BuyBait,
    WalkToDryskthota,
    WaitForBoarding,
    Register,
    WaitForPop,
    Aboard,
    PositionOnDeck,
    WaitForZone,
    SellFish,
    FishZone,
    Results,
    WaitAshore,
    SellAshore,
    Desynth,
    RestoreGearset,
    HandBack,
    Aborting,
}

/// <summary>What one voyage has earned so far, for the Status tab and the summary line.</summary>
public sealed class VoyageStats
{
    public string Route { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public int Points { get; set; }
    public int Catches { get; set; }
    public int BlueFish { get; set; }
    public int MissionsDone { get; set; }
    public int MissionsTotal { get; set; }
    public long Exp { get; set; }
    public List<string> BlueFishNames { get; } = new();

    public string Summary()
    {
        var parts = new List<string> { $"{Points:N0} points", $"{Catches} fish" + (BlueFish > 0 ? $" ({BlueFish} blue)" : "") };
        if (MissionsTotal > 0) parts.Add($"missions {MissionsDone}/{MissionsTotal}");
        if (Exp > 0) parts.Add($"{Exp:N0} exp");
        return $"{Route}: {string.Join(", ", parts)}";
    }
}

/// <summary>
/// Runs one voyage end to end as a tick-driven state machine (DESIGN section 7): hand-off (pause Automator), the
/// Fisher gearset, travel to Limsa, bait, Dryskthota, the duty pop, then on deck the three stops with the
/// strategy, the results window, desynthesis, the gearset back, and the hand-back. Any failure ends in
/// <see cref="Abort"/>, which stops moving, closes the NPC windows and gives everything back. Game thread only.
/// </summary>
public sealed unsafe class VoyageRunner : IDisposable
{
    private const uint LimsaTerritory = 129;
    private const uint MerchantId = 1005422;
    private const uint SyneyhilId = 1003254;
    private static readonly Vector3 SyneyhilPosition = new(-246.6f, 16.2f, 37.1f);
    /// <summary>The hand-off may wait for the character to be free until this long before boarding closes (travel and walking need it).</summary>
    private const long TripSeconds = 150;
    private static readonly TimeSpan HandOffLimit = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan AbortAshoreLimit = TimeSpan.FromMinutes(45);
    private const int MaxDeckErrors = 10;
    private const int MaxRepositions = 3;
    private static readonly TimeSpan FishTick = TimeSpan.FromMilliseconds(100);

    private enum Mode { Full, OnDeck }

    private readonly Configuration config;
    private readonly ActivityLog activity;
    private readonly IPluginLog log;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly AutomatorClient automator;
    private readonly AutoHookClient autoHook;
    private readonly GameUi ui;
    private readonly NpcScreens screens;
    private readonly PlayerReadiness readiness;
    private readonly LuminaGameData gameData;
    private readonly FishDatabase fishData;
    private readonly OceanState ocean;
    private readonly FishingHooks hooks;
    private readonly FishingStateReader reader;
    private readonly FishingExecutor executor;
    private readonly FishLearner learner;
    private readonly Func<StrategySettings> settingsFactory;
    private readonly Func<string, bool> pluginLoaded;
    private readonly Action<string> chat;
    private readonly GameWindows windows;
    private readonly AutomatorStatus automatorStatus;
    private readonly IChatGui chatGui;
    private readonly LostFish lostFish = new();
    /// <summary>The latest hook we used, for the line logged when the fish is lost all the same.</summary>
    private (HookKind Kind, DateTime At, bool PrizeCatch)? lastHook;

    private VoyagePhase phase = VoyagePhase.Idle;
    private Mode mode;
    private DateTime phaseSince;
    private DateTime nextFishTick;
    private DateTime nextPlanAt;
    private IStepRun? run;
    private readonly Queue<(IStepRun Run, string Label)> buyQueue = new();
    private IFishingStrategy strategy = new StrategyEngine(new NullFishData());
    private readonly AutomatorHold automatorHold = new();
    private bool watchAutomator;
    private bool repause;
    private bool handOffPauseFailed;
    private DateTime nextAutomatorPoll;
    private int errorStreak;
    private bool abortByUser;
    private bool abortSkipAshore;
    private DateTime? castBlockedSince;
    private int repositions;
    // Making room in the bags aboard (see MaybeSell).
    private int saleCheckedZone = -1;
    private int fullBagsZone = -1;
    private int zoneEndedFor = -1;
    private bool fromMerchant;
    private DateTime nextBagCheck;
    private IReadOnlyList<BagStack> pendingSale = Array.Empty<BagStack>();
    private int ashoreSales;
    private bool positionedWarned;
    private string strategyKey = "";
    private readonly Dictionary<uint, int> individualCounts = new();
    private int spectralCatches;
    private bool caught4Star, caught5Star;
    private bool handOffStarted;
    private bool turnedOffAutoHook;
    private bool switchedGearset;
    private int previousGearset = -1;
    private int zoneAtEntry = -1;
    private uint? lastWeatherLogged;
    private int missionsLoggedZone = -1;
    private int outlookLoggedZone = -1;
    /// <summary>The intuition now up has been reported (see <see cref="TrackIntuition"/>).</summary>
    private bool intuitionReported;
    // The goal the fishing plays for: the chosen one, but the Missing goal at a stop with nothing missing falls back on
    // points (experience below the level cap). Re-checked every few seconds, since a catch can take the last one.
    private Goal fishingGoal;
    private DateTime nextGoalCheck;

    /// <summary>Fisher's level (0 when unknown): below the cap, the Missing goal falls back on experience, not points.</summary>
    public Func<int> FisherLevel { get; set; } = () => 0;
    private DateTime? fishingSeen;
    private bool resultsClosed;
    private DateTime? resultsSeenAt;
    private DateTime? moochBlockedSince;
    private static readonly TimeSpan MoochGrace = TimeSpan.FromSeconds(1.5);
    private (uint Id, DateTime Since)? actionBlocked;

    // The game's UseAction call can say no for an ability it then performs anyway (Thaliak's Favor, Surface Slap):
    // what it did is read back from the character (Angler's Art stacks spent, the ability's status) instead.
    private (uint Id, string Name, DateTime At, int Stacks, int Gp)? unconfirmed;
    private static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(3);
    // A cordial sent to the game: the call's answer can't be trusted, the cordial count can (HQ ones are counted with the NQ id).
    private (uint Id, DateTime At, int Count, int Gp)? cordialSent;
    // A cordial the count shows was used: logged once the GP it gave shows too (the count drops a moment before the GP).
    private (int Before, int After, int Gp, DateTime At)? cordialUsed;
    // More than the GP that comes back on its own meanwhile (04:00 voyage of 2026-12-17 logged "GP 246 -> 254").
    private const int CordialGpSeen = 100;

    private static string AbilityName(uint id) => Core.Game.FishingIds.AbilityName(id);

    private static int CordialCount(FishingSnapshot snap, uint id) =>
        snap.Inventory.TryGetValue(Core.Pure.FishingIds.Norm(id), out var n) ? n : 0;

    private void CheckCordial(FishingSnapshot snap, DateTime now)
    {
        if (cordialUsed is { } used && (snap.Gp >= used.Gp + CordialGpSeen || now - used.At > ConfirmWindow))
        {
            DebugLog.Write("Used a cordial ({Before} -> {After} left, GP {GpBefore} -> {GpAfter})", used.Before, used.After, used.Gp, snap.Gp);
            cordialUsed = null;
        }
        if (cordialSent is not { } c) return;
        var count = CordialCount(snap, c.Id);
        if (count < c.Count)
        {
            cordialUsed = (c.Count, count, c.Gp, now);
            cordialSent = null;
        }
        else if (now - c.At > ConfirmWindow)
        {
            DebugLog.Write("The cordial ({Item}) did not take effect ({Count} left, GP {Before} -> {After}); going on without it until the next catch",
                c.Id, count, c.Gp, snap.Gp);
            reader.ActionRefused(c.Id);
            cordialSent = null;
        }
    }

    private void CheckUnconfirmed(FishingSnapshot snap, DateTime now)
    {
        CheckCordial(snap, now);
        if (unconfirmed is not { } u) return;
        var stacks = u.Id is Core.Game.FishingIds.ThaliaksFavor or Core.Game.FishingIds.MakeshiftBait;
        var took = u.Id switch
        {
            Core.Game.FishingIds.ThaliaksFavor => snap.AnglersArtStacks < u.Stacks,
            Core.Game.FishingIds.MakeshiftBait => snap.MakeshiftBaitActive || snap.AnglersArtStacks <= u.Stacks - 5,
            // The GP spent shows it too: Identical Cast went off on 2026-12-12 with no status seen (1032 -> 690 GP).
            Core.Game.FishingIds.SurfaceSlap => snap.SurfaceSlapActive || snap.Gp <= u.Gp - 150,
            Core.Game.FishingIds.IdenticalCast => snap.IdenticalCastActive || snap.Gp <= u.Gp - 300,
            Core.Game.FishingIds.Chum => snap.ChumActive || snap.Gp <= u.Gp - 80,
            Core.Game.FishingIds.PrizeCatch => snap.PrizeCatchActive || snap.Gp <= u.Gp - 160,
            _ => false,
        };
        if (took)
        {
            if (stacks)
                DebugLog.Write("Used {Name} (Angler's Art {Before} -> {After}, GP {Gp}/{MaxGp})", u.Name, u.Stacks, snap.AnglersArtStacks, snap.Gp, snap.MaxGp);
            else
            {
                DebugLog.Write("Used {Name} (GP {Before} -> {After})", u.Name, u.Gp, snap.Gp);
                // Neither can be used twice on one catch: stop asking for it, so the next cast goes out at once.
                // (Chum and Prize Catch show their status, which keeps them from being asked for again.)
                if (u.Id is Core.Game.FishingIds.SurfaceSlap or Core.Game.FishingIds.IdenticalCast) reader.ActionRefused(u.Id);
            }
            unconfirmed = null;
        }
        else if (now - u.At > ConfirmWindow)
        {
            DebugLog.Write("{Name} did not take effect (game status {Status}, GP {Gp}, Identical Cast flag {Ic}, Surface Slap flag {Slap}); " +
                           "going on without it until the next catch",
                u.Name, executor.ActionStatus(u.Id), snap.Gp, snap.CanIdenticalCast, snap.CanSurfaceSlap);
            // Asked for again it would be refused again, and the cast would wait on it for good.
            reader.ActionRefused(u.Id);
            unconfirmed = null;
        }
    }
    private (int Score, int Total, long Exp)? resultsRead;
    private DateTime lastClose;
    private DateTime? ashoreSince;
    private int abortStage;
    private bool abortWasAboard;
    private int lastZoneLogged = -1;
    private readonly AutoRetainerIpc autoRetainer;
    private readonly AutoRetainerWait autoRetainerWait = new();

    public VoyageRunner(Configuration config, ActivityLog activity, IPluginLog log, ICondition condition, IClientState clientState,
        IObjectTable objects, IDataManager data, LifestreamIpc lifestream, NavigationIpc navigation, AutomatorClient automator,
        AutoHookClient autoHook, GameUi ui, NpcScreens screens, PlayerReadiness readiness, LuminaGameData gameData,
        FishDatabase fishData, OceanState ocean, FishingHooks hooks, FishingStateReader reader, FishingExecutor executor,
        FishLearner learner, Func<StrategySettings> settingsFactory, Func<string, bool> pluginLoaded, Action<string> chat,
        GameWindows windows, AutomatorStatus automatorStatus, AutoRetainerIpc autoRetainer, IChatGui chatGui)
    {
        this.chatGui = chatGui;
        this.windows = windows;
        this.autoRetainer = autoRetainer;
        this.automatorStatus = automatorStatus;
        this.config = config;
        this.activity = activity;
        this.log = log;
        this.condition = condition;
        this.clientState = clientState;
        this.objects = objects;
        this.data = data;
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.automator = automator;
        this.autoHook = autoHook;
        this.ui = ui;
        this.screens = screens;
        this.readiness = readiness;
        this.gameData = gameData;
        this.fishData = fishData;
        this.ocean = ocean;
        this.hooks = hooks;
        this.reader = reader;
        this.executor = executor;
        this.learner = learner;
        this.settingsFactory = settingsFactory;
        this.pluginLoaded = pluginLoaded;
        this.chat = chat;
        automator.StateChanged += OnAutomatorChanged;
        automator.PluginChanged += automatorHold.Reloaded;
        hooks.Caught += OnCaught;
        chatGui.LogMessage += OnLogMessage;
    }

    // ----------------------------------------------------------------------------------------------- state for the UI

    public VoyagePhase Phase => phase;
    public bool IsBusy => phase != VoyagePhase.Idle;

    /// <summary>
    /// Paused by the user: on the ship (boarded, at a stop) nothing is cast, hooked or walked until Resume, so the
    /// voyage can be fished by hand; stops, results and leaving the ship still go on. Ends by itself after the voyage.
    /// </summary>
    public bool Paused { get; private set; }

    /// <summary>Stopped (idle), Running or Paused, for the state colour in the windows.</summary>
    public RunState State => !IsBusy ? RunState.Stopped : Paused ? RunState.Paused : RunState.Running;

    /// <summary>Pausing is only possible aboard, between boarding and the results: before that a hold could miss the ship.</summary>
    public bool CanPause => phase is >= VoyagePhase.Aboard and <= VoyagePhase.FishZone;

    /// <summary>Pause or resume (see <see cref="Paused"/>). Returns whether it is paused now.</summary>
    public bool TogglePause()
    {
        if (Paused)
        {
            Paused = false;
            // Whatever was done by hand meanwhile: forget our own cast state and adopt the line as it is now.
            executor.Reset();
            Info("Resumed.");
        }
        else if (CanPause)
        {
            Paused = true;
            // A walk to the railing (or to the ship's merchant) stops where it is; the railing walk starts again on Resume if still needed.
            if (phase is VoyagePhase.PositionOnDeck or VoyagePhase.SellFish)
            {
                try { run?.Stop(); } catch (Exception ex) { log.Warning(ex, "Stopping a step failed"); }
                run = null;
            }
            Info("Paused: fish by hand, or Resume to carry on.");
        }
        return Paused;
    }
    public string Status { get; private set; } = "Idle";

    /// <summary>The voyage being run (null when started aboard by hand, or idle).</summary>
    public Voyage? Voyage { get; private set; }

    public bool OnDeckOnly => mode == Mode.OnDeck;
    public VoyageStats Stats { get; private set; } = new();

    /// <summary>The last voyage's figures (kept after it ends).</summary>
    public VoyageStats? LastStats { get; private set; }

    /// <summary>
    /// Start of the boarding of the slot last registered for or boarded (so auto-join doesn't go for it again). A run
    /// that ends before registering doesn't set it: that voyage can still be joined.
    /// </summary>
    public long LastAttemptedBoarding { get; private set; }

    /// <summary>True when the last run was ended by the user's Stop.</summary>
    public bool LastEndedByUser { get; private set; }

    /// <summary>The strategy's one-line plan for right now.</summary>
    public string Plan { get; private set; } = "";

    public FishingSnapshot? Snapshot { get; private set; }

    /// <summary>On the ship, from boarding to the results window.</summary>
    public bool OnDeck => phase is VoyagePhase.Aboard or VoyagePhase.PositionOnDeck or VoyagePhase.WaitForZone or VoyagePhase.SellFish
        or VoyagePhase.FishZone or VoyagePhase.Results;

    /// <summary>The phase's name for the UI and IPC.</summary>
    public string PhaseName => phase switch
    {
        VoyagePhase.HandOff => "Hand-off",
        VoyagePhase.TravelToDock => "Travel to Limsa",
        VoyagePhase.Repair => "Repairing gear",
        VoyagePhase.BuyBait => "Buying bait",
        VoyagePhase.WalkToDryskthota => "Walk to Dryskthota",
        VoyagePhase.WaitForBoarding => "Waiting for boarding",
        VoyagePhase.WaitForPop => "Waiting for the voyage",
        VoyagePhase.PositionOnDeck => "Taking position",
        VoyagePhase.WaitForZone => "Waiting for the next stop",
        VoyagePhase.SellFish => "Selling fish to make room",
        VoyagePhase.FishZone => "Fishing",
        VoyagePhase.WaitAshore => "Waiting ashore",
        VoyagePhase.SellAshore => "Selling fish to make room for desynthesis",
        VoyagePhase.RestoreGearset => "Restoring gearset",
        VoyagePhase.HandBack => "Hand-back",
        _ => phase.ToString(),
    };

    /// <summary>Raised with the phase's name when the phase changes.</summary>
    public event Action<string>? StateChanged;

    // --------------------------------------------------------------------------------------------------------- start

    /// <summary>Starts a whole voyage: hand-off, travel, registration and everything after. False with a reason when it can't.</summary>
    public bool Start(Voyage voyage, out string error)
    {
        if (!CanStart(true, out error)) return false;
        mode = Mode.Full;
        Voyage = voyage;
        BeginRun(voyage.Route.Label);
        var local = DateTimeOffset.FromUnixTimeSeconds(voyage.BoardingStartUnix).ToLocalTime();
        Info($"Starting {voyage.Route.Label} ({(voyage.Route.IndigoLine ? "Indigo line" : "second line")}), boarding at {local:HH:mm}.");
        if (ocean.Aboard)
        {
            Info("Already aboard: going straight to fishing.");
            LastAttemptedBoarding = voyage.BoardingStartUnix;
            Enter(VoyagePhase.Aboard, DateTime.Now);
        }
        else Enter(VoyagePhase.HandOff, DateTime.Now);
        return true;
    }

    /// <summary>Fishes from where we are (boarded by hand): the on-deck part only, no hand-off or travel.</summary>
    public bool StartOnDeck(out string error)
    {
        if (!CanStart(false, out error)) return false;
        if (!ocean.Aboard)
        {
            error = "Not aboard an ocean fishing voyage.";
            return false;
        }
        mode = Mode.OnDeck;
        Voyage = null;
        BeginRun(ocean.Route?.Name ?? "Voyage");
        Info("Fishing the voyage you are on.");
        Enter(VoyagePhase.Aboard, DateTime.Now);
        return true;
    }

    private bool CanStart(bool full, out string error)
    {
        error = "";
        if (phase != VoyagePhase.Idle) error = "A voyage is already under way.";
        else if (objects.LocalPlayer == null) error = "The character isn't loaded.";
        else if (!hooks.Enabled) error = "The fishing hooks couldn't be set up, so fishing can't be automated (see the Dalamud log).";
        else if (full && !pluginLoaded("Lifestream")) error = "Lifestream is required (travel) and isn't loaded.";
        else if (full && !pluginLoaded(NavigationRules.PluginName))
            error = $"MappingTheRealm is required (walking) and isn't loaded. Install it from {NavigationRules.Feed}.";
        else if (full && !ocean.Aboard && IsInDuty()) error = "In a duty already.";
        else if (full && !ocean.Aboard && condition[ConditionFlag.InDutyQueue]) error = "Already in a duty queue.";
        else if (!config.PauseAutomator && automator.State == "Running")
            error = "Automator is running and \"Pause Automator\" is off: both would drive the character. Pause Automator or turn that setting on.";
        if (error.Length == 0) return true;
        return false;
    }

    private bool IsInDuty() => condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95];

    private void BeginRun(string route)
    {
        Stats = new VoyageStats { Route = route, StartedAt = DateTime.Now };
        automatorHold.Reset();
        handOffStarted = watchAutomator = turnedOffAutoHook = switchedGearset = repause = handOffPauseFailed = false;
        autoRetainerWait.Reset();
        errorStreak = 0;
        abortByUser = abortSkipAshore = positionedWarned = false;
        LastEndedByUser = false;
        Paused = false;
        castBlockedSince = null;
        repositions = 0;
        saleCheckedZone = fullBagsZone = zoneEndedFor = -1;
        fromMerchant = false;
        pendingSale = Array.Empty<BagStack>();
        ashoreSales = 0;
        individualCounts.Clear();
        lostFish.StartStop();
        lastHook = null;
        spectralCatches = 0;
        caught4Star = caught5Star = false;
        previousGearset = -1;
        run = null;
        buyQueue.Clear();
        Plan = "";
        Snapshot = null;
        zoneAtEntry = lastZoneLogged = missionsLoggedZone = outlookLoggedZone = -1;
        intuitionReported = false;
        fishingSeen = null;
        resultsClosed = false;
        ashoreSince = null;
        executor.Reset();
    }

    // ---------------------------------------------------------------------------------------------------- stop / abort

    /// <summary>Stops on the user's say-so: same clean-up as a failure, logged as a plain stop.</summary>
    public void Stop()
    {
        // A second Stop while waiting ashore for an abandoned voyage hands everything back right away.
        if (phase == VoyagePhase.Aborting) abortSkipAshore = true;
        else Abort("Stopped.", byUser: true);
    }

    /// <summary>
    /// Ends the voyage early: stops moving, closes the NPC windows, puts the gearset, AutoHook and Automator back,
    /// and tells the user why.
    /// </summary>
    public void Abort(string reason, bool byUser = false)
    {
        if (phase is VoyagePhase.Idle or VoyagePhase.Aborting) return;
        abortByUser = byUser;
        LastEndedByUser = byUser;
        abortSkipAshore = false;
        if (byUser) Info(reason);
        else
        {
            activity.Add(LogLevel.Error, $"Voyage aborted: {reason}");
            chat($"Voyage aborted: {reason}");
        }
        try { run?.Stop(); } catch (Exception ex) { log.Warning(ex, "Stopping a step failed"); }
        run = null;
        buyQueue.Clear();
        try { navigation.StopMoving(); } catch { /* best effort */ }
        try { if (phase == VoyagePhase.TravelToDock) lifestream.Abort(); } catch (Exception ex) { log.Warning(ex, "Stopping the travel failed"); }
        try { executor.Reset(); } catch (Exception ex) { log.Warning(ex, "Resetting the executor failed"); }
        try
        {
            abortWasAboard = ocean.Aboard;
            if (condition[ConditionFlag.InDutyQueue] && !abortWasAboard)
                Warn("You are still in the duty queue; leave it from the Duty Finder if you don't want the voyage.");
        }
        catch (Exception ex)
        {
            abortWasAboard = false;
            log.Warning(ex, "Reading the game state while aborting failed");
        }
        abortStage = 0;
        Enter(VoyagePhase.Aborting, DateTime.Now);
    }

    public void Dispose()
    {
        try { automator.StateChanged -= OnAutomatorChanged; } catch { /* unloading */ }
        try { automator.PluginChanged -= automatorHold.Reloaded; } catch { /* unloading */ }
        try { hooks.Caught -= OnCaught; } catch { /* unloading */ }
        try { chatGui.LogMessage -= OnLogMessage; } catch { /* unloading */ }
        if (phase == VoyagePhase.Idle) return;
        try { run?.Stop(); } catch { /* unloading */ }
        try { navigation.StopMoving(); } catch { /* unloading */ }
        try { HandBackNow(mayStart: false); } catch (Exception ex) { log.Warning(ex, "Handing back failed while unloading"); }
        phase = VoyagePhase.Idle;
        Status = "Idle";
        try { StateChanged?.Invoke(PhaseName); } catch { /* unloading */ }
    }

    // ------------------------------------------------------------------------------------------------------ the tick

    /// <summary>Call every frame.</summary>
    public void Update(DateTime now)
    {
        if (phase == VoyagePhase.Idle) return;
        try
        {
            PollAutomator(now);
            if (phase is >= VoyagePhase.Aboard and <= VoyagePhase.FishZone) TrackDeck(now);
            Step(now);
            errorStreak = 0;
        }
        catch (Exception ex)
        {
            OnTickFailed(ex, now);
        }
    }

    /// <summary>
    /// A tick threw. On the ship a transient failure is tolerated (the next tick tries again) until it has happened
    /// <see cref="MaxDeckErrors"/> times in a row; elsewhere, or then, the voyage is aborted. Never throws.
    /// </summary>
    private void OnTickFailed(Exception ex, DateTime now)
    {
        try
        {
            errorStreak++;
            if (errorStreak == 1 || errorStreak % 5 == 0) log.Error(ex, "The voyage runner failed in {Phase} (failure {Count} in a row)", phase, errorStreak);
            if (phase == VoyagePhase.Aborting)
            {
                // The clean-up itself is failing: skip what's left of it and give everything back.
                if (errorStreak >= 3) Finish(now);
                return;
            }
            var onShip = true;
            try { onShip = ocean.Aboard; } catch { /* treat as aboard: don't abandon the duty on a read failure */ }
            if (onShip && errorStreak < MaxDeckErrors) return;
            Abort($"Internal error in {phase}: {ex.Message}");
        }
        catch (Exception inner)
        {
            log.Error(inner, "Aborting the voyage after an error failed too");
            try { Finish(now); } catch { phase = VoyagePhase.Idle; }
        }
    }

    private void Step(DateTime now)
    {
        var unix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (phase)
        {
            case VoyagePhase.HandOff:
                TickHandOff(now);
                break;

            case VoyagePhase.Gearset:
                if (RunEnded(now, fatal: true)) Enter(VoyagePhase.TravelToDock, now);
                break;

            case VoyagePhase.TravelToDock:
                if (RunEnded(now, fatal: true)) Enter(VoyagePhase.Repair, now);
                break;

            case VoyagePhase.Repair:
                if (RunEnded(now, fatal: false)) Enter(VoyagePhase.BuyBait, now);
                break;

            case VoyagePhase.BuyBait:
                TickBuy(now);
                break;

            case VoyagePhase.WalkToDryskthota:
                if (RunEnded(now, fatal: true)) Enter(VoyagePhase.WaitForBoarding, now);
                break;

            case VoyagePhase.WaitForBoarding:
                if (Voyage == null) { Enter(VoyagePhase.Register, now); break; }
                if (unix >= Voyage.BoardingEndUnix - 15) { Abort("Boarding closed before we could register."); break; }
                if (unix >= Voyage.BoardingStartUnix) { Enter(VoyagePhase.Register, now); break; }
                Status = $"Waiting for boarding to open ({FormatSeconds(Voyage.BoardingStartUnix - unix)})";
                break;

            case VoyagePhase.Register:
                if (RunEnded(now, fatal: true)) Enter(VoyagePhase.WaitForPop, now);
                break;

            case VoyagePhase.WaitForPop:
                if (RunEnded(now, fatal: true)) Enter(VoyagePhase.Aboard, now);
                break;

            case VoyagePhase.Aboard:
                TickAboard(now);
                break;

            case VoyagePhase.PositionOnDeck:
                TickPosition(now);
                break;

            case VoyagePhase.WaitForZone:
                TickWaitForZone(now);
                break;

            case VoyagePhase.SellFish:
                TickSell(now);
                break;

            case VoyagePhase.FishZone:
                TickFish(now);
                break;

            case VoyagePhase.Results:
                TickResults(now);
                break;

            case VoyagePhase.WaitAshore:
                TickAshore(now);
                break;

            case VoyagePhase.SellAshore:
                if (RunEnded(now, fatal: false)) Enter(VoyagePhase.Desynth, now);
                break;

            case VoyagePhase.Desynth:
            {
                var desynth = run as DesynthRun;
                if (!RunEnded(now, fatal: false)) break;
                // It filled the bags on the way: sell a few more stacks and carry on (once).
                if (desynth?.BagsFull == true && ashoreSales < 2 && StartAshoreSale(now)) break;
                Enter(VoyagePhase.RestoreGearset, now);
                break;
            }

            case VoyagePhase.RestoreGearset:
                if (RunEnded(now, fatal: false)) Enter(VoyagePhase.HandBack, now);
                break;

            case VoyagePhase.HandBack:
                HandBackNow();
                Finish(now);
                break;

            case VoyagePhase.Aborting:
                TickAborting(now);
                break;
        }
    }

    private void Enter(VoyagePhase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        run = null;
        Status = PhaseName;
        DebugLog.Write("Voyage phase: {Phase}", next);
        RaiseStateChanged();
        switch (next)
        {
            case VoyagePhase.Gearset:
                if (!config.SwitchGearset || mode != Mode.Full) { Enter(VoyagePhase.TravelToDock, now); return; }
                var wasFisher = GearsetRun.IsFisher;
                var g = GearsetRun.ToFisher(readiness, Add);
                Begin(g, now);
                previousGearset = wasFisher ? -1 : g.PreviousIndex;
                switchedGearset = !wasFisher;
                break;

            case VoyagePhase.TravelToDock:
                Begin(new TravelRun(lifestream, navigation, readiness, clientState, condition, objects, data, TravelTarget.LimsaDock, Add), now);
                break;

            case VoyagePhase.Repair:
                if (DesynthRun.FreeBagSlots() is var free and >= 0 and < LowBagSlots)
                    Warn($"Only {free} bag slots are free: a voyage's fish take about 30 to 40, and desynthesis needs room for what it gives. Make room before the voyage ends.");
                if (!config.RepairGear) { Enter(VoyagePhase.BuyBait, now); return; }
                Begin(new RepairRun(RepairPlanner.DefaultThreshold, MerchantId, "the bait merchant", RegisterRun.DryskthotaPosition,
                    ui, screens, navigation, objects, data, Add), now);
                break;

            case VoyagePhase.BuyBait:
                BuildBuyQueue();
                if (buyQueue.Count == 0) { Enter(VoyagePhase.WalkToDryskthota, now); return; }
                StartNextBuy(now);
                break;

            case VoyagePhase.WalkToDryskthota:
                Begin(new WalkToRun(navigation, objects, clientState, RegisterRun.DryskthotaPosition, 5f, "Dryskthota", LimsaTerritory), now);
                break;

            case VoyagePhase.Register:
                if (Voyage != null) LastAttemptedBoarding = Voyage.BoardingStartUnix;
                var hints = new List<string>();
                if (Voyage != null) hints.Add(Voyage.Route.Name);
                Begin(new RegisterRun(Voyage?.Route.IndigoLine ?? true, hints, Voyage?.BoardingEndUnix ?? 0, navigation, objects, screens, condition), now);
                break;

            case VoyagePhase.WaitForPop:
                Begin(new AcceptDutyRun(ui, condition, () => ocean.Aboard, TimeSpan.FromMinutes(20)), now);
                break;

            case VoyagePhase.PositionOnDeck:
                // Whenever we're not at the railing (any stop, and a voyage joined mid-way too): casting needs it.
                if (AtRail()) { Enter(VoyagePhase.WaitForZone, now); return; }
                if (!pluginLoaded(NavigationRules.PluginName))
                {
                    Warn($"MappingTheRealm isn't loaded (install it from {NavigationRules.Feed}), so I can't walk to the railing; fishing from where I stand (casting may not work).");
                    Enter(VoyagePhase.WaitForZone, now);
                    return;
                }
                // The walk itself starts from TickPosition once the deck is open (see there).
                positionTries = 0;
                nextPositionAt = now;
                Status = "Waiting to walk to the railing";
                break;

            case VoyagePhase.WaitForZone:
                fromMerchant = false;
                break;

            case VoyagePhase.SellFish:
                Begin(new FishSaleRun(pendingSale, FishSaleRun.Ship, condition, navigation, objects, screens, data, gameData.ItemName, Add), now);
                pendingSale = Array.Empty<BagStack>();
                break;

            case VoyagePhase.FishZone:
                strategyKey = config.StrategyKey();
                strategy = new StrategyEngine(fishData, settingsFactory());
                castBlockedSince = null;
                zoneAtEntry = ocean.Zone;
                lastWeatherLogged = null;
                nextFishTick = DateTime.MinValue;
                fishingGoal = config.Goal;
                nextGoalCheck = DateTime.MinValue;
                if (lastZoneLogged != zoneAtEntry)
                {
                    lastZoneLogged = zoneAtEntry;
                    lostFish.StartStop();
                    learner.OnZoneStart(zoneAtEntry);
                    var stop = ocean.Stop;
                    if (stop != null) Info($"Stop {zoneAtEntry + 1}: {stop.Name} ({stop.Time.ToString().ToLowerInvariant()}).");
                }
                break;

            case VoyagePhase.Results:
                Paused = false;   // the fishing is over: the rest (results, ashore, desynth) carries on as usual
                resultsClosed = false;
                resultsSeenAt = null;
                resultsRead = null;
                lastClose = DateTime.MinValue;
                break;

            case VoyagePhase.WaitAshore:
                ashoreSince = null;
                Snapshot = null;
                Plan = "";
                break;

            case VoyagePhase.SellAshore:
                Begin(new FishSaleRun(pendingSale, DockMerchant, condition, navigation, objects, screens, data, gameData.ItemName, Add), now);
                pendingSale = Array.Empty<BagStack>();
                break;

            case VoyagePhase.Desynth:
                if (!config.DesynthAfterVoyage) { Enter(VoyagePhase.RestoreGearset, now); return; }
                // The desynthesis needs a free slot for each result: with the bags (nearly) full, sell some fish first.
                var freeSlots = DesynthRun.FreeBagSlots();
                if (ashoreSales == 0) DebugLog.Write("Bags: {Free} free before the desynthesis", freeSlots);
                if (ashoreSales == 0 && freeSlots is >= 0 and < BagPlanner.AshoreLow && StartAshoreSale(now)) return;
                Begin(new DesynthRun(ui, condition, gameData, new HashSet<uint>(config.KeepItemIds), Add), now);
                break;

            case VoyagePhase.RestoreGearset:
                if (!switchedGearset || !config.RestoreGearset || previousGearset < 0 || mode != Mode.Full) { Enter(VoyagePhase.HandBack, now); return; }
                Begin(GearsetRun.Restore(readiness, Add, previousGearset), now);
                break;
        }
    }

    // ---------------------------------------------------------------------------------------------------- run helpers

    private void Begin(IStepRun step, DateTime now)
    {
        run = step;
        step.Start(now);
        if (!string.IsNullOrEmpty(step.Status)) Status = step.Status;
    }

    /// <summary>Ticks the current run. True once it has ended (and, for a fatal one, ended well); false while it runs or the voyage aborted.</summary>
    private bool RunEnded(DateTime now, bool fatal)
    {
        if (run == null) return true;
        var outcome = run.Tick(now);
        if (!string.IsNullOrEmpty(run.Status)) Status = run.Status;
        if (outcome == StepOutcome.Running) return false;
        var message = run.Message;
        run = null;
        if (outcome == StepOutcome.Failed)
        {
            if (fatal)
            {
                Abort(message ?? "A step failed.");
                return false;
            }
            Warn(message ?? "A step failed; carrying on.");
            return true;
        }
        if (!string.IsNullOrEmpty(message))
        {
            if (outcome == StepOutcome.DoneWithWarning) Warn(message);
            else DebugLog.Write("{Message}", message);
        }
        return true;
    }

    private bool CutsceneOrLoading()
        => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.WatchingCutscene]
           || condition[ConditionFlag.WatchingCutscene78] || condition[ConditionFlag.OccupiedInCutSceneEvent];

    // ---------------------------------------------------------------------------------------------------- hand-off

    /// <summary>
    /// Takes Automator for the voyage (once): pauses it when it is running; when it is paused (its own hold for
    /// AutoRetainer, say) it is only watched, so it can't resume itself in the middle of a voyage.
    /// </summary>
    private void TakeAutomator()
    {
        if (handOffStarted) return;
        handOffStarted = true;
        var state = automator.State;
        if (state == null) return;
        if (config.PauseAutomator)
        {
            if (state == "Running")
            {
                var name = automator.RunName;
                if (automator.TryPause())
                {
                    automatorHold.Paused(name);
                    Info("Paused Automator for the voyage.");
                }
                else Warn("Couldn't pause Automator; going on anyway.");
            }
            // Running or Paused: whenever it runs again while we're busy, it is paused again.
            if (state is "Running" or "Paused") watchAutomator = true;
        }
        else if (state == "Running")
        {
            Warn("Automator is running and \"Pause Automator\" is off: both are driving the character.");
        }
    }

    private void TickHandOff(DateTime now)
    {
        TakeAutomator();
        // Automator 1.5.6+ reports "Pausing" while it finishes the gathering node in hand and closes its windows:
        // closing anything under it then is what left the game stuck in its gathering state. Once it says Paused, close
        // whatever is still open (an older Automator leaves that to us).
        var blocker = PauseResumedAutomator() ?? AutomatorPausing() ?? windows.CloseCraftingAndGathering(now) ??
                      AutoRetainerBlocker(now) ?? readiness.Blocker(now);
        if (blocker == null)
        {
            Enter(VoyagePhase.Gearset, now);
            return;
        }
        Status = $"Waiting for the character to be free ({blocker})";
        // Keep waiting while the boarding window still allows reaching the dock; without a schedule, a few minutes.
        var late = Voyage != null
            ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= Voyage.BoardingEndUnix - TripSeconds
            : now - phaseSince > HandOffLimit;
        if (late) Abort($"The character never became free ({blocker}).");
    }

    /// <summary>
    /// Automator running again during the hand-off (its AutoRetainer hold has ended, say) is paused at once: its
    /// StateChanged comes a framework tick later and the poll up to a second later, and the hand-off could move on
    /// meanwhile. Blocks for this tick, so <see cref="AutomatorPausing"/> covers the wind-down from the next. A refused
    /// pause doesn't block.
    /// </summary>
    private string? PauseResumedAutomator()
    {
        if (!watchAutomator || automatorHold.Holding || automator.State != "Running") return null;
        repause = false;
        if (PauseAgain()) return "Automator is pausing";
        if (!handOffPauseFailed) Warn("Couldn't pause Automator; going on anyway.");
        handOffPauseFailed = true;
        return null;
    }

    /// <summary>Automator is still coming to rest after our pause (finishing a node, closing windows), or null.</summary>
    private string? AutomatorPausing()
    {
        if (!automatorHold.Holding || automator.State != "Pausing") return null;
        var status = automatorStatus.Read();
        return status is { Length: > 0 } s ? $"Automator: {s}" : "Automator is pausing";
    }

    /// <summary>
    /// AutoRetainer is still at work (pausing Automator doesn't stop a Grand Company delivery it asked for), has multi
    /// mode on, or Automator holds itself paused while it works the character: wait, or past the limit (see
    /// <see cref="AutoRetainerWait"/>) stop its tasks and go on, so the voyage isn't missed.
    /// </summary>
    private string? AutoRetainerBlocker(DateTime now)
    {
        if (autoRetainerWait.GivenUp) return null;
        var busy = autoRetainer.IsBusy();
        var multi = autoRetainer.MultiModeEnabled();
        var held = AutomatorHeld();
        var secondsUntilLate = Voyage != null
            ? Voyage.BoardingEndUnix - TripSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            : long.MaxValue;
        var what = held ? "Automator is waiting for AutoRetainer"
            : busy ? "AutoRetainer is busy"
            : "AutoRetainer's multi mode is on";
        switch (autoRetainerWait.Check(now, busy, multi, held, secondsUntilLate))
        {
            case AutoRetainerStep.Clear:
                return null;
            case AutoRetainerStep.Started:
                Info($"{what}: waiting up to {autoRetainerWait.CurrentLimit.TotalMinutes:0} minutes for it before setting off.");
                return what;
            case AutoRetainerStep.Waiting:
                return what;
        }
        // Multi mode is left as the user set it.
        var still = multi ? " Its multi mode is still on: it may move the character or switch characters during the voyage." : "";
        if (busy || held)
        {
            autoRetainer.AbortAllTasks();
            Warn($"{what} and the wait is over: stopped AutoRetainer's tasks to make the voyage.{still}");
            return "AutoRetainer is stopping";
        }
        Warn($"Done waiting for AutoRetainer; setting off.{still}");
        return null;
    }

    /// <summary>Automator holds itself paused while AutoRetainer works the character: that's not ours to take over.</summary>
    private bool AutomatorHeld() =>
        config.PauseAutomator && watchAutomator && !automatorHold.Holding && AutoRetainerHold.Matches(automator.State, automatorStatus.Read());

    private void OnAutomatorChanged(string state, string reason)
    {
        automatorHold.Changed(state, reason);
        if ((automatorHold.Holding || watchAutomator) && state == "Running") repause = true;
    }

    /// <summary>
    /// Pauses Automator again when it runs while we're busy (it resumed itself, or AutoRetainer finished). Also polled
    /// once a second, in case the event is missed.
    /// </summary>
    private void PollAutomator(DateTime now)
    {
        if (!automatorHold.Holding && !watchAutomator) return;
        if (!repause && now >= nextAutomatorPoll)
        {
            nextAutomatorPoll = now + TimeSpan.FromSeconds(1);
            var state = automator.State;
            automatorHold.Polled(state);
            if (state == "Running") repause = true;
        }
        if (!repause) return;
        repause = false;
        // The event can arrive after we've already paused it for this.
        if (automatorHold.Holding && automator.State != "Running") return;
        PauseAgain();
    }

    /// <summary>Pauses a running Automator during the voyage and takes hold of it. False when it refused.</summary>
    private bool PauseAgain()
    {
        var name = automator.RunName;
        if (!automator.TryPause()) return false;
        automatorHold.Paused(name);
        Warn("Automator was running during a voyage; paused it again.");
        return true;
    }

    // ------------------------------------------------------------------------------------------------------- bait

    private void BuildBuyQueue()
    {
        buyQueue.Clear();
        var merchant = new List<ShopWant>();
        void Want(uint id, string name, int target)
        {
            if (target > 0) merchant.Add(new ShopWant(id, name, Math.Min(target, 999)));
        }
        Want(29714, "Ragworm", config.RagwormTarget);
        Want(29715, "Krill", config.KrillTarget);
        Want(29716, "Plump Worm", config.PlumpWormTarget);
        var dock = RegisterRun.DryskthotaPosition;
        if (merchant.Count > 0)
            buyQueue.Enqueue((new GilShopBuyRun(MerchantId, "the bait merchant", dock, merchant, navigation, objects, screens, data, Add), "bait"));

        if (config.BuySpecialBaits && Voyage != null && config.SpecialBaitTarget > 0)
        {
            var special = SpecialBaitsFor(Voyage.Route).Select(id => new ShopWant(id, PureIds.BaitName(id), config.SpecialBaitTarget)).ToList();
            if (special.Count > 0)
                buyQueue.Enqueue((new GilShopBuyRun(SyneyhilId, "Syneyhil", SyneyhilPosition, special, navigation, objects, screens, data, Add), "special bait"));
        }
    }

    /// <summary>Syneyhil's baits the route's chases need: fish with no ocean-bait option, legendary fish and intuition fish.</summary>
    private IEnumerable<uint> SpecialBaitsFor(RouteInfo route)
    {
        var wanted = new HashSet<uint>();
        var unbuyable = new HashSet<uint>();
        foreach (var stop in route.Stops)
        {
            var stopGoal = GoalFor(new[] { stop });   // what the fishing will play for there
            foreach (var spot in new[] { stop.MainSpotId, stop.SpectralSpotId })
            {
                foreach (var f in fishData.FishAt(spot))
                {
                    if (!Availability.TimeOk(f, stop.Time)) continue;
                    if (stopGoal == Goal.MissingFish && reader.IsInFishLog(f.ItemId) && !f.Legendary && !f.NeedsIntuition) continue;
                    var hasOcean = f.Baits.Any(b => BaitPolicy.IsOcean(b.BaitId));
                    if (hasOcean && !f.Legendary && !f.NeedsIntuition) continue;
                    foreach (var b in f.Baits)
                    {
                        if (BaitPolicy.SyneyhilBaits.Contains(b.BaitId)) wanted.Add(b.BaitId);
                        else if (!hasOcean && BaitPolicy.UnbuyableBaits.Contains(b.BaitId)) unbuyable.Add(b.BaitId);
                    }
                }
            }
        }
        var missing = unbuyable.Where(id => NpcScreens.Count(id) == 0).ToList();
        if (missing.Count > 0)
            Warn($"Not sold in Limsa and not in the bags: {string.Join(", ", missing.Select(PureIds.BaitName))}. The fish that need them are skipped.");
        return wanted;
    }

    private void StartNextBuy(DateTime now)
    {
        var (step, label) = buyQueue.Dequeue();
        Status = $"Buying {label}";
        Begin(step, now);
    }

    private void TickBuy(DateTime now)
    {
        if (run == null)
        {
            Enter(VoyagePhase.WalkToDryskthota, now);
            return;
        }
        if (!RunEnded(now, fatal: false)) return;
        if (buyQueue.Count > 0) StartNextBuy(now);
        else Enter(VoyagePhase.WalkToDryskthota, now);
    }

    // ------------------------------------------------------------------------------------------------------ aboard

    private void TrackDeck(DateTime now)
    {
        if (ocean.Fishing) fishingSeen ??= now;
        else fishingSeen = null;
    }

    private bool AtRail()
    {
        var me = objects.LocalPlayer;
        return me != null && DeckPositioner.IsAtRail(me.Position);
    }

    private void TickAboard(DateTime now)
    {
        Status = "Boarding the ship";
        if (!ocean.Aboard || CutsceneOrLoading() || objects.LocalPlayer == null)
        {
            if (now - phaseSince > TimeSpan.FromMinutes(3)) Abort("The ship never appeared.");
            return;
        }
        TakeAutomator();
        if (config.DisableAutoHook && autoHook.TryGetEnabled() == true)
        {
            if (autoHook.TrySetEnabled(false))
            {
                turnedOffAutoHook = true;
                Info("Switched AutoHook off while fishing.");
            }
            else Warn("Couldn't switch AutoHook off; it may fight over the line.");
        }
        Stats.StartedAt = now;
        Enter(VoyagePhase.PositionOnDeck, now);
    }

    private const int MaxPositionTries = 4;
    private static readonly TimeSpan PositionRetryDelay = TimeSpan.FromSeconds(3);
    private int positionTries;
    private DateTime nextPositionAt;

    /// <summary>
    /// Walks to the railing. At the start of a voyage the deck is closed off (players are held in a small circle while
    /// everyone watches the departure), so the walk waits until the stop's fishing has begun, and a walk that gets
    /// nowhere is tried again a few times before fishing goes on from where we stand.
    /// </summary>
    private void TickPosition(DateTime now)
    {
        if (!ocean.Aboard || ocean.Finished)
        {
            run = null;
            Enter(VoyagePhase.WaitForZone, now);
            return;
        }
        if (CutsceneOrLoading()) return;
        if (Paused) { Status = "Paused: not walking to the railing until Resume"; return; }

        if (run == null)
        {
            if (AtRail()) { Enter(VoyagePhase.WaitForZone, now); return; }
            // At the start of a voyage the deck is closed off until the fishing begins; between stops (back from the
            // ship's merchant) it is open.
            if (!ocean.Fishing && !fromMerchant)
            {
                Status = "Waiting for the ship to set out before walking to the railing";
                if (now - phaseSince > TimeSpan.FromMinutes(15)) Enter(VoyagePhase.WaitForZone, now);
                return;
            }
            if (now < nextPositionAt) return;
            positionTries++;
            Begin(new DeckPositioner(navigation, objects, () => !ocean.Aboard || condition[ConditionFlag.Fishing]), now);
            return;
        }

        var outcome = run.Tick(now);
        if (!string.IsNullOrEmpty(run.Status)) Status = run.Status;
        if (outcome == StepOutcome.Running) return;
        var message = run.Message;
        run = null;
        if (AtRail() || outcome != StepOutcome.Failed)
        {
            if (!string.IsNullOrEmpty(message)) DebugLog.Write("{Message}", message);
            Enter(VoyagePhase.WaitForZone, now);
            return;
        }
        if (positionTries < MaxPositionTries && !condition[ConditionFlag.Fishing])
        {
            // Often the circle hasn't opened yet or someone is in the way: wait a moment and walk again.
            DebugLog.Write("Railing walk {Try} didn't get there ({Message}); trying again", positionTries, message ?? "");
            Status = "Couldn't reach the railing yet; trying again";
            nextPositionAt = now + PositionRetryDelay;
            return;
        }
        if (!positionedWarned)
        {
            positionedWarned = true;
            Warn($"Couldn't reach the railing ({message ?? "the walk failed"}); will try again if casting isn't possible.");
        }
        Enter(VoyagePhase.WaitForZone, now);
    }

    private void TickWaitForZone(DateTime now)
    {
        if (!ocean.Aboard) { Enter(VoyagePhase.WaitAshore, now); return; }
        if (ocean.Finished) { Enter(VoyagePhase.Results, now); return; }
        UpdateStats();
        Status = ocean.Zone >= 0 ? $"Waiting for stop {ocean.Zone + 1} to start" : "Waiting for the next stop";
        if (CutsceneOrLoading()) return;
        // Back from the ship's merchant in a stop's last seconds: that stop's fishing is over, so wait for the next one
        // (00:00 voyage of 2026-12-17: it went back to fishing stop 2 for its last 8 s, announcing the goal again).
        var stopDone = zoneEndedFor >= 0 && ocean.Zone == zoneEndedFor;
        if (ocean.Fishing && !stopDone && executor.CanAct()) { Enter(VoyagePhase.FishZone, now); return; }
        if (now - phaseSince > TimeSpan.FromMinutes(10)) Abort("The voyage never reached the fishing stage.");
    }

    // ---------------------------------------------------------------------------------------------------- fishing

    private bool HasBait(uint id) => BaitPolicy.WillHave(config, id);

    /// <summary>The chosen goal, or what the Missing goal falls back on when these stops have nothing missing.</summary>
    private Goal GoalFor(IEnumerable<StopInfo> stops) =>
        config.Goal != Goal.MissingFish ? config.Goal
            : GoalFallback.For(config.Goal, RouteScorer.MissingOn(stops, fishData, reader.IsInFishLog, HasBait), FisherLevel());

    private void UpdateFishingGoal(DateTime now)
    {
        if (now < nextGoalCheck) return;
        nextGoalCheck = now + TimeSpan.FromSeconds(5);
        var goal = ocean.Stop is { } stop ? GoalFor(new[] { stop }) : config.Goal;
        if (goal == fishingGoal) return;
        fishingGoal = goal;
        if (goal == config.Goal) DebugLog.Write("A missing fish can be caught here again: back to the Missing goal");
        else
        {
            var late = ocean.Stop is { } here ? RouteScorer.MissingOutsideTime(new[] { here }, fishData, reader.IsInFishLog, HasBait) : Array.Empty<string>();
            Info(late.Count == 0
                ? $"Nothing here is missing from your fish log: fishing for {GoalFallback.Name(goal)} instead."
                : $"Nothing here can be caught for the fish log now ({string.Join("; ", late)}): fishing for {GoalFallback.Name(goal)} instead.");
        }
    }

    /// <summary>
    /// Logs the stop's weather when it changes, and the missions with their progress once per stop, so a review can
    /// tell why a weather-bound fish (Spectresaur, say) was or wasn't fished for, or why a mission's fish was.
    /// </summary>
    private void LogStopContext()
    {
        var id = ocean.WeatherId;
        if (id != 0 && id != lastWeatherLogged)
        {
            lastWeatherLogged = id;
            var name = data.GetExcelSheet<Lumina.Excel.Sheets.Weather>(ClientLanguage.English).GetRowOrDefault(id)?.Name.ExtractText();
            DebugLog.Write("Weather: {Weather} ({Id})", string.IsNullOrEmpty(name) ? "unknown" : name, id);
        }
        if (missionsLoggedZone == zoneAtEntry) return;
        missionsLoggedZone = zoneAtEntry;
        var missions = ocean.Missions();
        DebugLog.Write("Missions: {Missions}", missions.Count == 0
            ? "none we understand"
            : string.Join("; ", missions.Select(m => $"{m.Text} ({m.Progress}/{m.Target})")));
    }

    private void TickFish(DateTime now)
    {
        if (!ocean.Aboard) { ZoneEnded(); Enter(VoyagePhase.WaitAshore, now); return; }
        if (ocean.Finished) { ZoneEnded(); Enter(VoyagePhase.Results, now); return; }
        if (!ocean.Fishing) { ZoneEnded(); Enter(VoyagePhase.WaitForZone, now); return; }
        if (ocean.Zone != zoneAtEntry) { ZoneEnded(); Enter(VoyagePhase.FishZone, now); return; }
        if (CutsceneOrLoading()) return;
        if (now < nextFishTick) return;
        LogStopContext();
        if (Paused)
        {
            Status = "Paused: fish by hand, or Resume to carry on";
            executor.Update(now);
            UpdateStats();
            return;
        }
        nextFishTick = now + FishTick;

        executor.Update(now);
        UpdateStats();
        UpdateFishingGoal(now);
        var snap = reader.Read(fishingGoal, now);
        if (snap == null) return;
        snap = snap with { Progress = BuildProgress() };
        Snapshot = snap;
        if (outlookLoggedZone != zoneAtEntry && strategy is StrategyEngine engine)
        {
            outlookLoggedZone = zoneAtEntry;
            DebugLog.Write("Mission outlook: {Outlook}", engine.MissionOutlookText(snap));
        }
        TrackIntuition(snap, now);
        CheckUnconfirmed(snap, now);
        if (config.StrategyKey() != strategyKey)
        {
            // A setting changed mid-stop: the engine is cheap to rebuild.
            strategyKey = config.StrategyKey();
            strategy = new StrategyEngine(fishData, settingsFactory());
        }
        if (now >= nextPlanAt)
        {
            nextPlanAt = now + TimeSpan.FromMilliseconds(500);
            Plan = strategy.Describe(snap);
            Status = Plan;
        }
        if (!executor.CanAct()) return;
        if (MaybeSell(snap, now)) return;

        switch (executor.Phase)
        {
            case FishingPhase.Bite:
            {
                var decision = strategy.OnBite(snap, hooks.LastTug, executor.BiteClock(now), executor.CastBaitOrMoochFish, executor.BiteSpread(now));
                var hooked = executor.Execute(decision, now);
                if (hooked == ExecResult.Issued)
                {
                    learner.NoteHook(decision.Kind);
                    lastHook = (decision.Kind, now, snap.PrizeCatchActive);
                    DebugLog.Write("{Tug} bite: {Kind} ({Why}){Chum}", hooks.LastTug, decision.Kind, decision.Why,
                        executor.CastUnderChum ? $" [Chum: bit after {executor.SecondsSinceCast(now):0.0} s]" : "");
                }
                else if (hooked == ExecResult.Unavailable && decision.Kind is HookKind.DoubleHook or HookKind.TripleHook)
                {
                    // The game won't take the multi hook on this bite: drop it until the next catch, so the next frame
                    // decides again without it (a plain hook) instead of asking again while the fish gets away.
                    var id = decision.Kind == HookKind.TripleHook ? Core.Game.FishingIds.TripleHook : Core.Game.FishingIds.DoubleHook;
                    reader.ActionRefused(id);
                    DebugLog.Write("{Tug} bite: the game refused {Kind}; deciding again without it", hooks.LastTug, decision.Kind);
                }
                break;
            }
            case FishingPhase.LineInWater:
                // Under Chum: the earliest the usual time can be, so the fish wanted is never given up on too soon.
                if (strategy.ShouldReelIn(snap, executor.BiteClock(now) - executor.BiteSpread(now), executor.CastBaitOrMoochFish, executor.CastInSpectral))
                {
                    if (executor.Execute(new ReelIn("Reeling in early"), now) == ExecResult.Issued)
                        DebugLog.Write("Reeled in early after {Seconds:0.0} s", executor.SecondsSinceCast(now));
                }
                break;
            case FishingPhase.Ready:
            case FishingPhase.NotFishing:
            {
                var action = strategy.NextAction(snap);
                var result = executor.Execute(action, now);
                if (result == ExecResult.Issued)
                {
                    // Chum works on the cast made while it is up (a mooch can't be: Chum cancels it).
                    if (action is Cast or Mooch) executor.CastUnderChum = action is Cast && snap.ChumActive;
                    if (action is UseItem item) cordialSent = (item.ItemId, now, CordialCount(snap, item.ItemId), snap.Gp);
                    strategy.Issued(action);
                    DebugLog.Write("{Action}: {Why}", action.GetType().Name, action.Why);
                }
                else if (result == ExecResult.Failed && action is UseFishingAction refused)
                {
                    // Checked against what the character shows over the next moments (see CheckUnconfirmed).
                    if (unconfirmed?.Id != refused.ActionId)
                    {
                        unconfirmed = (refused.ActionId, AbilityName(refused.ActionId), now, snap.AnglersArtStacks, snap.Gp);
                        DebugLog.Write("{Why} (the game's answer was no: checking it took effect)", refused.Why);
                    }
                }
                else if (result is ExecResult.Unavailable or ExecResult.Failed)
                    DebugLog.Throttled($"fish-{action.GetType().Name}-{result}", "{Action} {Result}: {Why}", action.GetType().Name, result, action.Why);
                if (action is Cast)
                {
                    if (result == ExecResult.Unavailable) CastBlocked(now);
                    else if (result == ExecResult.Issued) castBlockedSince = null;
                }
                if (action is UseFishingAction ua)
                {
                    // An ability the game keeps refusing (already in effect, or not allowed on this catch) must not
                    // hold up the next cast: after a moment, leave it out until the next catch.
                    if (result != ExecResult.Unavailable) actionBlocked = null;
                    else if (actionBlocked?.Id != ua.ActionId) actionBlocked = (ua.ActionId, now);
                    else if (actionBlocked.Value.Since + MoochGrace < now)
                    {
                        actionBlocked = null;
                        reader.ActionRefused(ua.ActionId);
                        DebugLog.Write("{Name} keeps being refused (game status {Status}, GP {Gp}); going on without it until the next catch",
                            AbilityName(ua.ActionId), executor.ActionStatus(ua.ActionId), snap.Gp);
                    }
                }
                else actionBlocked = null;
                if (action is Mooch)
                {
                    // Give the catch animation a moment, then cast with a bait instead of waiting out the opportunity.
                    if (result != ExecResult.Unavailable) moochBlockedSince = null;
                    else if ((moochBlockedSince ??= now) + MoochGrace < now)
                    {
                        moochBlockedSince = null;
                        reader.MoochRefused();
                        DebugLog.Write("Can't mooch ({Why}); casting instead", executor.LastMoochRefusal);
                    }
                }
                break;
            }
        }
    }

    /// <summary>The game takes no cast in a stop's last 30 seconds.</summary>
    private const float CastCutoffSeconds = 30f;

    /// <summary>
    /// Makes room in the bags when it runs short, by selling fish to the ship's merchant (see <see cref="BagPlanner"/>):
    /// once a stop's casting is over (its last 30 s and the sail to the next) when the next stop could bring more new
    /// kinds than there are free slots, and at once whenever the bags are full (no cast is possible then anyway).
    /// True when it has gone to sell.
    /// </summary>
    private bool MaybeSell(FishingSnapshot snap, DateTime now)
    {
        if (!config.SellFishForRoom || executor.Phase is not (FishingPhase.Ready or FishingPhase.NotFishing)) return false;
        if (now < nextBagCheck) return false;
        nextBagCheck = now + TimeSpan.FromSeconds(1);
        var free = DesynthRun.FreeBagSlots();
        if (free < 0) return false;
        var castingOver = snap.SecondsLeftInZone < CastCutoffSeconds;
        var later = snap.LaterStops.Count > 0;
        IReadOnlyList<StopInfo> coming;
        string why;
        if (free == 0 && fullBagsZone != zoneAtEntry && (!castingOver || later))
        {
            // Mid-stop this makes room for the rest of the stop; the check for the next stop still comes at its end.
            fullBagsZone = zoneAtEntry;
            if (castingOver) saleCheckedZone = zoneAtEntry;
            coming = castingOver ? new[] { snap.LaterStops[0] } : new[] { snap.Stop };
            why = "The bags are full, so the game won't cast";
        }
        else if (castingOver && later && saleCheckedZone != zoneAtEntry)
        {
            saleCheckedZone = zoneAtEntry;
            coming = new[] { snap.LaterStops[0] };
            why = $"Stop {zoneAtEntry + 2} could bring more new kinds of fish than the {free} free bag slots";
        }
        else return false;

        var inBags = FishSaleRun.InBags();
        var wanted = BagPlanner.SlotsWanted(fishData, coming, inBags);
        if (free >= wanted)
        {
            DebugLog.Write("Bags: {Free} free, {Wanted} wanted for stop {Stop}: no sale needed", free, wanted,
                zoneAtEntry + (castingOver ? 2 : 1));
            return false;
        }
        var keep = new HashSet<uint>(config.KeepItemIds);
        var sellable = FishSaleRun.Sellable(id => DesynthRun.WouldTake(gameData, keep, id));
        var plan = BagPlanner.ToSell(free, wanted, sellable, BagPlanner.FishOf(fishData, coming), snap.LastCatch);
        if (plan.Count == 0)
        {
            Warn($"{why}, and there are no fish to sell to make room: make room in the bags.");
            return false;
        }
        Info($"{why}: selling {plan.Count} stack{(plan.Count == 1 ? "" : "s")} of fish to the ship's merchant ({free} free, {wanted} wanted).");
        if (castingOver) ZoneEnded();
        pendingSale = plan;
        Enter(VoyagePhase.SellFish, now);
        return true;
    }

    /// <summary>The bait merchant on the Limsa dock, by Dryskthota, where a voyage comes ashore.</summary>
    private static readonly MerchantSpot DockMerchant = new(MerchantId, "the bait merchant", RegisterRun.DryskthotaPosition, false);

    /// <summary>
    /// Ashore, with too few free slots for the desynthesis: sells the smallest stacks it would take to the dock's
    /// merchant, then desynthesizes. False (nothing started) when it's off, not in Limsa, or there's nothing to sell.
    /// </summary>
    private bool StartAshoreSale(DateTime now)
    {
        if (!config.SellFishForRoom || clientState.TerritoryType != LimsaTerritory) return false;
        var free = DesynthRun.FreeBagSlots();
        if (free < 0 || free >= BagPlanner.AshoreFree) return false;
        var keep = new HashSet<uint>(config.KeepItemIds);
        var plan = BagPlanner.AshorePlan(free, FishSaleRun.Sellable(id => DesynthRun.WouldTake(gameData, keep, id)));
        if (plan.Count == 0) return false;
        ashoreSales++;
        Info($"Only {free} bag slot{(free == 1 ? "" : "s")} free for the desynthesis: selling {plan.Count} stack{(plan.Count == 1 ? "" : "s")} of fish to the bait merchant first.");
        pendingSale = plan;
        Enter(VoyagePhase.SellAshore, now);
        return true;
    }

    /// <summary>Selling to the ship's merchant; then back to the railing (at once, even between stops).</summary>
    private void TickSell(DateTime now)
    {
        if (!ocean.Aboard) { run?.Stop(); run = null; Enter(VoyagePhase.WaitAshore, now); return; }
        if (ocean.Finished) { run?.Stop(); run = null; Enter(VoyagePhase.Results, now); return; }
        if (CutsceneOrLoading()) return;
        if (Paused) { run?.Stop(); run = null; }
        if (!RunEnded(now, fatal: false)) return;
        fromMerchant = true;
        executor.Reset();
        Enter(VoyagePhase.PositionOnDeck, now);
    }

    /// <summary>Casting keeps being refused while we're away from the railing: go back to positioning (a few times per voyage).</summary>
    private void CastBlocked(DateTime now)
    {
        castBlockedSince ??= now;
        if (now - castBlockedSince < TimeSpan.FromSeconds(4) || AtRail()) return;
        castBlockedSince = null;
        if (repositions >= MaxRepositions)
        {
            if (repositions == MaxRepositions)
            {
                repositions++;
                Warn("Casting isn't possible and I can't get to the railing; stand at the railing yourself.");
            }
            return;
        }
        repositions++;
        Warn($"Can't cast away from the railing; walking back to it ({repositions}/{MaxRepositions}).");
        Enter(VoyagePhase.PositionOnDeck, now);
    }

    /// <summary>How the voyage is going, for the strategy's bonus planning.</summary>
    private VoyageProgress BuildProgress()
    {
        var stops = ocean.Route?.Stops.Count ?? 3;
        return new VoyageProgress(Stats.Points, new Dictionary<uint, int>(individualCounts), spectralCatches, caught4Star, caught5Star)
        {
            StopsAfterThis = Math.Max(0, stops - ocean.Zone - 1),
        };
    }

    private void ZoneEnded()
    {
        // Once per stop: a stop whose fishing ended early (sold fish in its last seconds) isn't ended again when the next begins.
        if (zoneEndedFor == zoneAtEntry && zoneAtEntry >= 0) return;
        zoneEndedFor = zoneAtEntry;
        UpdateStats();
        try { learner.OnZoneEnd(); }
        catch (Exception ex) { log.Warning(ex, "Learning from the zone failed"); }
        if (ocean.Aboard) DebugLog.Write("Stop {Zone} ended; {Points} points so far, {Lost} fish lost at this stop", zoneAtEntry + 1, Stats.Points, lostFish.ThisStop);
    }

    private void UpdateStats()
    {
        if (!ocean.Aboard) return;
        Stats.Points = Math.Max(Stats.Points, ocean.PointsSoFar());
        var missions = ocean.Missions();
        if (missions.Count > 0)
        {
            Stats.MissionsTotal = missions.Count;
            Stats.MissionsDone = missions.Count(m => m.Done);
        }
    }

    /// <summary>
    /// When Fisher's Intuition starts (once the catch that earned it is recorded), logs once which fish it is for, how
    /// long it lasts, and whether it is chased (and why not).
    /// </summary>
    private void TrackIntuition(FishingSnapshot snap, DateTime now)
    {
        if (!snap.IntuitionActive)
        {
            intuitionReported = false;
            return;
        }
        // The catch that earned it may still be on its way to the record (see FishingSnapshot.IntuitionSettled).
        if (!snap.IntuitionSettled) return;
        if (intuitionReported || strategy is not StrategyEngine engine) return;
        intuitionReported = true;
        DebugLog.Write("{Report}", engine.IntuitionReport(snap));
    }

    private void OnCaught(uint itemId, int amount, bool isLarge)
    {
        if (!OnDeck && phase != VoyagePhase.FishZone) return;
        var landed = Math.Max(1, amount);
        Stats.Catches += landed;
        try
        {
            if (fishData.Fish(itemId) is { } info)
            {
                if (info.Stars >= 5) caught5Star = true;
                if (info.Stars >= 4) caught4Star = true;
            }
            if (ocean.Spectral) spectralCatches += landed;
            foreach (var cat in fishData.BonusCategories(itemId))
                if (cat is 22 or 42 or 56) individualCounts[cat] = individualCounts.GetValueOrDefault(cat) + landed;
        }
        catch (Exception ex)
        {
            DebugLog.Throttled("progress", "Tracking the catch for bonus planning failed: {Message}", ex.Message);
        }
        if (gameData.FishOf(itemId) is { Legendary: true } meta)
        {
            Stats.BlueFish++;
            Stats.BlueFishNames.Add(meta.Name);
            Info($"Caught a legendary fish: {meta.Name}!");
        }
    }

    /// <summary>Logs the game's message for a fish that got away, with what we did on that cast. Changes nothing.</summary>
    private void OnLogMessage(ILogMessage message)
    {
        try
        {
            if (phase is not (>= VoyagePhase.Aboard and <= VoyagePhase.FishZone) || !LostFish.IsLoss(message.LogMessageId)) return;
            var now = DateTime.Now;
            var castAt = executor.LastCastAt;
            lostFish.Lost(castAt);
            if (!DebugLog.On) return;
            var bait = executor.CastBaitOrMoochFish;
            // A hook from an earlier cast says nothing about this one.
            var hook = lastHook is { } h && h.At >= castAt ? lastHook : null;
            DebugLog.Write("Fish lost: \"{Message}\" (tug {Tug}, bait {Bait}, hook {Hook}, {SinceCast} since the cast, {SinceHook} since the hook, " +
                           "Prize Catch {Prize}, spectral {Spectral})",
                message.FormatLogMessageForDebugging().ExtractText(), hooks.LastTug,
                fishData.Fish(bait)?.Name ?? PureIds.BaitName(bait),
                hook?.Kind.ToString() ?? "none of ours",
                castAt is { } c ? $"{(now - c).TotalSeconds:0.0} s" : "?",
                hook is { } k ? $"{(now - k.At).TotalSeconds:0.0} s" : "?",
                (hook?.PrizeCatch ?? Snapshot?.PrizeCatchActive) == true ? "on" : "off",
                ocean.Spectral ? "on" : "off");
        }
        catch (Exception ex)
        {
            DebugLog.Throttled(ex, "lost-fish", "Logging a lost fish failed");
        }
    }

    // ----------------------------------------------------------------------------------------------------- results

    /// <summary>Keeps the route's best voyage total (the voyage picker's points fallback goes for the lowest one).</summary>
    private void RecordBest(uint routeId, int total)
    {
        if (routeId == 0) return;
        var had = config.RouteBestPoints.TryGetValue(routeId, out var best);
        if (had && best >= total) return;
        config.RouteBestPoints[routeId] = total;
        config.Save();
        var name = gameData.Route(routeId)?.Label ?? $"route {routeId}";
        Info(had ? $"New best on {name}: {total:N0} points (was {best:N0})." : $"First score recorded on {name}: {total:N0} points.");
    }

    private void TickResults(DateTime now)
    {
        UpdateStats();
        if (!ocean.Aboard) { Enter(VoyagePhase.WaitAshore, now); return; }
        var addon = ui.Ready("IKDResult");
        if (addon != null)
        {
            // The summary takes the total score and experience the window shows (at the level cap too). Only read
            // while it is open: the window's agent keeps the previous voyage's numbers until it is filled again.
            if (ocean.ResultWindow() is { } shown && shown != resultsRead)
            {
                resultsRead = shown;
                DebugLog.Write("Results window: score {Score}, total {Total}, exp {Exp}", shown.Score, shown.Total, shown.Exp);
                if (shown.Total > 0)
                {
                    Stats.Points = shown.Total;
                    RecordBest(ocean.RouteId, shown.Total);
                }
                if (shown.Exp > 0) Stats.Exp = shown.Exp;
            }
            // Leave the results up for a while so they can be read; it only has to close before the ship docks.
            resultsSeenAt ??= now;
            var wait = TimeSpan.FromSeconds(Math.Clamp(config.ResultsSeconds, 0, 60)) - (now - resultsSeenAt.Value);
            if (wait > TimeSpan.Zero)
            {
                Status = $"Showing the results ({Math.Ceiling(wait.TotalSeconds):0} s)";
                return;
            }
            Status = "Closing the results";
            resultsClosed = true;
            if (now - lastClose > TimeSpan.FromSeconds(1))
            {
                addon->Close(true);
                lastClose = now;
            }
        }
        else if (resultsClosed || now - phaseSince > TimeSpan.FromSeconds(25 + Math.Clamp(config.ResultsSeconds, 0, 60)))
        {
            Enter(VoyagePhase.WaitAshore, now);
        }
    }

    private void TickAshore(DateTime now)
    {
        Status = "Waiting to leave the ship";
        var off = !ocean.Aboard && !IsInDuty() && !CutsceneOrLoading() && objects.LocalPlayer != null;
        if (!off)
        {
            ashoreSince = null;
            if (now - phaseSince > TimeSpan.FromMinutes(3)) Abort("Still on the ship three minutes after the voyage ended.");
            return;
        }
        ashoreSince ??= now;
        if (now - ashoreSince < TimeSpan.FromSeconds(2)) return;
        Enter(VoyagePhase.Desynth, now);
    }

    // ---------------------------------------------------------------------------------------------- hand-back / end

    /// <summary>Gives AutoHook and Automator back. Idempotent; each part is isolated so one failing can't skip the other.</summary>
    private void HandBackNow(bool mayStart = true)
    {
        if (turnedOffAutoHook)
        {
            turnedOffAutoHook = false;
            try
            {
                if (autoHook.TrySetEnabled(true)) Info("Switched AutoHook back on.");
                else Warn("Couldn't switch AutoHook back on.");
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Switching AutoHook back on failed");
                Warn("Couldn't switch AutoHook back on.");
            }
        }
        watchAutomator = false;
        repause = false;
        if (!automatorHold.Holding) return;
        try
        {
            var state = automator.State;
            switch (automatorHold.Release(state, mayStart))
            {
                // Stopped by hand while we held it (from its window, say): leave it stopped, that was the user's call.
                case HandBack.LeaveStopped:
                    Info("Automator was stopped during the voyage, so it stays stopped.");
                    break;
                case HandBack.Resume:
                    if (automator.TryResume()) Info("Resumed Automator.");
                    else Warn("Couldn't resume Automator; resume it yourself.");
                    break;
                case HandBack.Start:
                    StartAutomatorAgain(automatorHold.RunName);
                    break;
                case HandBack.Tell:
                    AutomatorNeedsStarting(automatorHold.RunName);
                    break;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Resuming Automator failed");
            automatorHold.Reset();
            Warn("Couldn't resume Automator; resume it yourself.");
        }
    }

    /// <summary>
    /// Automator was reloaded under us and lost the run we paused: start it again, which runs its selected sequence
    /// from the beginning.
    /// </summary>
    private void StartAutomatorAgain(string was)
    {
        if (!automator.TryStart())
        {
            AutomatorNeedsStarting(was);
            return;
        }
        Info("Automator reloaded during the voyage: started it again, from the beginning of its sequence.");
        var now = automator.RunName;
        if (was.Length > 0 && !string.IsNullOrEmpty(now) && now != was)
            Warn($"Automator started \"{now}\", but it was running \"{was}\" before the voyage: check its selected sequence.");
    }

    private void AutomatorNeedsStarting(string was)
    {
        var message = "Automator reloaded during the voyage and needs starting" + (was.Length > 0 ? $" (it was running \"{was}\")." : ".");
        Warn(message);
        chat(message);
    }

    /// <summary>Ends the voyage: always hands back first (even if the rest of the clean-up throws).</summary>
    private void Finish(DateTime now)
    {
        Paused = false;
        try { HandBackNow(); }
        catch (Exception ex) { log.Error(ex, "Handing back failed"); }
        try
        {
            if (phase != VoyagePhase.Aborting && Stats.Catches + Stats.Points > 0)
                Info($"Voyage done. {Stats.Summary()}.");
        }
        catch (Exception ex) { log.Warning(ex, "Writing the voyage summary failed"); }
        LastStats = Stats;
        phase = VoyagePhase.Idle;
        run = null;
        Status = "Idle";
        Plan = "";
        Snapshot = null;
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        try { StateChanged?.Invoke(PhaseName); }
        catch (Exception ex) { log.Warning(ex, "A state-changed listener failed"); }
    }

    private void TickAborting(DateTime now)
    {
        switch (abortStage)
        {
            case 0:
                // Out of the NPC's windows (and the results window).
                Status = "Closing windows";
                var closing = screens.Leave(now);
                var addon = ui.Ready("IKDResult");
                if (addon != null && now - lastClose > TimeSpan.FromSeconds(1))
                {
                    addon->Close(true);
                    lastClose = now;
                    closing = "closing the results";
                }
                if (closing == null || now - phaseSince > TimeSpan.FromSeconds(5))
                {
                    phaseSince = now;
                    ashoreSince = null;
                    // Aborted on the ship (not by the user's Stop): stay put, holding Automator, until we're ashore.
                    // Handing back inside the duty would let Automator start driving the character on the ship.
                    abortStage = abortWasAboard && !abortByUser ? 3 : NextAbortStage(now);
                }
                break;

            case 3:
                // Waiting for the voyage to end. Automator stays paused and AutoHook off meanwhile.
                Status = "Voyage abandoned: waiting to leave the ship";
                var off = !ocean.Aboard && !IsInDuty() && !CutsceneOrLoading() && objects.LocalPlayer != null;
                if (abortSkipAshore || now - phaseSince > AbortAshoreLimit)
                {
                    if (!abortSkipAshore) Warn("Still on the ship after 45 minutes; handing back anyway.");
                    abortStage = NextAbortStage(now);
                }
                else if (off)
                {
                    ashoreSince ??= now;
                    if (now - ashoreSince >= TimeSpan.FromSeconds(2)) abortStage = NextAbortStage(now);
                }
                else ashoreSince = null;
                break;

            case 1:
                if (run == null || run.Tick(now) != StepOutcome.Running || now - phaseSince > TimeSpan.FromSeconds(25))
                {
                    run?.Stop();
                    run = null;
                    abortStage = 2;
                }
                break;

            default:
                Finish(now);
                break;
        }
    }

    /// <summary>Stage 1 (restore the gearset) when there is one to restore and we're ashore, else the final stage.</summary>
    private int NextAbortStage(DateTime now)
    {
        phaseSince = now;
        if (switchedGearset && config.RestoreGearset && previousGearset >= 0 && !ocean.Aboard && mode == Mode.Full)
        {
            Status = "Restoring the gearset";
            Begin(GearsetRun.Restore(readiness, Add, previousGearset), now);
            return 1;
        }
        return 2;
    }

    // ------------------------------------------------------------------------------------------------------ logging

    private void Add(LogLevel level, string message) => activity.Add(level, message);
    private void Info(string message) => activity.Add(LogLevel.Info, message);
    /// <summary>Free bag slots below which the voyage starts with a warning (2026-12-16 06:00: full bags, no desynthesis).</summary>
    private const int LowBagSlots = 30;

    private void Warn(string message) => activity.Add(LogLevel.Warning, message);

    private static string FormatSeconds(long seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>An empty data source, only so a strategy exists before the first stop.</summary>
    private sealed class NullFishData : IFishData
    {
        public FishInfo? Fish(uint itemId) => null;
        public IReadOnlyList<FishInfo> FishAt(uint fishingSpotId) => Array.Empty<FishInfo>();
        public BaitPool? Pool(uint fishingSpotId, uint baitId) => null;
        public IReadOnlyList<uint> BonusCategories(uint itemId) => Array.Empty<uint>();
    }
}
