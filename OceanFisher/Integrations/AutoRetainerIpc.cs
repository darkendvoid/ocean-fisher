using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace OceanFisher.Integrations;

/// <summary>
/// AutoRetainer's IPC, only to see that it is at work (a Grand Company delivery Automator asked for, say) or has multi
/// mode on, and to stop it. Pausing Automator doesn't stop AutoRetainer: on 2026-12-14 a delivery still under way sent our trip to Limsa
/// short of the aetheryte.
/// </summary>
public sealed class AutoRetainerIpc
{
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<bool> multiModeEnabled;
    private readonly ICallGateSubscriber<object> abortAllTasks;
    private readonly IPluginLog log;

    public AutoRetainerIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        isBusy = pi.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy");
        multiModeEnabled = pi.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled");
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

    /// <summary>
    /// AutoRetainer's Multi Mode box; false when it isn't loaded or the call fails. <see cref="IsBusy"/> doesn't
    /// cover it (4.6.2.37: task queue, Grand Company hand-in, Lifestream), so between its tasks only this says that
    /// it may take the character again.
    /// </summary>
    public bool MultiModeEnabled()
    {
        try
        {
            return multiModeEnabled.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Verbose("AutoRetainer GetMultiModeEnabled failed: {Message}", ex.Message);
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
