using System;
using System.Collections.Concurrent;
using System.Threading;
using Dalamud.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace OceanFisher.Integrations;

/// <summary>
/// Ocean Fisher's own IPC, for other plugins: <c>OceanFisher.IsBusy</c> (a voyage is under way),
/// <c>OceanFisher.GetState</c> (the phase, as text), <c>OceanFisher.NextVoyageUnix</c> (boarding start of the next
/// voyage we'd join, 0 when unknown), <c>OceanFisher.Start</c> and <c>OceanFisher.Stop</c> (true when it took),
/// and the event <c>OceanFisher.StateChanged(string state)</c>. The plugin supplies what each answers.
/// Other plugins may call from any thread: Start and Stop run on the game thread (directly when already on it, else
/// on the next framework update, with a bounded wait), the getters answer from values cached every framework tick
/// (<see cref="Tick"/>), and StateChanged is queued and sent on the next tick, never from inside the change.
/// </summary>
public sealed class OceanFisherIpc : IDisposable
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);

    private readonly ICallGateProvider<bool> isBusy;
    private readonly ICallGateProvider<string> getState;
    private readonly ICallGateProvider<long> nextVoyageUnix;
    private readonly ICallGateProvider<bool> start;
    private readonly ICallGateProvider<bool> stop;
    private readonly ICallGateProvider<string, object> stateChanged;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly Func<bool> readBusy;
    private readonly Func<string> readState;
    private readonly Func<long> readNext;
    private readonly ConcurrentQueue<string> pending = new();
    private volatile bool cachedBusy;
    private volatile string cachedState = "Idle";
    private long cachedNext;
    private bool registered;
    private volatile bool disposed;

    public OceanFisherIpc(IDalamudPluginInterface pi, IFramework framework, IPluginLog log, Func<bool> isBusy, Func<string> getState,
        Func<long> nextVoyageUnix, Func<bool> start, Func<bool> stop)
    {
        this.framework = framework;
        this.log = log;
        readBusy = isBusy;
        readState = getState;
        readNext = nextVoyageUnix;
        this.isBusy = pi.GetIpcProvider<bool>("OceanFisher.IsBusy");
        this.getState = pi.GetIpcProvider<string>("OceanFisher.GetState");
        this.nextVoyageUnix = pi.GetIpcProvider<long>("OceanFisher.NextVoyageUnix");
        this.start = pi.GetIpcProvider<bool>("OceanFisher.Start");
        this.stop = pi.GetIpcProvider<bool>("OceanFisher.Stop");
        stateChanged = pi.GetIpcProvider<string, object>("OceanFisher.StateChanged");
        Tick();
        try
        {
            this.isBusy.RegisterFunc(() => cachedBusy);
            this.getState.RegisterFunc(() => cachedState);
            this.nextVoyageUnix.RegisterFunc(() => Interlocked.Read(ref cachedNext));
            this.start.RegisterFunc(() => OnGameThread(start));
            this.stop.RegisterFunc(() => OnGameThread(stop));
            registered = true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Couldn't register Ocean Fisher's IPC");
        }
    }

    /// <summary>Call every framework update: refreshes what the getters answer and sends the queued StateChanged messages.</summary>
    public void Tick()
    {
        try
        {
            cachedBusy = readBusy();
            cachedState = readState();
            Interlocked.Exchange(ref cachedNext, readNext());
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Refreshing Ocean Fisher's IPC values failed");
        }
        Flush();
    }

    /// <summary>Queues a state change for the next tick (call when the phase changes; safe to call from inside it).</summary>
    public void NotifyStateChanged(string state)
    {
        if (!disposed) pending.Enqueue(state);
    }

    private void Flush()
    {
        while (pending.TryDequeue(out var state))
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
    }

    public void Dispose()
    {
        // What's still queued (the Idle after a stop on unload) goes out now: there's no next tick for it.
        try { Flush(); } catch { /* unloading */ }
        disposed = true;
        if (!registered) return;
        registered = false;
        isBusy.UnregisterFunc();
        getState.UnregisterFunc();
        nextVoyageUnix.UnregisterFunc();
        start.UnregisterFunc();
        stop.UnregisterFunc();
    }

    /// <summary>
    /// Runs the call on the game thread: directly when the caller already is on it (a framework update, or another
    /// plugin's window drawn on that thread), otherwise queued for the next framework update. The wait is bounded so a
    /// caller the game thread is waiting on isn't stuck.
    /// </summary>
    private bool OnGameThread(Func<bool> action)
    {
        try
        {
            if (disposed) return false;
            if (ThreadSafety.IsMainThread) return action();
            var task = framework.RunOnFrameworkThread(action);
            if (task.Wait(CallTimeout)) return task.Result;
            log.Warning("An IPC call from another plugin waited over {Seconds} s for the game thread; it may still happen", CallTimeout.TotalSeconds);
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "An Ocean Fisher IPC call failed");
            return false;
        }
    }
}
