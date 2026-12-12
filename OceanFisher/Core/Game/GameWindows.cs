using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace OceanFisher.Core.Game;

/// <summary>
/// Closes the crafting log and the gathering window the way the game's own close button does (the window's callback
/// with -1), and answers the "abandon the gathering node?" prompt that can follow. Ported from Automator's
/// GameWindows (without its stuck-node recovery). Used at the hand-off, where Automator has just been paused in the
/// middle of a craft or a node. Game thread only.
/// </summary>
public sealed unsafe class GameWindows
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(8);
    private const int CallbackTries = 3;

    /// <summary>Windows closed with callback -1, in the order to close them (the collectable window sits on the gathering one).</summary>
    private static readonly (string Addon, string Name, bool ForGathering)[] Closable =
    [
        ("GatheringMasterpiece", "collectable gathering", true),
        ("Gathering", "gathering", true),
        ("RecipeNote", "crafting log", false),
        ("WKSRecipeNotebook", "crafting log", false),
    ];

    private readonly IGameGui gui;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly string abandonNodePrompt;
    private DateTime lastAction = DateTime.MinValue;
    private DateTime closedGatheringAt = DateTime.MinValue;
    private DateTime lastCall = DateTime.MinValue;
    private DateTime? tryingSince;
    private string lastWhat = "closing windows";
    private string? lastClosed;
    private int closeTries;
    private bool reportedStuck;

    /// <summary>
    /// After a gathering action ends, how long the gathering window gets to settle before it's closed. Closing it
    /// while an action is going leaves the game in its gathering state with no window (seen at the hand-off).
    /// </summary>
    private static readonly TimeSpan GatheringActionSettle = TimeSpan.FromSeconds(1);

    /// <summary>An action going this long with the window up is taken as stuck, and the window is closed anyway.</summary>
    private static readonly TimeSpan GatheringActionLimit = TimeSpan.FromSeconds(15);
    private const string WaitingForGatheringAction = "waiting for the gathering action to finish";
    private DateTime lastGatheringActionAt = DateTime.MinValue;
    private DateTime? gatheringActionSince;
    private DateTime? gatheringWindowSince;

    public GameWindows(IGameGui gui, ICondition condition, IPluginLog log, IDataManager data)
    {
        this.gui = gui;
        this.condition = condition;
        this.log = log;
        var text = "";
        try { text = data.GetExcelSheet<Addon>().GetRowOrDefault(12679)?.Text.ExtractText() ?? ""; }
        catch (Exception ex) { log.Verbose("Reading the abandon-node prompt failed: {Message}", ex.Message); }
        abandonNodePrompt = text.Length > 0 ? text : "Abandon the gathering node? Doing so will cause the node to dissipate.";
    }

    /// <summary>
    /// One step towards having no crafting or gathering window open. Returns what it's waiting on, or null once
    /// they're all closed (or it gave up after a few seconds, which it logs). Call every frame until it returns null.
    /// </summary>
    public string? CloseCraftingAndGathering(DateTime now)
    {
        if (now - lastCall > TimeSpan.FromSeconds(1))
        {
            tryingSince = null;
            closeTries = 0;
            reportedStuck = false;
        }
        if (now < lastCall)
        {
            lastAction = DateTime.MinValue;
            closedGatheringAt = DateTime.MinValue;
            tryingSince = null;
        }
        lastCall = now;
        var waitingOn = Step(now);
        // Waiting out a gathering action (bounded by GatheringActionLimit) doesn't count towards giving up.
        if (waitingOn == WaitingForGatheringAction) tryingSince = null;
        if (waitingOn == null)
        {
            tryingSince = null;
            lastClosed = null;
            closeTries = 0;
            reportedStuck = false;
            return null;
        }
        tryingSince ??= now;
        if (now - tryingSince < GiveUp) return waitingOn;
        if (!reportedStuck)
        {
            reportedStuck = true;
            log.Warning("Gave up closing crafting / gathering windows after {Seconds}s: {What}.", GiveUp.TotalSeconds, waitingOn);
        }
        return null;
    }

    private string? Step(DateTime now)
    {
        var gathering = condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction];
        var crafting = condition[ConditionFlag.Crafting] || condition[ConditionFlag.PreparingToCraft]
                       || condition[ConditionFlag.ExecutingCraftingAction];
        var confirming = now - closedGatheringAt < TimeSpan.FromSeconds(5);
        if (!gathering && !crafting && !confirming) return null;

        // Mid-synthesis the log can't be closed: the craft has to end first.
        if (condition[ConditionFlag.ExecutingCraftingAction] || (crafting && (Visible("Synthesis") != null || Visible("SynthesisSimple") != null)))
            return "waiting for the current craft to finish";
        if (gathering && GatheringActionGoing(now)) return WaitingForGatheringAction;

        if (now - lastAction < Throttle) return lastWhat;

        // "Abandon the gathering node?" after closing the gathering window.
        if (confirming)
        {
            var yesno = Visible("SelectYesno");
            if (yesno != null)
            {
                lastAction = now;
                var prompt = GameUi.YesNoPrompt(yesno);
                if (GameUi.SameText(prompt, abandonNodePrompt))
                {
                    Fire(yesno, 0);
                    return lastWhat = "confirming the gathering window closing";
                }
                log.Information("Answered No to an unexpected prompt while closing windows: \"{Prompt}\"", prompt);
                Fire(yesno, 1);
                return lastWhat = "answering No to an unexpected prompt";
            }
            if (!gathering && !crafting) return null;
        }

        foreach (var (addon, name, forGathering) in Closable)
        {
            if (forGathering ? !gathering : !crafting) continue;
            var window = Visible(addon);
            if (window == null) continue;
            closeTries = lastClosed == addon ? closeTries + 1 : 1;
            lastClosed = addon;
            lastAction = now;
            if (closeTries > CallbackTries)
            {
                window->Close(true);
                return lastWhat = $"closing the {name} window ({addon}) directly";
            }
            Fire(window, -1);
            if (forGathering) closedGatheringAt = now;
            return lastWhat = $"closing the {name} window ({addon})";
        }
        return gathering ? "waiting for the gathering window to close" : "waiting for the crafting log to close";
    }

    /// <summary>
    /// A gathering action is going with the gathering window up, or one ended (or the window opened) under
    /// <see cref="GatheringActionSettle"/> ago: the window mustn't be closed yet. Past <see cref="GatheringActionLimit"/> it's taken as stuck.
    /// </summary>
    private bool GatheringActionGoing(DateTime now)
    {
        var windowUp = WindowUp();
        if (!windowUp) gatheringWindowSince = null;
        else gatheringWindowSince ??= now;
        if (condition[ConditionFlag.ExecutingGatheringAction])
        {
            gatheringActionSince ??= now;
            // An action with no window up is a stuck state (or the node still opening): nothing to close yet either way.
            if (now - gatheringActionSince > GatheringActionLimit) return false;
            lastGatheringActionAt = now;
            return windowUp;
        }
        gatheringActionSince = null;
        if (!windowUp || now < lastGatheringActionAt) return false;
        // Just opened, or an action just ended: the window is still being updated by the game.
        return now - lastGatheringActionAt < GatheringActionSettle || now - gatheringWindowSince < GatheringActionSettle;
    }

    private bool WindowUp()
    {
        foreach (var (addon, _, forGathering) in Closable)
            if (forGathering && Visible(addon) != null) return true;
        return false;
    }

    private AtkUnitBase* Visible(string name)
    {
        var ptr = gui.GetAddonByName(name);
        if (ptr.IsNull || !ptr.IsVisible) return null;
        return (AtkUnitBase*)ptr.Address;
    }

    private static void Fire(AtkUnitBase* addon, int value)
    {
        var v = new AtkValue { Type = AtkValueType.Int, Int = value };
        addon->FireCallback(1, &v, true);
    }
}
