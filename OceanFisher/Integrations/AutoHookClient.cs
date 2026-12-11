using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using OceanFisher.Core;

namespace OceanFisher.Integrations;

/// <summary>Client for AutoHook's IPC: switch it off while we fish and back on afterwards. Safe when it is absent.</summary>
public sealed class AutoHookClient
{
    private readonly ICallGateSubscriber<bool> getState;
    private readonly ICallGateSubscriber<bool, object> setState;
    private readonly IPluginLog log;

    public AutoHookClient(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        getState = pi.GetIpcSubscriber<bool>("AutoHook.GetPluginState");
        setState = pi.GetIpcSubscriber<bool, object>("AutoHook.SetPluginState");
    }

    /// <summary>Whether AutoHook is enabled; null when it isn't loaded or doesn't answer.</summary>
    public bool? TryGetEnabled()
    {
        try
        {
            return getState.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Verbose("AutoHook.GetPluginState failed: {Message}", ex.Message);
            DebugLog.Throttled("AutoHook.GetPluginState failed: {Message}", "AutoHook.GetPluginState failed: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Enables or disables AutoHook. False when it isn't loaded or refused.</summary>
    public bool TrySetEnabled(bool enabled)
    {
        try
        {
            setState.InvokeAction(enabled);
            return true;
        }
        catch (Exception ex)
        {
            log.Verbose("AutoHook.SetPluginState failed: {Message}", ex.Message);
            return false;
        }
    }
}
