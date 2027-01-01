using System;
using System.Numerics;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Game;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Finds an NPC by base id (walking to the known spot until they're loaded), walks up to them, interacts and
/// clicks through the dialogue until <c>windowUp</c> says the window wanted is open. Done then, with the window
/// left open.
/// </summary>
public sealed class TalkToNpcRun : IStepRun
{
    private readonly NpcContact contact;
    private readonly Func<bool> windowUp;
    private bool done;
    private bool failed;

    public TalkToNpcRun(uint npcBaseId, string npcName, Vector3 position, Func<bool> windowUp, NavigationIpc navigation, IObjectTable objects,
        NpcScreens screens)
    {
        contact = new NpcContact(npcBaseId, npcName, position, navigation, objects, screens);
        this.windowUp = windowUp;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        done = failed = false;
        Message = null;
        if (windowUp())
        {
            done = true;
            return;
        }
        contact.Begin(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        switch (contact.Tick(now, windowUp))
        {
            case ContactResult.Opened:
                done = true;
                return StepOutcome.Done;
            case ContactResult.Failed:
                failed = true;
                Message = contact.Message;
                return StepOutcome.Failed;
            default:
                Status = contact.Status;
                return StepOutcome.Running;
        }
    }

    public void Pause() => contact.Stop();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => contact.Stop();
}
