using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace OceanFisher.Integrations;

/// <summary>
/// AutoRetainer's IPC, only to see that it is at work (a Grand Company delivery Automator asked for, say) and to stop
/// it. Pausing Automator doesn't stop AutoRetainer: on 2026-12-14 a delivery still under way sent our trip to Limsa
/// short of the aetheryte.
/// </summary>
public sealed class AutoRetainerIpc
{
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<object> abortAllTasks;
    private readonly IPluginLog log;

    public AutoRetainerIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        isBusy = pi.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy");
        abortAllTasks = pi.GetIpcSubscriber<object>("AutoRetainer.PluginState.AbortAllTasks");
    }

    /// <summary>AutoRetainer has work queued or under way; false when it isn't loaded or the call fails.</summary>
    public bool IsBusy()
    {
        try
        {
            return isBusy.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Verbose("AutoRetainer IsBusy failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Stops whatever AutoRetainer has queued.</summary>
    public void AbortAllTasks()
    {
        try
        {
            abortAllTasks.InvokeAction();
        }
        catch (Exception ex)
        {
            log.Warning("AutoRetainer AbortAllTasks failed: {Message}", ex.Message);
        }
    }
}
