using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace OceanFisher.Core.Voyages;

/// <summary>
/// Reads Automator's one-line status (<c>Automator.GetStatus</c>), which says why it is paused ("Paused: Waiting for
/// AutoRetainer"). Kept here, next to the runner that needs it; null when Automator isn't loaded.
/// </summary>
public sealed class AutomatorStatus
{
    private readonly ICallGateSubscriber<string> getStatus;
    private readonly IPluginLog log;

    public AutomatorStatus(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        getStatus = pi.GetIpcSubscriber<string>("Automator.GetStatus");
    }

    public string? Read()
    {
        try
        {
            return getStatus.InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Verbose("Automator.GetStatus failed: {Message}", ex.Message);
            return null;
        }
    }
}
