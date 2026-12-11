using System;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using OceanFisher.Core;
using OceanFisher.Core.Game;
using OceanFisher.Integrations;
using OceanFisher.Windows;

namespace OceanFisher;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/oceanfisher";
    private const string CommandAlias = "/ofish";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public Configuration Configuration { get; }
    public ActivityLog Activity { get; } = new();
    public LifestreamIpc Lifestream { get; }
    public VnavmeshIpc Vnavmesh { get; }
    public AutomatorClient Automator { get; }
    public AutoHookClient AutoHook { get; }
    public GameUi GameUi { get; }
    public string Version { get; }

    private readonly WindowSystem windowSystem = new("OceanFisher");
    private readonly MainWindow mainWindow;
    private readonly VoyageOverlay overlay;

    public Plugin()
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
        Vnavmesh = new VnavmeshIpc(PluginInterface, Log);
        Automator = new AutomatorClient(PluginInterface, Log);
        AutoHook = new AutoHookClient(PluginInterface, Log);
        GameUi = new GameUi(GameGui);

        mainWindow = new MainWindow(this);
        overlay = new VoyageOverlay(this);
        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(overlay);

        var help = new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Ocean Fisher. Subcommands: go, stop, fish, auto on|off.",
        };
        CommandManager.AddHandler(CommandName, help);
        CommandManager.AddHandler(CommandAlias, new CommandInfo(OnCommand) { HelpMessage = help.HelpMessage });

        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += OpenMainWindow;
        PluginInterface.UiBuilder.OpenConfigUi += OpenMainWindow;
        Framework.Update += OnUpdate;
    }

    public void SaveConfig() => Configuration.Save();

    public void OpenMainWindow() => mainWindow.IsOpen = true;

    private void OnUpdate(IFramework framework)
    {
        // Nothing yet: the voyage runner and scheduler hook in here.
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            OpenMainWindow();
            return;
        }
        switch (parts[0].ToLowerInvariant())
        {
            case "go":
            case "stop":
            case "fish":
            case "auto":
                Activity.Add(LogLevel.Info, $"/{command.TrimStart('/')} {args.Trim()}: not implemented yet.");
                break;
            default:
                OpenMainWindow();
                break;
        }
    }

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMainWindow;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenMainWindow;
        CommandManager.RemoveHandler(CommandName);
        CommandManager.RemoveHandler(CommandAlias);
        windowSystem.RemoveAllWindows();
        Automator.Dispose();
    }
}
