using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace OceanFisher.Integrations;

/// <summary>
/// Ocean Fisher's own IPC, for other plugins: <c>OceanFisher.IsBusy</c> (a voyage is under way),
/// <c>OceanFisher.GetState</c> (the phase, as text), <c>OceanFisher.NextVoyageUnix</c> (boarding start of the next
/// voyage we'd join, 0 when unknown), <c>OceanFisher.Start</c> and <c>OceanFisher.Stop</c> (true when it took),
/// and the event <c>OceanFisher.StateChanged(string state)</c>. The plugin supplies what each answers.
/// </summary>
public sealed class OceanFisherIpc : IDisposable
{
    private readonly ICallGateProvider<bool> isBusy;
    private readonly ICallGateProvider<string> getState;
    private readonly ICallGateProvider<long> nextVoyageUnix;
    private readonly ICallGateProvider<bool> start;
    private readonly ICallGateProvider<bool> stop;
    private readonly ICallGateProvider<string, object> stateChanged;
    private readonly IPluginLog log;
    private bool registered;

    public OceanFisherIpc(IDalamudPluginInterface pi, IPluginLog log, Func<bool> isBusy, Func<string> getState,
        Func<long> nextVoyageUnix, Func<bool> start, Func<bool> stop)
    {
        this.log = log;
        this.isBusy = pi.GetIpcProvider<bool>("OceanFisher.IsBusy");
        this.getState = pi.GetIpcProvider<string>("OceanFisher.GetState");
        this.nextVoyageUnix = pi.GetIpcProvider<long>("OceanFisher.NextVoyageUnix");
        this.start = pi.GetIpcProvider<bool>("OceanFisher.Start");
        this.stop = pi.GetIpcProvider<bool>("OceanFisher.Stop");
        stateChanged = pi.GetIpcProvider<string, object>("OceanFisher.StateChanged");
        try
        {
            this.isBusy.RegisterFunc(() => Safe(isBusy, false));
            this.getState.RegisterFunc(() => Safe(getState, "Unknown"));
            this.nextVoyageUnix.RegisterFunc(() => Safe(nextVoyageUnix, 0L));
            this.start.RegisterFunc(() => Safe(start, false));
            this.stop.RegisterFunc(() => Safe(stop, false));
            registered = true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Couldn't register Ocean Fisher's IPC");
        }
    }

    /// <summary>Tells subscribers the state changed (call when the phase changes).</summary>
    public void NotifyStateChanged(string state)
    {
        try
        {
            stateChanged.SendMessage(state);
        }
        catch (Exception ex)
        {
            log.Verbose("OceanFisher.StateChanged failed: {Message}", ex.Message);
        }
    }

    public void Dispose()
    {
        if (!registered) return;
        registered = false;
        isBusy.UnregisterFunc();
        getState.UnregisterFunc();
        nextVoyageUnix.UnregisterFunc();
        start.UnregisterFunc();
        stop.UnregisterFunc();
    }

    private T Safe<T>(Func<T> f, T fallback)
    {
        try
        {
            return f();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "An Ocean Fisher IPC call failed");
            return fallback;
        }
    }
}
