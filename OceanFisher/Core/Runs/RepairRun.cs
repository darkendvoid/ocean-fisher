using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Repairs the equipped gear when any of it is below a threshold: with Repair All in the self-repair window (Dark
/// Matter) when the crafter levels and the Dark Matter in the bags cover it, otherwise at an NPC mender (the bait
/// merchant). Self-repair that leaves an item worn falls back on the mender too. Ends Done when nothing needed it.
/// </summary>
public sealed unsafe class RepairRun : IStepRun
{
    private const uint RepairGeneralAction = 6;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RepairTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(15);

    private enum Phase { SelfOpen, Talk, Menu, RepairAll, Confirm, Wait, Close, Leave }

    private readonly int threshold;
    private readonly GameUi ui;
    private readonly NpcScreens screens;
    private readonly IDataManager data;
    private readonly Action<LogLevel, string> log;
    private readonly NpcContact contact;
    private readonly string npcName;

    private Phase phase;
    private bool atNpc;
    private DateTime phaseSince;
    private DateTime nextAction;
    private bool done, failed, warned;

    public RepairRun(int threshold, uint npcBaseId, string npcName, Vector3 npcPosition, GameUi ui, NpcScreens screens,
        NavigationIpc navigation, IObjectTable objects, IDataManager data, Action<LogLevel, string> log)
    {
        this.threshold = threshold;
        this.ui = ui;
        this.screens = screens;
        this.data = data;
        this.log = log;
        this.npcName = npcName;
        contact = new NpcContact(npcBaseId, npcName, npcPosition, navigation, objects, screens);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        done = failed = warned = false;
        Message = null;
        atNpc = false;
        var gear = GearReader.Equipped(data);
        var worn = RepairPlanner.Worn(gear, threshold);
        if (worn.Count == 0)
        {
            done = true;
            Message = $"Gear is at {threshold}% or better: no repair needed.";
            return;
        }
        log(LogLevel.Info, $"Gear below {threshold}%: {string.Join(", ", worn.Select(g => $"{g.Name} {g.Percent:0}%"))}. Repairing.");
        var blocker = RepairPlanner.SelfRepairBlocker(gear, threshold, GearReader.DarkMatter(data), g => GearReader.GradeName(data, g));
        if (blocker == null)
        {
            Status = "Self-repair: opening the Repair window";
            Enter(Phase.SelfOpen, now);
            return;
        }
        GoToNpc(now, $"Can't self-repair ({blocker}): repairing at {npcName} instead.");
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return warned ? StepOutcome.DoneWithWarning : StepOutcome.Done;
        if (now < nextAction) return StepOutcome.Running;

        switch (phase)
        {
            case Phase.SelfOpen:
            {
                if (ui.Ready("Repair") != null) { Enter(Phase.RepairAll, now); break; }
                if (now - phaseSince > OpenTimeout) { GoToNpc(now, $"The Repair window didn't open: repairing at {npcName} instead."); break; }
                var am = ActionManager.Instance();
                if (am != null) am->UseAction(ActionType.GeneralAction, RepairGeneralAction);
                nextAction = now + TimeSpan.FromSeconds(2);
                break;
            }

            case Phase.Talk:
                switch (contact.Tick(now, () => ui.Ready("Repair") != null || screens.Menu() != null))
                {
                    case ContactResult.Failed:
                        return Finish(contact.Message ?? $"Couldn't reach {npcName} to repair.", warning: true);
                    case ContactResult.Opened:
                        Enter(Phase.Menu, now);
                        break;
                    default:
                        Status = contact.Status;
                        break;
                }
                break;

            case Phase.Menu:
            {
                Status = $"Asking {npcName} for repairs";
                if (ui.Ready("Repair") != null) { Enter(Phase.RepairAll, now); break; }
                if (screens.AdvanceTalk(now)) break;
                if (screens.Menu() is { } menu)
                {
                    var pick = menu.Entries.FindIndex(e => e.Contains("repair", StringComparison.OrdinalIgnoreCase));
                    if (pick < 0)
                    {
                        Warn($"{npcName}'s menu has no repairs (it offers: {string.Join(" | ", menu.Entries)})");
                        Enter(Phase.Leave, now);
                        break;
                    }
                    GameUi.Fire(menu.Addon.Value, pick);
                    nextAction = now + TimeSpan.FromMilliseconds(700);
                    break;
                }
                if (now - phaseSince > OpenTimeout)
                {
                    Warn($"{npcName}'s Repair window didn't open");
                    Enter(Phase.Leave, now);
                }
                break;
            }

            case Phase.RepairAll:
            {
                Status = atNpc ? $"Repairing at {npcName}" : "Self-repair: Repair All";
                var addon = (AddonRepair*)ui.Ready("Repair");
                if (addon == null) { Enter(Phase.Wait, now); break; }
                // Repair All repairs what the window shows: it must be the equipped gear, or self-repair would spend
                // Dark Matter on the armoury chest instead.
                var shown = Shown(addon);
                if (shown != null && !shown.Contains("Equipped", StringComparison.OrdinalIgnoreCase))
                {
                    CloseWindow();
                    if (!atNpc) GoToNpc(now, $"The Repair window shows \"{shown}\", not the equipped gear: repairing at {npcName} instead.");
                    else
                    {
                        Warn($"{npcName}'s Repair window shows \"{shown}\", not the equipped gear: pick Equipped there once, and it is remembered");
                        Enter(Phase.Leave, now);
                    }
                    break;
                }
                // A disabled Repair All means nothing on display needs it: go and check the gear.
                if (!GameUi.ClickButton(&addon->AtkUnitBase, addon->RepairAllButton)) { Enter(Phase.Wait, now); break; }
                Enter(Phase.Confirm, now);
                nextAction = now + TimeSpan.FromMilliseconds(300);
                break;
            }

            case Phase.Confirm:
            {
                var prompt = screens.YesNo(out var yesno);
                if (prompt == null)
                {
                    if (now - phaseSince > ConfirmTimeout) Enter(Phase.Wait, now);
                    break;
                }
                var ours = prompt.Contains("repair", StringComparison.OrdinalIgnoreCase);
                GameUi.Fire(yesno.Value, ours ? 0 : 1);
                if (!ours) Warn($"An unexpected question came up while repairing (\"{prompt}\"), answered No");
                Enter(Phase.Wait, now);
                nextAction = now + TimeSpan.FromMilliseconds(500);
                break;
            }

            case Phase.Wait:
            {
                Status = "Waiting for the repair";
                var worn = RepairPlanner.Worn(GearReader.Equipped(data), threshold);
                if (worn.Count > 0 && now - phaseSince < RepairTimeout) break;
                Enter(Phase.Close, now);
                if (worn.Count == 0)
                {
                    log(LogLevel.Success, atNpc ? $"Gear repaired at {npcName}." : "Gear repaired with Dark Matter.");
                    break;
                }
                var still = string.Join(", ", worn.Select(g => $"{g.Name} {g.Percent:0}%"));
                if (!atNpc) { CloseWindow(); GoToNpc(now, $"Self-repair left {still}: repairing at {npcName} instead."); }
                else Warn($"The repair at {npcName} didn't go through ({still} still); is there enough gil?");
                break;
            }

            case Phase.Close:
                if (CloseWindow()) { nextAction = now + TimeSpan.FromMilliseconds(300); break; }
                if (atNpc) Enter(Phase.Leave, now);
                else return Finish(null);
                break;

            default: // Leave
                Status = $"Leaving {npcName}";
                if (screens.Leave(now) != null && now - phaseSince < LeaveLimit) break;
                return Finish(null);
        }
        return StepOutcome.Running;
    }

    public void Pause() => contact.Stop();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => contact.Stop();

    /// <summary>The Repair window's category ("Equipped", "Main Arm/Off Arm"...), or null when it can't be read.</summary>
    private static string? Shown(AddonRepair* addon)
    {
        var dropdown = addon->Dropdown;
        if (dropdown == null || dropdown->Checkbox == null) return null;
        var text = dropdown->Checkbox->AtkComponentButton.ButtonTextNode;
        if (text == null) return null;
        var s = NpcScreens.Clean(GameUi.Text(text->NodeText.StringPtr));
        return s.Length > 0 ? s : null;
    }

    /// <summary>Closes the Repair window if it's up; true when it was.</summary>
    private bool CloseWindow()
    {
        var addon = ui.Ready("Repair");
        if (addon == null) return false;
        addon->Close(true);
        return true;
    }

    private void GoToNpc(DateTime now, string why)
    {
        log(LogLevel.Warning, why);
        atNpc = true;
        Status = $"Going to {npcName} for repairs";
        contact.Begin(now);
        Enter(Phase.Talk, now);
    }

    private void Warn(string text)
    {
        log(LogLevel.Warning, text);
        warned = true;
    }

    private StepOutcome Finish(string? message, bool warning = false)
    {
        done = true;
        Message = message;
        if (warning) warned = true;
        contact.Stop();
        return warned ? StepOutcome.DoneWithWarning : StepOutcome.Done;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = DateTime.MinValue;
    }
}
