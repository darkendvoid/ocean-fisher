using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using OceanFisher.Core;

namespace OceanFisher.Integrations;

/// <summary>
/// Client for Automator's IPC: pause it before a voyage and resume it afterwards. Every call is guarded; with
/// Automator absent the answers are "not available" (false / null) and nothing throws.
/// </summary>
public sealed class AutomatorClient : IDisposable
{
    private readonly ICallGateSubscriber<string> getState;
    private readonly ICallGateSubscriber<bool> pause;
    private readonly ICallGateSubscriber<bool> resume;
    private readonly ICallGateSubscriber<string, string, object> stateChanged;
    private readonly IPluginLog log;
    private bool subscribed;

    public AutomatorClient(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        getState = pi.GetIpcSubscriber<string>("Automator.GetState");
        pause = pi.GetIpcSubscriber<bool>("Automator.Pause");
        resume = pi.GetIpcSubscriber<bool>("Automator.Resume");
        stateChanged = pi.GetIpcSubscriber<string, string, object>("Automator.StateChanged");
        try
        {
            stateChanged.Subscribe(OnStateChanged);
            subscribed = true;
        }
        catch (Exception ex)
        {
            log.Verbose("Automator.StateChanged subscribe failed: {Message}", ex.Message);
        }
    }

    /// <summary>Raised with (state, reason) when Automator's state changes: "Idle", "Running" or "Paused".</summary>
    public event Action<string, string>? StateChanged;

    /// <summary>"Idle", "Running" or "Paused"; null when Automator isn't loaded or doesn't answer.</summary>
    public string? State
    {
        get
        {
            try
            {
                return getState.InvokeFunc();
            }
            catch (Exception ex)
            {
                log.Verbose("Automator.GetState failed: {Message}", ex.Message);
                DebugLog.Throttled("Automator.GetState failed: {Message}", "Automator.GetState failed: {Message}", ex.Message);
                return null;
            }
        }
    }

    /// <summary>Pauses Automator. True when it is paused afterwards; false when it's absent or refused.</summary>
    public bool TryPause()
    {
        try
        {
            return pause.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Verbose("Automator.Pause failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Resumes Automator. True when it is running afterwards; false when it's absent or refused.</summary>
    public bool TryResume()
    {
        try
        {
            return resume.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Verbose("Automator.Resume failed: {Message}", ex.Message);
            return false;
        }
    }

    private void OnStateChanged(string state, string reason)
    {
        try
        {
            StateChanged?.Invoke(state, reason);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Automator.StateChanged handler failed");
        }
    }

    public void Dispose()
    {
        if (!subscribed) return;
        subscribed = false;
        try
        {
            stateChanged.Unsubscribe(OnStateChanged);
        }
        catch (Exception ex)
        {
            log.Verbose("Automator.StateChanged unsubscribe failed: {Message}", ex.Message);
        }
    }
}
