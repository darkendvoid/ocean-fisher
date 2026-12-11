using OceanFisher.Core;
using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace OceanFisher.Integrations;

/// <summary>Lifestream's IPC: run one of its travel commands and watch it finish.</summary>
public sealed class LifestreamIpc
{
    public const string InternalName = "Lifestream";

    private readonly ICallGateSubscriber<string, object> executeCommand;
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<object> abort;
    private readonly ICallGateSubscriber<uint, byte, bool> teleport;
    private readonly ICallGateSubscriber<uint, bool> aethernetByPlaceName;
    private readonly IPluginLog log;

    public LifestreamIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        executeCommand = pi.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
        isBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        abort = pi.GetIpcSubscriber<object>("Lifestream.Abort");
        teleport = pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
        aethernetByPlaceName = pi.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportByPlaceNameId");
    }

    /// <summary>Runs a <c>/li</c> command, e.g. "auto". Returns false when Lifestream didn't take it.</summary>
    public bool Execute(string arguments)
    {
        try
        {
            executeCommand.InvokeAction(arguments);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.ExecuteCommand failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Teleports to an attuned aetheryte (Aetheryte sheet row). False when it couldn't.</summary>
    public bool Teleport(uint aetheryteId)
    {
        try
        {
            return teleport.InvokeFunc(aetheryteId, 0);
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.Teleport failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Takes the aethernet to the shard named by <paramref name="placeNameId"/> (PlaceName sheet). Only works
    /// standing at an aetheryte of the same city. False when Lifestream didn't take it.
    /// </summary>
    public bool AethernetTo(uint placeNameId)
    {
        try
        {
            return aethernetByPlaceName.InvokeFunc(placeNameId);
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.AethernetTeleportByPlaceNameId failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Travelling, or with tasks queued; null when Lifestream doesn't answer.</summary>
    public bool? Busy
    {
        get
        {
            try
            {
                return isBusy.InvokeFunc();
            }
            catch (Exception ex)
            {
                log.Verbose("Lifestream.IsBusy failed: {Message}", ex.Message);
                DebugLog.Throttled("Lifestream.IsBusy failed: {Message}", "Lifestream.IsBusy failed: {Message}", ex.Message);
                return null;
            }
        }
    }

    public void Abort()
    {
        try
        {
            abort.InvokeAction();
        }
        catch (Exception ex)
        {
            log.Verbose("Lifestream.Abort failed: {Message}", ex.Message);
            DebugLog.Throttled("Lifestream.Abort failed: {Message}", "Lifestream.Abort failed: {Message}", ex.Message);
        }
    }
}
