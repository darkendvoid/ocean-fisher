using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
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
    BuyBait,
    WalkToDryskthota,
    WaitForBoarding,
    Register,
    WaitForPop,
    Aboard,
    PositionOnDeck,
    WaitForZone,
    FishZone,
    Results,
    WaitAshore,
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
    private static readonly TimeSpan HandOffTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FishTick = TimeSpan.FromMilliseconds(100);
    private static readonly uint[] OceanBaits = [29714, 29715, 29716];
    private static readonly uint[] SyneyhilBaits = [2587, 2591, 2603, 2606, 2613];
    private static readonly uint[] UnbuyableBaits = [2619, 12704, 27590, 36593];

    private enum Mode { Full, OnDeck }

    private readonly Configuration config;
    private readonly ActivityLog activity;
    private readonly IPluginLog log;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly LifestreamIpc lifestream;
    private readonly VnavmeshIpc vnavmesh;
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

    private VoyagePhase phase = VoyagePhase.Idle;
    private Mode mode;
    private DateTime phaseSince;
    private DateTime nextFishTick;
    private DateTime nextPlanAt;
    private IStepRun? run;
    private readonly Queue<(IStepRun Run, string Label)> buyQueue = new();
    private IFishingStrategy strategy = new StrategyEngine(new NullFishData());
    private bool holdsAutomator;
    private bool repause;
    private bool handOffStarted;
    private bool turnedOffAutoHook;
    private bool switchedGearset;
    private int previousGearset = -1;
    private int zoneAtEntry = -1;
    private DateTime? fishingSeen;
    private bool resultsClosed;
    private DateTime lastClose;
    private DateTime? ashoreSince;
    private int abortStage;
    private bool abortWasAboard;
    private int lastZoneLogged = -1;

    public VoyageRunner(Configuration config, ActivityLog activity, IPluginLog log, ICondition condition, IClientState clientState,
        IObjectTable objects, IDataManager data, LifestreamIpc lifestream, VnavmeshIpc vnavmesh, AutomatorClient automator,
        AutoHookClient autoHook, GameUi ui, NpcScreens screens, PlayerReadiness readiness, LuminaGameData gameData,
        FishDatabase fishData, OceanState ocean, FishingHooks hooks, FishingStateReader reader, FishingExecutor executor,
        FishLearner learner, Func<StrategySettings> settingsFactory, Func<string, bool> pluginLoaded, Action<string> chat)
    {
        this.config = config;
        this.activity = activity;
        this.log = log;
        this.condition = condition;
        this.clientState = clientState;
        this.objects = objects;
        this.data = data;
        this.lifestream = lifestream;
        this.vnavmesh = vnavmesh;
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
        hooks.Caught += OnCaught;
    }

    // ----------------------------------------------------------------------------------------------- state for the UI

    public VoyagePhase Phase => phase;
    public bool IsBusy => phase != VoyagePhase.Idle;
    public string Status { get; private set; } = "Idle";

    /// <summary>The voyage being run (null when started aboard by hand, or idle).</summary>
    public Voyage? Voyage { get; private set; }

    public bool OnDeckOnly => mode == Mode.OnDeck;
    public VoyageStats Stats { get; private set; } = new();

    /// <summary>The last voyage's figures (kept after it ends).</summary>
    public VoyageStats? LastStats { get; private set; }

    /// <summary>Start of the boarding of the slot last attempted (so auto-join doesn't retry it).</summary>
    public long LastAttemptedBoarding { get; private set; }

    /// <summary>The strategy's one-line plan for right now.</summary>
    public string Plan { get; private set; } = "";

    public FishingSnapshot? Snapshot { get; private set; }

    /// <summary>On the ship, from boarding to the results window.</summary>
    public bool OnDeck => phase is VoyagePhase.Aboard or VoyagePhase.PositionOnDeck or VoyagePhase.WaitForZone or VoyagePhase.FishZone or VoyagePhase.Results;

    /// <summary>The phase's name for the UI and IPC.</summary>
    public string PhaseName => phase switch
    {
        VoyagePhase.HandOff => "Hand-off",
        VoyagePhase.TravelToDock => "Travel to Limsa",
        VoyagePhase.BuyBait => "Buying bait",
        VoyagePhase.WalkToDryskthota => "Walk to Dryskthota",
        VoyagePhase.WaitForBoarding => "Waiting for boarding",
        VoyagePhase.WaitForPop => "Waiting for the voyage",
        VoyagePhase.PositionOnDeck => "Taking position",
        VoyagePhase.WaitForZone => "Waiting for the next stop",
        VoyagePhase.FishZone => "Fishing",
        VoyagePhase.WaitAshore => "Waiting ashore",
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
        BeginRun(voyage.Route.Name);
        LastAttemptedBoarding = voyage.BoardingStartUnix;
        var local = DateTimeOffset.FromUnixTimeSeconds(voyage.BoardingStartUnix).ToLocalTime();
        Info($"Starting {voyage.Route.Name} ({(voyage.Route.IndigoLine ? "Indigo line" : "second line")}), boarding at {local:HH:mm}.");
        if (ocean.Aboard)
        {
            Info("Already aboard: going straight to fishing.");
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
        else if (full && !pluginLoaded("vnavmesh")) error = "vnavmesh is required (walking) and isn't loaded.";
        else if (full && !ocean.Aboard && IsInDuty()) error = "In a duty already.";
        else if (full && !ocean.Aboard && condition[ConditionFlag.InDutyQueue]) error = "Already in a duty queue.";
        if (error.Length == 0) return true;
        return false;
    }

    private bool IsInDuty() => condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95];

    private void BeginRun(string route)
    {
        Stats = new VoyageStats { Route = route, StartedAt = DateTime.Now };
        handOffStarted = holdsAutomator = turnedOffAutoHook = switchedGearset = repause = false;
        previousGearset = -1;
        run = null;
        buyQueue.Clear();
        Plan = "";
        Snapshot = null;
        zoneAtEntry = lastZoneLogged = -1;
        fishingSeen = null;
        resultsClosed = false;
        ashoreSince = null;
        executor.Reset();
    }

    // ---------------------------------------------------------------------------------------------------- stop / abort

    /// <summary>Stops on the user's say-so: same clean-up as a failure, logged as a plain stop.</summary>
    public void Stop() => Abort("Stopped.", byUser: true);

    /// <summary>
    /// Ends the voyage early: stops moving, closes the NPC windows, puts the gearset, AutoHook and Automator back,
    /// and tells the user why.
    /// </summary>
    public void Abort(string reason, bool byUser = false)
    {
        if (phase is VoyagePhase.Idle or VoyagePhase.Aborting) return;
        if (byUser) Info(reason);
        else
        {
            activity.Add(LogLevel.Error, $"Voyage aborted: {reason}");
            chat($"Voyage aborted: {reason}");
        }
        try { run?.Stop(); } catch (Exception ex) { log.Warning(ex, "Stopping a step failed"); }
        run = null;
        buyQueue.Clear();
        try { vnavmesh.StopMoving(); } catch { /* best effort */ }
        if (phase == VoyagePhase.TravelToDock) lifestream.Abort();
        executor.Reset();
        abortWasAboard = ocean.Aboard;
        if (condition[ConditionFlag.InDutyQueue] && !abortWasAboard)
            Warn("You are still in the duty queue; leave it from the Duty Finder if you don't want the voyage.");
        abortStage = 0;
        Enter(VoyagePhase.Aborting, DateTime.Now);
    }

    public void Dispose()
    {
        automator.StateChanged -= OnAutomatorChanged;
        hooks.Caught -= OnCaught;
        if (phase == VoyagePhase.Idle) return;
        try { run?.Stop(); } catch { /* unloading */ }
        try { vnavmesh.StopMoving(); } catch { /* unloading */ }
        HandBackNow();
        phase = VoyagePhase.Idle;
    }

    // ------------------------------------------------------------------------------------------------------ the tick

    /// <summary>Call every frame.</summary>
    public void Update(DateTime now)
    {
        if (phase == VoyagePhase.Idle) return;
        try
        {
            PollAutomator();
            if (phase is >= VoyagePhase.Aboard and <= VoyagePhase.FishZone) TrackDeck(now);
            Step(now);
        }
        catch (Exception ex)
        {
            log.Error(ex, "The voyage runner failed in {Phase}", phase);
            if (phase == VoyagePhase.Aborting) Finish(now);
            else Abort($"Internal error in {phase}: {ex.Message}");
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
                if (RunEnded(now, fatal: true)) Enter(VoyagePhase.BuyBait, now);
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
                if (CutsceneOrLoading()) break;
                if (RunEnded(now, fatal: false)) Enter(VoyagePhase.WaitForZone, now);
                break;

            case VoyagePhase.WaitForZone:
                TickWaitForZone(now);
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

            case VoyagePhase.Desynth:
                if (RunEnded(now, fatal: false)) Enter(VoyagePhase.RestoreGearset, now);
                break;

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
        StateChanged?.Invoke(PhaseName);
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
                Begin(new TravelRun(lifestream, vnavmesh, readiness, clientState, condition, objects, data, TravelTarget.LimsaDock, Add), now);
                break;

            case VoyagePhase.BuyBait:
                BuildBuyQueue();
                if (buyQueue.Count == 0) { Enter(VoyagePhase.WalkToDryskthota, now); return; }
                StartNextBuy(now);
                break;

            case VoyagePhase.WalkToDryskthota:
                Begin(new WalkToRun(vnavmesh, objects, clientState, RegisterRun.DryskthotaPosition, 5f, "Dryskthota", LimsaTerritory), now);
                break;

            case VoyagePhase.Register:
                var hints = new List<string>();
                if (Voyage != null) hints.Add(Voyage.Route.Name);
                Begin(new RegisterRun(Voyage?.Route.IndigoLine ?? true, hints, Voyage?.BoardingEndUnix ?? 0, vnavmesh, objects, screens, condition), now);
                break;

            case VoyagePhase.WaitForPop:
                Begin(new AcceptDutyRun(ui, condition, () => ocean.Aboard, TimeSpan.FromMinutes(20)), now);
                break;

            case VoyagePhase.PositionOnDeck:
                if (ocean.Zone > 0 || AtRail() || !pluginLoaded("vnavmesh")) { Enter(VoyagePhase.WaitForZone, now); return; }
                Begin(new DeckPositioner(vnavmesh, objects, () => !ocean.Aboard || (fishingSeen is { } t && DateTime.Now - t > TimeSpan.FromSeconds(15))), now);
                break;

            case VoyagePhase.FishZone:
                strategy = new StrategyEngine(fishData, settingsFactory());
                zoneAtEntry = ocean.Zone;
                nextFishTick = DateTime.MinValue;
                if (lastZoneLogged != zoneAtEntry)
                {
                    lastZoneLogged = zoneAtEntry;
                    var stop = ocean.Stop;
                    if (stop != null) Info($"Stop {zoneAtEntry + 1}: {stop.Name} ({stop.Time.ToString().ToLowerInvariant()}).");
                }
                break;

            case VoyagePhase.Results:
                resultsClosed = false;
                lastClose = DateTime.MinValue;
                break;

            case VoyagePhase.WaitAshore:
                ashoreSince = null;
                Snapshot = null;
                Plan = "";
                break;

            case VoyagePhase.Desynth:
                if (!config.DesynthAfterVoyage || mode != Mode.Full) { Enter(VoyagePhase.RestoreGearset, now); return; }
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

    private void TickHandOff(DateTime now)
    {
        if (!handOffStarted)
        {
            handOffStarted = true;
            if (config.PauseAutomator && automator.State == "Running")
            {
                if (automator.TryPause())
                {
                    holdsAutomator = true;
                    Info("Paused Automator for the voyage.");
                }
                else Warn("Couldn't pause Automator; going on anyway.");
            }
        }
        var blocker = readiness.Blocker(now);
        if (blocker == null)
        {
            Enter(VoyagePhase.Gearset, now);
            return;
        }
        Status = $"Waiting for the character to be free ({blocker})";
        if (now - phaseSince > HandOffTimeout) Abort($"The character never became free ({blocker}).");
    }

    private void OnAutomatorChanged(string state, string reason)
    {
        if (holdsAutomator && state == "Running") repause = true;
    }

    private void PollAutomator()
    {
        if (!repause) return;
        repause = false;
        if (!holdsAutomator) return;
        automator.TryPause();
        Warn("Automator resumed during a voyage; paused again.");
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
            buyQueue.Enqueue((new GilShopBuyRun(MerchantId, "the bait merchant", dock, merchant, vnavmesh, objects, screens, data, Add), "bait"));

        if (config.BuySpecialBaits && Voyage != null && config.SpecialBaitTarget > 0)
        {
            var special = SpecialBaitsFor(Voyage.Route).Select(id => new ShopWant(id, PureIds.BaitName(id), config.SpecialBaitTarget)).ToList();
            if (special.Count > 0)
                buyQueue.Enqueue((new GilShopBuyRun(SyneyhilId, "Syneyhil", SyneyhilPosition, special, vnavmesh, objects, screens, data, Add), "special bait"));
        }
    }

    /// <summary>Syneyhil's baits the route's chases need: fish with no ocean-bait option, legendary fish and intuition fish.</summary>
    private IEnumerable<uint> SpecialBaitsFor(RouteInfo route)
    {
        var wanted = new HashSet<uint>();
        var unbuyable = new HashSet<uint>();
        foreach (var stop in route.Stops)
        {
            foreach (var spot in new[] { stop.MainSpotId, stop.SpectralSpotId })
            {
                foreach (var f in fishData.FishAt(spot))
                {
                    if (!Availability.TimeOk(f, stop.Time)) continue;
                    if (config.Goal == Goal.MissingFish && reader.IsInFishLog(f.ItemId) && !f.Legendary && !f.NeedsIntuition) continue;
                    var hasOcean = f.Baits.Any(b => OceanBaits.Contains(b.BaitId) || b.BaitId == 29717);
                    if (hasOcean && !f.Legendary && !f.NeedsIntuition) continue;
                    foreach (var b in f.Baits)
                    {
                        if (SyneyhilBaits.Contains(b.BaitId)) wanted.Add(b.BaitId);
                        else if (!hasOcean && UnbuyableBaits.Contains(b.BaitId)) unbuyable.Add(b.BaitId);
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
        return me != null && Math.Abs(me.Position.X) >= 6.4f && me.Position.Y > 6f;
    }

    private void TickAboard(DateTime now)
    {
        Status = "Boarding the ship";
        if (!ocean.Aboard || CutsceneOrLoading() || objects.LocalPlayer == null)
        {
            if (now - phaseSince > TimeSpan.FromMinutes(3)) Abort("The ship never appeared.");
            return;
        }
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

    private void TickWaitForZone(DateTime now)
    {
        if (!ocean.Aboard) { Enter(VoyagePhase.WaitAshore, now); return; }
        if (ocean.Finished) { Enter(VoyagePhase.Results, now); return; }
        UpdateStats();
        Status = ocean.Zone >= 0 ? $"Waiting for stop {ocean.Zone + 1} to start" : "Waiting for the next stop";
        if (CutsceneOrLoading()) return;
        if (ocean.Fishing && executor.CanAct()) { Enter(VoyagePhase.FishZone, now); return; }
        if (now - phaseSince > TimeSpan.FromMinutes(10)) Abort("The voyage never reached the fishing stage.");
    }

    // ---------------------------------------------------------------------------------------------------- fishing

    private void TickFish(DateTime now)
    {
        if (!ocean.Aboard) { ZoneEnded(); Enter(VoyagePhase.WaitAshore, now); return; }
        if (ocean.Finished) { ZoneEnded(); Enter(VoyagePhase.Results, now); return; }
        if (!ocean.Fishing) { ZoneEnded(); Enter(VoyagePhase.WaitForZone, now); return; }
        if (ocean.Zone != zoneAtEntry) { ZoneEnded(); Enter(VoyagePhase.FishZone, now); return; }
        if (CutsceneOrLoading()) return;
        if (now < nextFishTick) return;
        nextFishTick = now + FishTick;

        executor.Update(now);
        UpdateStats();
        var snap = reader.Read(config.Goal, now);
        if (snap == null) return;
        Snapshot = snap;
        if (now >= nextPlanAt)
        {
            nextPlanAt = now + TimeSpan.FromMilliseconds(500);
            Plan = strategy.Describe(snap);
            Status = Plan;
        }
        if (!executor.CanAct()) return;

        switch (executor.Phase)
        {
            case FishingPhase.Bite:
            {
                var decision = strategy.OnBite(snap, hooks.LastTug, executor.SecondsSinceCast(now), executor.CastBaitOrMoochFish);
                if (executor.Execute(decision, now) == ExecResult.Issued)
                {
                    learner.NoteHook(decision.Kind);
                    DebugLog.Write("{Tug} bite: {Kind} ({Why})", hooks.LastTug, decision.Kind, decision.Why);
                }
                break;
            }
            case FishingPhase.LineInWater:
                if (strategy.ShouldReelIn(snap, executor.SecondsSinceCast(now), executor.CastBaitOrMoochFish, executor.CastInSpectral))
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
                if (result == ExecResult.Issued) DebugLog.Write("{Action}: {Why}", action.GetType().Name, action.Why);
                else if (result is ExecResult.Unavailable or ExecResult.Failed)
                    DebugLog.Throttled($"fish-{action.GetType().Name}-{result}", "{Action} {Result}: {Why}", action.GetType().Name, result, action.Why);
                break;
            }
        }
    }

    private void ZoneEnded()
    {
        UpdateStats();
        try { learner.OnZoneEnd(); }
        catch (Exception ex) { log.Warning(ex, "Learning from the zone failed"); }
        if (ocean.Aboard) DebugLog.Write("Stop {Zone} ended; {Points} points so far", zoneAtEntry + 1, Stats.Points);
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

    private void OnCaught(uint itemId, int amount, bool isLarge)
    {
        if (!OnDeck && phase != VoyagePhase.FishZone) return;
        Stats.Catches += Math.Max(1, amount);
        if (gameData.FishOf(itemId) is { Legendary: true } meta)
        {
            Stats.BlueFish++;
            Stats.BlueFishNames.Add(meta.Name);
            Info($"Caught a legendary fish: {meta.Name}!");
        }
    }

    // ----------------------------------------------------------------------------------------------------- results

    private void TickResults(DateTime now)
    {
        Status = "Closing the results";
        UpdateStats();
        var exp = ocean.ResultExperience();
        if (exp > 0) Stats.Exp = exp;
        var points = ocean.ResultPoints();
        if (points > 0) Stats.Points = Math.Max(Stats.Points, points);
        if (!ocean.Aboard) { Enter(VoyagePhase.WaitAshore, now); return; }
        var addon = ui.Ready("IKDResult");
        if (addon != null)
        {
            resultsClosed = true;
            if (now - lastClose > TimeSpan.FromSeconds(1))
            {
                addon->Close(true);
                lastClose = now;
            }
        }
        else if (resultsClosed || now - phaseSince > TimeSpan.FromSeconds(25))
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
        Enter(mode == Mode.Full ? VoyagePhase.Desynth : VoyagePhase.HandBack, now);
    }

    // ---------------------------------------------------------------------------------------------- hand-back / end

    private void HandBackNow()
    {
        if (turnedOffAutoHook)
        {
            turnedOffAutoHook = false;
            if (autoHook.TrySetEnabled(true)) Info("Switched AutoHook back on.");
            else Warn("Couldn't switch AutoHook back on.");
        }
        if (holdsAutomator)
        {
            holdsAutomator = false;
            if (automator.TryResume()) Info("Resumed Automator.");
            else Warn("Couldn't resume Automator; resume it yourself.");
        }
    }

    private void Finish(DateTime now)
    {
        if (phase != VoyagePhase.Aborting && Stats.Catches + Stats.Points > 0)
            Info($"Voyage done. {Stats.Summary()}.");
        LastStats = Stats;
        phase = VoyagePhase.Idle;
        run = null;
        Status = "Idle";
        Plan = "";
        Snapshot = null;
        StateChanged?.Invoke(PhaseName);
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
                    abortStage = 1;
                    phaseSince = now;
                    if (switchedGearset && config.RestoreGearset && previousGearset >= 0 && !ocean.Aboard && mode == Mode.Full)
                    {
                        Status = "Restoring the gearset";
                        Begin(GearsetRun.Restore(readiness, Add, previousGearset), now);
                    }
                    else abortStage = 2;
                }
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
                HandBackNow();
                Finish(now);
                break;
        }
    }

    // ------------------------------------------------------------------------------------------------------ logging

    private void Add(LogLevel level, string message) => activity.Add(level, message);
    private void Info(string message) => activity.Add(LogLevel.Info, message);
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
