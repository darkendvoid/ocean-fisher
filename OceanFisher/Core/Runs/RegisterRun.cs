#pragma warning disable PendingExcelSchema // IKDRoute only exists in the experimental schema
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using OceanFisher.Core.Game;
using Lumina.Excel;
using OceanFisher.Integrations;
using IKDRouteSheet = Lumina.Excel.Sheets.Experimental.IKDRoute;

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
    private readonly IDataManager data;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private int menuPicks;
    private int menuStage; // 0 none, 1 first menu, 2 route menu
    private List<string>? firstMenu;
    private List<string>? routeNames;
    private string? embarkPrefix;
    private List<(string Text, string Message)>? refusals;
    private bool failed;
    private bool done;

    /// <param name="indigoLine">The Indigo line (first entry) or the second line.</param>
    /// <param name="routeHints">Texts to look for in the route menu's entries, best first (the route's name).</param>
    /// <param name="boardingEndUnix">When boarding closes (Voyage.BoardingEndUnix); 0 to not check.</param>
    public RegisterRun(bool indigoLine, IReadOnlyList<string> routeHints, long boardingEndUnix, NavigationIpc navigation, IObjectTable objects,
        NpcScreens screens, ICondition condition, Func<long>? unixNow = null, IDataManager? data = null)
    {
        this.indigoLine = indigoLine;
        this.routeHints = routeHints;
        this.boardingEndUnix = boardingEndUnix;
        this.screens = screens;
        this.condition = condition;
        this.data = data ?? Plugin.DataManager;
        this.unixNow = unixNow ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        position = DryskthotaPosition;
        contact = new NpcContact(DryskthotaId, "Dryskthota", position, navigation, objects, screens);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>In the ocean voyage's queue (not just any duty queue), popped for it, or already aboard.</summary>
    private bool Registered => (condition[ConditionFlag.InDutyQueue] && OceanDuty.QueuedIsOcean(data))
                               || condition[ConditionFlag.BoundByDuty]
                               || (screens.Ui.IsReady("ContentsFinderConfirm") && OceanDuty.PoppedIsOcean(data));

    public void Start(DateTime now)
    {
        failed = done = false;
        menuPicks = menuStage = 0;
        firstMenu = null;
        screens.LastTalk = null;
        Message = null;
        LoadTexts();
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
        if (!GearsetRun.IsFisher)
        {
            Fail("The character isn't on the Fisher class (Dryskthota only registers fishers).");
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

        if (phase != Phase.Leave && RefusalSeen() is { } refusal) return Fail(refusal);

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
            // Only "Embark to the <route>?" is ours; anything else (withdrawing, other questions) gets No.
            var ours = IsEmbarkPrompt(prompt);
            GameUi.Fire(yesno.Value, ours ? 0 : 1);
            if (!ours) return Fail($"Unexpected question from Dryskthota: \"{prompt}\".");
            DebugLog.Write("Answered Yes to \"{Prompt}\"", prompt);
            nextAction = now + TimeSpan.FromMilliseconds(600);
            return StepOutcome.Running;
        }

        if (screens.Menu() is { } menu)
        {
            if (++menuPicks > MaxMenuPicks)
                return Fail(RefusalSeen() ?? $"Dryskthota's {(menuStage == 2 ? "route" : "first")} menu kept coming back (it offers: {string.Join(" | ", menu.Entries)}).");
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

    /// <summary>
    /// First menu: its first entry ("Register to board.", in whatever language). Route menu: the entry naming the
    /// route (client language or English), else the line by index.
    /// </summary>
    private int ChooseEntry(List<string> entries)
    {
        foreach (var name in routeNames ?? [])
        {
            var match = entries.FindIndex(e => e.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (match >= 0)
            {
                menuStage = 2;
                return match;
            }
        }
        if (firstMenu == null || entries.SequenceEqual(firstMenu))
        {
            firstMenu = entries;
            menuStage = 1;
            return entries.Count > 0 ? 0 : -1;
        }
        if (entries.Count == 0) return -1;
        menuStage = 2;
        return Math.Min(indigoLine ? 0 : 1, entries.Count - 1);
    }

    private bool IsEmbarkPrompt(string prompt)
    {
        var routeOk = routeNames is { Count: > 0 } names
            ? names.Any(n => prompt.Contains(n, StringComparison.OrdinalIgnoreCase))
            : prompt.StartsWith("Embark", StringComparison.OrdinalIgnoreCase);
        return routeOk && (string.IsNullOrEmpty(embarkPrefix) || prompt.Contains(embarkPrefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What Dryskthota said, when it was a refusal (boarding closed, recently abandoned, no rod).</summary>
    private string? RefusalSeen()
    {
        var said = screens.LastTalk;
        if (string.IsNullOrEmpty(said) || refusals == null) return null;
        foreach (var (text, message) in refusals)
            if (said.Contains(text, StringComparison.OrdinalIgnoreCase)) return message;
        return null;
    }

    /// <summary>
    /// Reads the client-language texts of the entrance NPC's script (custom/006/CtsIkdEntrance_00663): the embark
    /// question's wording and Dryskthota's refusals; and the route's name in the client language.
    /// </summary>
    private void LoadTexts()
    {
        routeNames = routeHints.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).ToList();
        embarkPrefix = null;
        refusals = [];
        try
        {
            var english = data.GetExcelSheet<IKDRouteSheet>(ClientLanguage.English);
            var client = data.GetExcelSheet<IKDRouteSheet>();
            foreach (var hint in routeHints.ToList())
            {
                if (string.IsNullOrWhiteSpace(hint)) continue;
                foreach (var route in english)
                {
                    if (route.RowId == 0 || !string.Equals(route.Name.ExtractText().Trim(), hint.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    var localized = client.GetRowOrDefault(route.RowId)?.Name.ExtractText().Trim();
                    if (!string.IsNullOrEmpty(localized) && !routeNames.Contains(localized, StringComparer.OrdinalIgnoreCase)) routeNames.Add(localized);
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write("Couldn't read the route names: {Message}", ex.Message);
        }
        try
        {
            var sheet = data.GetExcelSheet<RawRow>(name: "custom/006/CtsIkdEntrance_00663");
            string Text(uint row)
            {
                if (!sheet.TryGetRow(row, out var r)) return "";
                var last = "";
                for (var c = 0; c < sheet.Columns.Count; c++)
                {
                    if (sheet.Columns[c].Type != Lumina.Data.Structs.Excel.ExcelColumnDataType.String) continue;
                    var t = r.ReadStringColumn(c).ExtractText();
                    if (t.Length > 0) last = t;
                }
                return last;
            }
            var template = Text(10).Split('\n')[0].TrimEnd('?', '\uFF1F', ' ');
            embarkPrefix = template.Length >= 4 ? template : null;
            void Refusal(uint row, string message)
            {
                var text = GameUi.Flatten(Text(row));
                if (text.Length >= 12) refusals.Add((text.Length > 30 ? text[..30] : text, message));
            }
            Refusal(12, "Dryskthota wouldn't register the character (no fishing rod: not on the Fisher class).");
            Refusal(14, "Registration for this voyage is closed (the ship has sailed).");
            Refusal(16, "Registration for this voyage is closed.");
            Refusal(18, "Dryskthota refused: the character recently abandoned a voyage and can't board until the next registration period.");
        }
        catch (Exception ex)
        {
            DebugLog.Write("Couldn't read Dryskthota's texts: {Message}", ex.Message);
        }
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
