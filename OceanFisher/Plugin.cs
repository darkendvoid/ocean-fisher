using System;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using OceanFisher.Core;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;
using OceanFisher.Core.Voyages;
using OceanFisher.Integrations;
using OceanFisher.Windows;

namespace OceanFisher;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/oceanfisher";
    private const string CommandAlias = "/ofish";
    private const string ChatTag = "Ocean Fisher";
    private const uint FisherClassJob = 18;
    private static Lumina.Excel.Sheets.ClassJob? fisherJob;

    /// <summary>Fisher's level, or 0 when it can't be read (not logged in).</summary>
    private static int FisherLevel()
    {
        try
        {
            if (!PlayerState.IsLoaded) return 0;
            fisherJob ??= DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(FisherClassJob);
            return fisherJob is { } job ? PlayerState.GetClassJobLevel(job) : 0;
        }
        catch (Exception ex)
        {
            Log.Verbose("Reading the Fisher level failed: {Message}", ex.Message);
            return 0;
        }
    }

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInterop { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public Configuration Configuration { get; }
    public ActivityLog Activity { get; } = new();
    public LifestreamIpc Lifestream { get; }
    public NavigationIpc Navigation { get; }
    public AutomatorClient Automator { get; }
    public AutoHookClient AutoHook { get; }
    public GameUi GameUi { get; }
    public LuminaGameData GameData { get; }
    public FishDatabase FishData { get; }
    public OceanState Ocean { get; }
    public FishingHooks Hooks { get; }
    public FishingStateReader Reader { get; }
    public FishingExecutor Executor { get; }
    public FishLearner Learner { get; }
    public VoyageRunner Runner { get; }
    public VoyageScheduler Scheduler { get; }
    public string Version { get; }

    private readonly NpcScreens screens;
    private readonly PlayerReadiness readiness;
    private readonly AntiAfk antiAfk = new();
    private readonly OceanFisherIpc ipc;
    private readonly WindowSystem windowSystem = new("OceanFisher");
    private readonly MainWindow mainWindow;
    private readonly VoyageOverlay overlay;
    private readonly MiniWindow miniWindow;
    private readonly GameWindows windows;
    private bool overlayShown;
    private bool overlayDismissed;
    private bool disposed;

    public Plugin()
    {
        try
        {
            Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            DebugLog.Init(Log, () => Configuration.DebugLogging);
            Version = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "?";
            Activity.Mirror = (level, message) =>
            {
                if (!Configuration.DebugLogging) return;
                if (level == LogLevel.Error) Log.Error("[Activity] {Message}", message);
                else if (level == LogLevel.Warning) Log.Warning("[Activity] {Message}", message);
                else Log.Information("[Activity] {Message}", message);
            };

            Lifestream = new LifestreamIpc(PluginInterface, Log);
            Navigation = new NavigationIpc(PluginInterface, ClientState, CommandManager, Framework, Log);
            Automator = new AutomatorClient(PluginInterface, Log);
            AutoHook = new AutoHookClient(PluginInterface, Log);
            GameUi = new GameUi(GameGui);
            windows = new GameWindows(GameGui, Condition, Log, DataManager);
            screens = new NpcScreens(GameUi, Condition);
            readiness = new PlayerReadiness(Condition, ObjectTable);

            GameData = new LuminaGameData(DataManager, Log);
            using (var stream = typeof(Plugin).Assembly.GetManifestResourceStream("OceanFisher.Data.ocean-fish.json")
                                ?? throw new InvalidOperationException("The embedded fish data is missing."))
                FishData = FishDatabase.Load(stream);
            Ocean = new OceanState(GameData);
            Hooks = new FishingHooks(GameInterop, Log);
            Reader = new FishingStateReader(ObjectTable, Ocean, Hooks, GameData, FishData);
            Executor = new FishingExecutor(Condition, Ocean, Hooks, Log);
            Learner = new FishLearner(Configuration, FishData, Ocean, Hooks, Activity.Add);
            Runner = new VoyageRunner(Configuration, Activity, Log, Condition, ClientState, ObjectTable, DataManager, Lifestream, Navigation,
                Automator, AutoHook, GameUi, screens, readiness, GameData, FishData, Ocean, Hooks, Reader, Executor, Learner,
                BuildStrategySettings, IsPluginLoaded, message => ChatGui.Print(message, ChatTag), windows, new AutomatorStatus(PluginInterface, Log),
                new AutoRetainerIpc(PluginInterface, Log), ChatGui);
            Scheduler = new VoyageScheduler(Configuration, GameData, FishData, Reader, Runner, Hooks, Condition, ObjectTable,
                BuildStrategySettings, IsPluginLoaded, Activity);
            ipc = new OceanFisherIpc(PluginInterface, Framework, Log, () => Runner.IsBusy, () => Runner.PhaseName,
                () => Scheduler.NextVoyageUnix(), () => StartNext(out _), StopVoyage);
            Runner.StateChanged += ipc.NotifyStateChanged;
            Runner.FisherLevel = FisherLevel;
            Scheduler.FisherLevel = FisherLevel;
            Scheduler.Aboard = () => Ocean.Aboard;

            mainWindow = new MainWindow(this);
            overlay = new VoyageOverlay(this);
            miniWindow = new MiniWindow(this) { IsOpen = Configuration.MainWindowMinimized };
            windowSystem.AddWindow(mainWindow);
            windowSystem.AddWindow(overlay);
            windowSystem.AddWindow(miniWindow);

            var help = new CommandInfo(OnCommand)
            {
                HelpMessage = "Open or close Ocean Fisher. Subcommands: go, stop, pause, fish, auto on|off, help.",
            };
            CommandManager.AddHandler(CommandName, help);
            CommandManager.AddHandler(CommandAlias, new CommandInfo(OnCommand) { HelpMessage = help.HelpMessage });

            PluginInterface.UiBuilder.Draw += windowSystem.Draw;
            PluginInterface.UiBuilder.OpenMainUi += OpenMainWindow;
            PluginInterface.UiBuilder.OpenConfigUi += OpenSettings;
            // The fishing hooks go live last: nothing above can act on a catch before the rest is wired up.
            if (!Hooks.Enable()) Activity.Add(LogLevel.Error, "The fishing hooks couldn't be set up: fishing can't be automated. See /xllog.");
            Framework.Update += OnUpdate;
            if (DebugLog.On) LogEnvironment();
        }
        catch
        {
            // Half-built: give back what was set up (the runner hands Automator / AutoHook back) before the load fails.
            TearDown();
            throw;
        }
    }

    public void SaveConfig()
    {
        saveAt = null;
        Configuration.Save();
    }

    /// <summary>
    /// Saves once the setting has stopped changing for a moment: for number boxes, which change with every key typed.
    /// </summary>
    public void SaveConfigSoon() => saveAt = DateTime.UtcNow + SaveDelay;

    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);
    private DateTime? saveAt;

    private void SaveWhenQuiet()
    {
        if (saveAt is { } at && DateTime.UtcNow >= at) SaveConfig();
    }

    /// <summary>The installer's Open button: open the main window (bringing it back if minimized) and in front.</summary>
    public void OpenMainWindow()
    {
        if (Configuration.MainWindowMinimized) RestoreMainWindow();
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
    }

    /// <summary>The installer's Settings button: the main window on its Settings tab.</summary>
    public void OpenSettings()
    {
        if (Configuration.MainWindowMinimized) RestoreMainWindow();
        mainWindow.OpenSettings();
    }

    /// <summary>The command without arguments: open (or bring back from minimized) or close the main window.</summary>
    private void ToggleMainWindow()
    {
        if (Configuration.MainWindowMinimized) RestoreMainWindow();
        else mainWindow.IsOpen = !mainWindow.IsOpen;
    }

    /// <summary>The main window's minimize button: swap it for the small floating status window.</summary>
    public void MinimizeMainWindow()
    {
        Configuration.MainWindowMinimized = true;
        SaveConfig();
        miniWindow.IsOpen = true;
        mainWindow.IsOpen = false;
    }

    /// <summary>The mini window's restore button: back to the full window.</summary>
    public void RestoreMainWindow()
    {
        Configuration.MainWindowMinimized = false;
        SaveConfig();
        miniWindow.IsOpen = false;
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
    }

    /// <summary>The mini window was closed with its own close button (or by the restore button).</summary>
    public void MiniWindowClosed()
    {
        if (!Configuration.MainWindowMinimized) return;
        Configuration.MainWindowMinimized = false;
        SaveConfig();
    }

    /// <summary>True when the Dalamud plugin with this internal name is installed and loaded.</summary>
    public static bool IsPluginLoaded(string internalName)
    {
        try
        {
            return PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The strategy's knobs from the settings.</summary>
    public StrategySettings BuildStrategySettings() => new()
    {
        UseDoubleHook = Configuration.UseDoubleHook,
        UseTripleHook = Configuration.UseTripleHook,
        UseIdenticalCast = Configuration.UseIdenticalCast,
        UseMakeshiftBait = Configuration.UseMakeshiftBait,
        UsePrizeCatch = Configuration.UsePrizeCatch,
        UseChum = Configuration.UseChum,
        UseThaliaksFavor = Configuration.UseThaliaksFavor,
        UseCordials = Configuration.UseCordials,
        ChaseBlueFishInPointsMode = Configuration.ChaseBlueFishInPointsMode,
        FishForSpectralCurrent = Configuration.FishForSpectralCurrent,
        TripleHookMinValue = Configuration.TripleHookMinValue,
        DoubleHookMinValue = Configuration.DoubleHookMinValue,
    };

    /// <summary>Starts the next suitable voyage now (or fishes the one we're on). False, with why, when it can't.</summary>
    public bool StartNext(out string error)
    {
        error = "";
        try
        {
            if (Runner.IsBusy)
            {
                error = "A voyage is already under way.";
            }
            else if (Ocean.Aboard)
            {
                if (Runner.StartOnDeck(out error)) return true;
            }
            else if (Scheduler.Pick() is { } voyage)
            {
                if (Runner.Start(voyage, out error)) return true;
            }
            else
            {
                error = "No suitable voyage is open or coming up (check the goal and line in Settings).";
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Starting a voyage failed");
            error = ex.Message;
        }
        Activity.Add(LogLevel.Warning, error);
        return false;
    }

    /// <summary>Starts only the on-deck part (for a voyage boarded by hand).</summary>
    public bool StartOnDeck()
    {
        if (Runner.StartOnDeck(out var error)) return true;
        Activity.Add(LogLevel.Warning, error);
        return false;
    }

    /// <summary>Stops the voyage under way. False when there was none.</summary>
    public bool StopVoyage()
    {
        if (!Runner.IsBusy) return false;
        Runner.Stop();
        return true;
    }

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.Now;
        try
        {
            Ocean.Update(now);
            readiness.Track(now);
            Runner.Update(now);
            Scheduler.Update(now);
            if (Runner.IsBusy && Configuration.PreventAfk) antiAfk.Tick(now);
            UpdateOverlay();
            SaveWhenQuiet();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ocean Fisher's update failed");
        }
        try
        {
            ipc.Tick();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ocean Fisher's IPC update failed");
        }
    }

    /// <summary>Shows the overlay aboard; a close by the user sticks for the rest of that voyage.</summary>
    private void UpdateOverlay()
    {
        if (overlayShown && !overlay.IsOpen) overlayDismissed = true;
        if (!Runner.IsBusy) overlayDismissed = false;
        overlay.IsOpen = overlayShown = Configuration.ShowOverlay && Runner.OnDeck && !overlayDismissed && !miniWindow.IsOpen;
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            ToggleMainWindow();
            return;
        }
        switch (parts[0].ToLowerInvariant())
        {
            case "go":
                if (StartNext(out _)) ChatGui.Print("Starting.", ChatTag);
                break;
            case "stop":
                if (StopVoyage()) ChatGui.Print("Stopping.", ChatTag);
                else ChatGui.PrintError("No voyage is under way.", ChatTag);
                break;
            case "pause":
                if (!Runner.Paused && !Runner.CanPause) ChatGui.PrintError("Pausing is only possible aboard a voyage the plugin is fishing.", ChatTag);
                else ChatGui.Print(Runner.TogglePause() ? "Paused." : "Resumed.", ChatTag);
                break;
            case "fish":
                if (StartOnDeck()) ChatGui.Print("Fishing from here.", ChatTag);
                break;
            case "auto":
                var want = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
                Configuration.AutoJoin = want switch
                {
                    "on" or "true" or "1" => true,
                    "off" or "false" or "0" => false,
                    _ => !Configuration.AutoJoin,
                };
                SaveConfig();
                ChatGui.Print($"Auto-join is {(Configuration.AutoJoin ? "on" : "off")}.", ChatTag);
                break;
            case "help":
                ChatGui.Print("/oceanfisher: open or close the window. go: start the next voyage now. stop: stop and hand everything back. " +
                              "pause: pause or resume fishing aboard. fish: fish the voyage you boarded by hand. auto on|off: join voyages automatically.", ChatTag);
                break;
            default:
                ChatGui.PrintError($"Unknown option \"{parts[0]}\". Use {CommandName}, or {CommandName} go | stop | pause | fish | auto on|off | help.", ChatTag);
                break;
        }
    }

    private void LogEnvironment()
    {
        try
        {
            var plugins = PluginInterface.InstalledPlugins.Where(p => p.IsLoaded).OrderBy(p => p.InternalName)
                .Select(p => $"{p.InternalName} {p.Version}");
            DebugLog.Write("Ocean Fisher {Version}, Dalamud API {Api}; plugins loaded: {Plugins}", Version,
                PluginInterface.Manifest.DalamudApiLevel, string.Join(", ", plugins));
            DebugLog.Write("Game state: {State}", GameSnapshot.Describe(Condition, ClientState, ObjectTable, DataManager));
        }
        catch (Exception ex)
        {
            DebugLog.Write(ex, "Writing the environment to the log failed");
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        TearDown();
    }

    /// <summary>
    /// Takes everything down, each step on its own so one failing can't skip the rest. The runner goes first (it hands
    /// Automator and AutoHook back and reports Idle), then the IPC (which sends that Idle), then the hooks.
    /// </summary>
    private void TearDown()
    {
        Step("framework update", () => Framework.Update -= OnUpdate);
        Step("UI", () =>
        {
            PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
            PluginInterface.UiBuilder.OpenMainUi -= OpenMainWindow;
            PluginInterface.UiBuilder.OpenConfigUi -= OpenSettings;
        });
        // A change still waiting to be saved isn't lost on unload.
        Step("settings", () =>
        {
            if (saveAt != null) SaveConfig();
        });
        Step("commands", () =>
        {
            CommandManager.RemoveHandler(CommandName);
            CommandManager.RemoveHandler(CommandAlias);
        });
        Step("windows", () => windowSystem.RemoveAllWindows());
        Step("voyage runner", () => Runner?.Dispose());
        Step("IPC", () =>
        {
            if (ipc == null) return;
            Runner.StateChanged -= ipc.NotifyStateChanged;
            ipc.Dispose();
        });
        Step("learner", () => Learner?.Dispose());
        Step("executor", () => Executor?.Dispose());
        Step("reader", () => Reader?.Dispose());
        Step("fishing hooks", () => Hooks?.Dispose());
        Step("Automator client", () => Automator?.Dispose());
    }

    private static void Step(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log?.Warning(ex, "Unloading: {What} failed", what);
        }
    }
}
