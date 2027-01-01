using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using OceanFisher.Core.Game;
using OceanFisher.Integrations;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace OceanFisher.Core.Runs;

public enum ContactResult { Working, Opened, Failed }

/// <summary>
/// Gets to an NPC by its base id and talks to them until a window the caller is waiting for is up: finds them in
/// the object table (walking towards the known spot until they load), walks up to interact range, interacts
/// (again, a few times), and clicks through dialogue. Tick-driven; used by the NPC runs.
/// </summary>
public sealed unsafe class NpcContact
{
    private const float InteractRange = 4f;
    private const int MaxInteractTries = 4;
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    private enum Phase { Locate, Approach, Interact }

    private readonly uint npcId;
    private readonly string name;
    private readonly Vector3 hint;
    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly NpcScreens screens;
    private readonly Walker walker;
    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private int tries;
    private bool interacted;
    private IGameObject? npc;

    public NpcContact(uint npcId, string name, Vector3 hint, NavigationIpc navigation, IObjectTable objects, NpcScreens screens)
    {
        this.npcId = npcId;
        this.name = name;
        this.hint = hint;
        this.navigation = navigation;
        this.objects = objects;
        this.screens = screens;
        walker = new Walker(navigation, objects);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>The NPC once found (null before).</summary>
    public IGameObject? Npc => npc;

    public void Begin(DateTime now)
    {
        Message = null;
        npc = null;
        tries = 0;
        interacted = false;
        Enter(Phase.Locate, now);
    }

    public void Stop() => navigation.StopMoving();

    /// <summary>Restarts the talking (the NPC's windows closed without what was wanted).</summary>
    public void TalkAgain(DateTime now)
    {
        tries = 0;
        interacted = false;
        Enter(Phase.Interact, now);
    }

    public ContactResult Tick(DateTime now, Func<bool> windowUp)
    {
        // Only a window that came up after we talked counts (one already on screen is somebody else's).
        if (interacted && windowUp()) return ContactResult.Opened;
        var me = objects.LocalPlayer;
        if (me == null) return ContactResult.Working;
        if (phase != Phase.Interact && now < nextAction) return ContactResult.Working;

        switch (phase)
        {
            case Phase.Locate:
            {
                npc = Find(me.Position);
                if (npc != null)
                {
                    Enter(Phase.Approach, now);
                    return ContactResult.Working;
                }
                var distance = Vector3.Distance(me.Position, hint);
                Status = $"Walking to {name} ({distance:0} y)";
                if (distance < 8 && now - phaseSince > TimeSpan.FromSeconds(5))
                    return Fail($"{name} isn't where the game data puts them.");
                var result = walker.Tick(now, hint, 3f, WalkTimeout, name);
                if (result == WalkResult.Failed) return Fail(walker.Message ?? $"Couldn't get to {name}.");
                if (result == WalkResult.Walking && walker.Status.Length > 0) Status = walker.Status;
                return ContactResult.Working;
            }

            case Phase.Approach:
            {
                npc = Find(me.Position) ?? npc;
                if (npc == null)
                {
                    Enter(Phase.Locate, now);
                    return ContactResult.Working;
                }
                var distance = Vector3.Distance(me.Position, npc.Position);
                if (distance <= InteractRange)
                {
                    navigation.StopMoving();
                    tries = 0;
                    Enter(Phase.Interact, now);
                    nextAction = now + TimeSpan.FromMilliseconds(500);
                    return ContactResult.Working;
                }
                var result = walker.Tick(now, npc.Position, InteractRange - 1.5f, WalkTimeout, name);
                if (result == WalkResult.Failed) return Fail(walker.Message ?? $"Couldn't get to {name}.");
                Status = walker.Status;
                return ContactResult.Working;
            }

            default: // Interact
            {
                Status = $"Talking to {name}";
                if (now - phaseSince > OpenTimeout) return Fail($"{name}'s window didn't open.");
                if (screens.AdvanceTalk(now)) return ContactResult.Working;
                if (now < nextAction) return ContactResult.Working;
                if (screens.InEvent)
                {
                    nextAction = now + TimeSpan.FromMilliseconds(300);
                    return ContactResult.Working;
                }
                if (tries >= MaxInteractTries) return Fail($"{name} didn't answer.");
                // Look the NPC up again: the object may have been recycled since we found it.
                var fresh = Find(me.Position);
                if (fresh == null || !fresh.IsValid())
                {
                    npc = null;
                    Enter(Phase.Locate, now);
                    return ContactResult.Working;
                }
                npc = fresh;
                if (Vector3.Distance(me.Position, npc.Position) > InteractRange + 1f)
                {
                    Enter(Phase.Approach, now);
                    return ContactResult.Working;
                }
                tries++;
                interacted = true;
                TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)npc.Address, false);
                nextAction = now + TimeSpan.FromSeconds(2);
                return ContactResult.Working;
            }
        }
    }

    private IGameObject? Find(Vector3 from)
        => objects.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && o.BaseId == npcId)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, from))
            .FirstOrDefault();

    private ContactResult Fail(string message)
    {
        Message = message;
        navigation.StopMoving();
        return ContactResult.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = DateTime.MinValue;
        // The walk's clock starts when we start heading somewhere (not when the NPC loads in).
        if (next is Phase.Locate or Phase.Approach) walker.Begin(now);
    }
}
