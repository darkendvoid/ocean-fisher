using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Game;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Registers for the voyage with Dryskthota: talk, "Register to board.", pick the route line, answer Yes to the
/// "Embark to the ...?" question. Done once the character is in the duty queue (or already aboard); the duty pop
/// is <see cref="AcceptDutyRun"/>'s job. Fails when boarding is closing, or the dialogue doesn't go as expected.
/// </summary>
public sealed unsafe class RegisterRun : IStepRun
{
    public const uint DryskthotaId = 1005421;
    public static readonly Vector3 DryskthotaPosition = new(-409.9f, 4.0f, 76.0f);

    /// <summary>Registering this close to the end of boarding (seconds) is too late.</summary>
    private const int TooLateSeconds = 15;
    private const int MaxMenuPicks = 6;
    private static readonly TimeSpan DialogueTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(10);

    private enum Phase { Approach, Dialogue, Leave }

    private readonly NpcContact contact;
    private readonly NpcScreens screens;
    private readonly ICondition condition;
    private readonly bool indigoLine;
    private readonly IReadOnlyList<string> routeHints;
    private readonly long boardingEndUnix;
    private readonly Func<long> unixNow;
    private readonly Vector3 position;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private int menuPicks;
    private bool failed;
    private bool done;

    /// <param name="indigoLine">The Indigo line (first entry) or the second line.</param>
    /// <param name="routeHints">Texts to look for in the route menu's entries, best first (the route's name).</param>
    /// <param name="boardingEndUnix">When boarding closes (Voyage.BoardingEndUnix); 0 to not check.</param>
    public RegisterRun(bool indigoLine, IReadOnlyList<string> routeHints, long boardingEndUnix, VnavmeshIpc vnavmesh, IObjectTable objects,
        NpcScreens screens, ICondition condition, Func<long>? unixNow = null)
    {
        this.indigoLine = indigoLine;
        this.routeHints = routeHints;
        this.boardingEndUnix = boardingEndUnix;
        this.screens = screens;
        this.condition = condition;
        this.unixNow = unixNow ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        position = DryskthotaPosition;
        contact = new NpcContact(DryskthotaId, "Dryskthota", position, vnavmesh, objects, screens);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    private bool Registered => condition[ConditionFlag.InDutyQueue] || condition[ConditionFlag.BoundByDuty]
                               || screens.Ui.IsReady("ContentsFinderConfirm");

    public void Start(DateTime now)
    {
        failed = done = false;
        menuPicks = 0;
        Message = null;
        if (Registered)
        {
            done = true;
            Message = "Already registered.";
            return;
        }
        if (boardingEndUnix > 0 && unixNow() >= boardingEndUnix - TooLateSeconds)
        {
            Fail("Boarding has closed.");
            return;
        }
        Status = "Going to Dryskthota";
        contact.Begin(now);
        Enter(Phase.Approach, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;

        if (phase != Phase.Leave && Registered)
        {
            Message = "Registered for the voyage.";
            Enter(Phase.Leave, now);
        }
        if (phase != Phase.Leave && boardingEndUnix > 0 && unixNow() >= boardingEndUnix - TooLateSeconds)
            return Fail("Boarding closed before registration went through.");

        switch (phase)
        {
            case Phase.Approach:
            {
                switch (contact.Tick(now, DialogueUp))
                {
                    case ContactResult.Failed:
                        return Fail(contact.Message ?? "Couldn't reach Dryskthota.");
                    case ContactResult.Opened:
                        Enter(Phase.Dialogue, now);
                        return StepOutcome.Running;
                    default:
                        Status = contact.Status;
                        return StepOutcome.Running;
                }
            }

            case Phase.Dialogue:
                return TickDialogue(now);

            default: // Leave
            {
                Status = "Leaving Dryskthota";
                if (screens.Leave(now) != null && now - phaseSince < LeaveLimit) return StepOutcome.Running;
                done = true;
                return StepOutcome.Done;
            }
        }
    }

    public void Pause() => contact.Stop();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => contact.Stop();

    private bool DialogueUp() => screens.Menu() != null || screens.YesNo(out _) != null;

    private StepOutcome TickDialogue(DateTime now)
    {
        Status = "Registering with Dryskthota";
        if (now - phaseSince > DialogueTimeout) return Fail("Registering took too long (the dialogue didn't go as expected).");
        if (now < nextAction) return StepOutcome.Running;

        var prompt = screens.YesNo(out var yesno);
        if (prompt != null)
        {
            // Only "Embark to the ...?" is ours; anything about withdrawing means we are already signed up.
            var other = prompt.Contains("withdraw", StringComparison.OrdinalIgnoreCase) || prompt.Contains("cancel", StringComparison.OrdinalIgnoreCase);
            GameUi.Fire(yesno.Value, other ? 1 : 0);
            if (other) return Fail($"Unexpected question from Dryskthota: \"{prompt}\".");
            DebugLog.Write("Answered Yes to \"{Prompt}\"", prompt);
            nextAction = now + TimeSpan.FromMilliseconds(600);
            return StepOutcome.Running;
        }

        if (screens.Menu() is { } menu)
        {
            if (++menuPicks > MaxMenuPicks) return Fail($"Dryskthota's menu kept coming back (it offers: {string.Join(" | ", menu.Entries)}).");
            var pick = ChooseEntry(menu.Entries);
            if (pick < 0) return Fail($"Dryskthota's menu has no way to register (it offers: {string.Join(" | ", menu.Entries)}).");
            DebugLog.Write("Dryskthota menu {Entries}: picking {Pick}", string.Join(" | ", menu.Entries), pick);
            GameUi.Fire(menu.Addon.Value, pick);
            nextAction = now + TimeSpan.FromMilliseconds(800);
            return StepOutcome.Running;
        }

        if (screens.AdvanceTalk(now)) return StepOutcome.Running;
        if (!screens.InEvent && now - phaseSince > TimeSpan.FromSeconds(3))
        {
            // Dryskthota's conversation ended without registering: talk again.
            contact.TalkAgain(now);
            Enter(Phase.Approach, now);
        }
        return StepOutcome.Running;
    }

    /// <summary>"Register to board." in the first menu; in the route menu the entry named for the route, else by line.</summary>
    private int ChooseEntry(List<string> entries)
    {
        var register = entries.FindIndex(e => e.Contains("Register", StringComparison.OrdinalIgnoreCase));
        if (register >= 0) return register;
        var usable = Enumerable.Range(0, entries.Count)
            .Where(i => !entries[i].Contains("cancel", StringComparison.OrdinalIgnoreCase)
                        && !entries[i].Contains("schedule", StringComparison.OrdinalIgnoreCase)
                        && !entries[i].Contains("learn more", StringComparison.OrdinalIgnoreCase)
                        && !entries[i].Contains("withdraw", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (usable.Count == 0) return -1;
        foreach (var hint in routeHints)
        {
            if (string.IsNullOrWhiteSpace(hint)) continue;
            var match = usable.FindAll(i => entries[i].Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (match.Count > 0) return match[0];
        }
        if (indigoLine)
        {
            var indigo = usable.FindAll(i => entries[i].Contains("Indigo", StringComparison.OrdinalIgnoreCase));
            if (indigo.Count > 0) return indigo[0];
        }
        return usable[Math.Min(indigoLine ? 0 : 1, usable.Count - 1)];
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        contact.Stop();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = DateTime.MinValue;
    }
}
