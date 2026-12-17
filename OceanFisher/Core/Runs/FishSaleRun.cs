using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using OceanFisher.Core.Game;
using OceanFisher.Core.Pure;
using OceanFisher.Integrations;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace OceanFisher.Core.Runs;

/// <summary>
/// Makes room in the bags aboard: puts the rod away, walks across the deck to the ship's Merchant &amp; Mender (straight
/// there: the ship has no navmesh), opens their shop and sells the given stacks one by one through each item's
/// right-click "Sell", then leaves the shop. Going back to the railing is the caller's (the voyage's positioning).
/// A stack that has moved or won't sell is skipped; the run fails only when the merchant can't be reached or opened.
/// </summary>
public sealed unsafe class FishSaleRun : IStepRun
{
    /// <summary>The ship's Merchant &amp; Mender (ENpcBase), the same on both ships (territories 900 and 1163).</summary>
    public const uint MerchantId = 1032822;

    /// <summary>Where the merchant stands: the middle of the deck, at the railing's height (planevent layout of both ships).</summary>
    public static readonly Vector3 MerchantPosition = new(-0.01f, 6.71f, 0.55f);

    /// <summary>The merchant's gil shop ("Purchase Items"): its name is the menu entry that opens it.</summary>
    private const uint MerchantShopId = 263015;

    private const float InteractRange = 3.5f;
    private const float StandOff = 2.2f;
    private const int MaxInteractTries = 3;
    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(300);

    private enum Phase { PutAway, Walk, Talk, Selling, Leave }
    private enum ItemStep { Idle, MenuOpening, Sold }

    private readonly IReadOnlyList<BagStack> stacks;
    private readonly ICondition condition;
    private readonly VnavmeshIpc vnavmesh;
    private readonly IObjectTable objects;
    private readonly NpcScreens screens;
    private readonly Func<uint, string> itemName;
    private readonly Action<LogLevel, string> log;
    private readonly string shopName;
    private readonly HashSet<string> sellTexts;

    private Phase phase;
    private ItemStep item;
    private DateTime phaseSince;
    private DateTime itemSince;
    private DateTime nextAction;
    private DateTime lastMoved;
    private Vector3 lastPosition;
    private bool walkIssued;
    private int walkIssues;
    private int interactTries;
    private int index;
    private int sold;
    private int fishSold;
    private long gilBefore;
    private int reopens;
    private string? failMessage;
    private bool failed;
    private bool done;
    private readonly List<string> skipped = new();

    public FishSaleRun(IReadOnlyList<BagStack> stacks, ICondition condition, VnavmeshIpc vnavmesh, IObjectTable objects, NpcScreens screens,
        IDataManager data, Func<uint, string> itemName, Action<LogLevel, string> log)
    {
        this.stacks = stacks;
        this.condition = condition;
        this.vnavmesh = vnavmesh;
        this.objects = objects;
        this.screens = screens;
        this.itemName = itemName;
        this.log = log;
        shopName = NpcScreens.Clean(data.GetExcelSheet<GilShop>().GetRowOrDefault(MerchantShopId)?.Name.ExtractText() ?? "");
        // The item menu's "Sell" (two rows of the Addon sheet carry it, in the client's language).
        var addon = data.GetExcelSheet<Addon>();
        sellTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Sell" };
        foreach (var row in (uint[])[9520, 17655])
        {
            var text = NpcScreens.Clean(addon.GetRowOrDefault(row)?.Text.ExtractText() ?? "");
            if (text.Length > 0) sellTexts.Add(text);
        }
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>Fish sold so far (all stacks together).</summary>
    public int FishSold => fishSold;

    public void Start(DateTime now)
    {
        failed = done = false;
        Message = null;
        index = sold = fishSold = 0;
        skipped.Clear();
        gilBefore = NpcScreens.Gil();
        walkIssued = false;
        walkIssues = 0;
        interactTries = 0;
        reopens = 0;
        failMessage = null;
        Status = "Putting the rod away to go to the merchant";
        Enter(Phase.PutAway, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return skipped.Count > 0 ? StepOutcome.DoneWithWarning : StepOutcome.Done;
        var me = objects.LocalPlayer;
        if (me == null || now < nextAction) return StepOutcome.Running;

        switch (phase)
        {
            case Phase.PutAway:
            {
                if (!condition[ConditionFlag.Fishing])
                {
                    Enter(Phase.Walk, now);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > QuitTimeout) return Fail(now, "Couldn't put the rod away.");
                var manager = ActionManager.Instance();
                if (manager != null && manager->GetActionStatus(ActionType.Action, Core.Game.FishingIds.Quit) == 0)
                    manager->UseAction(ActionType.Action, Core.Game.FishingIds.Quit);
                Wait(now, 800);
                return StepOutcome.Running;
            }

            case Phase.Walk:
            {
                var npc = Merchant(me.Position);
                if (npc == null) return now - phaseSince > TimeSpan.FromSeconds(3) ? Fail(now, "The ship's merchant isn't on deck.") : StepOutcome.Running;
                var distance = Vector3.Distance(me.Position, npc.Position);
                Status = $"Walking to the ship's merchant ({distance:0} y)";
                if (distance <= InteractRange)
                {
                    vnavmesh.StopMoving();
                    Enter(Phase.Talk, now);
                    Wait(now, 300);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > WalkTimeout) return Fail(now, "Couldn't walk to the ship's merchant in time.");
                if (Vector3.Distance(me.Position, lastPosition) > 0.05f)
                {
                    lastPosition = me.Position;
                    lastMoved = now;
                }
                if (!walkIssued || (now - lastMoved > StuckAfter && !vnavmesh.PathIsRunning))
                {
                    if (walkIssues >= 3) return Fail(now, "The walk to the ship's merchant got nowhere.");
                    // Straight across the deck, stopping a little short of them, on our side.
                    var away = me.Position - npc.Position;
                    away.Y = 0;
                    var target = away.LengthSquared() < 0.01f ? npc.Position : npc.Position + Vector3.Normalize(away) * StandOff;
                    target.Y = npc.Position.Y;
                    if (!vnavmesh.MoveTo([target])) return Fail(now, "vnavmesh didn't take the walk to the ship's merchant.");
                    walkIssued = true;
                    walkIssues++;
                    lastMoved = now;
                    lastPosition = me.Position;
                    Wait(now, 300);
                }
                return StepOutcome.Running;
            }

            case Phase.Talk:
            {
                if (screens.Shop() != null)
                {
                    Enter(Phase.Selling, now);
                    item = ItemStep.Idle;
                    return StepOutcome.Running;
                }
                Status = "Talking to the ship's merchant";
                if (now - phaseSince > OpenTimeout) return Fail(now, "The ship's merchant's shop didn't open.");
                if (screens.AdvanceTalk(now)) return StepOutcome.Running;
                if (screens.Menu() is { } menu)
                {
                    var pick = PickShop(menu.Entries);
                    if (pick < 0) return Fail(now, $"The ship's merchant's menu has no shop (it offers: {string.Join(" | ", menu.Entries)}).");
                    GameUi.Fire(menu.Addon.Value, pick);
                    Wait(now, 700);
                    return StepOutcome.Running;
                }
                if (screens.InEvent) return StepOutcome.Running;
                if (interactTries >= MaxInteractTries) return Fail(now, "The ship's merchant didn't answer.");
                var npc = Merchant(me.Position);
                if (npc == null) return Fail(now, "The ship's merchant isn't on deck.");
                if (Vector3.Distance(me.Position, npc.Position) > InteractRange + 1f)
                {
                    walkIssued = false;
                    Enter(Phase.Walk, now);
                    return StepOutcome.Running;
                }
                interactTries++;
                TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)npc.Address, false);
                Wait(now, 1500);
                return StepOutcome.Running;
            }

            case Phase.Selling:
                return TickSelling(now);

            default: // Leave
            {
                Status = "Leaving the ship's merchant";
                if (screens.Leave(now) != null && now - phaseSince < LeaveLimit) return StepOutcome.Running;
                if (sold > 0 || failMessage == null) log(LogLevel.Info, Summary());
                if (failMessage != null)
                {
                    Message = failMessage;
                    failed = true;
                    return StepOutcome.Failed;
                }
                done = true;
                return skipped.Count > 0 ? StepOutcome.DoneWithWarning : StepOutcome.Done;
            }
        }
    }

    private StepOutcome TickSelling(DateTime now)
    {
        if (index >= stacks.Count)
        {
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        if (screens.Shop() == null && item == ItemStep.Idle)
        {
            // The shop closed under us (another player can't close it; a cutscene can): talk again, twice at most.
            if (++reopens > 2) return Fail(now, "The ship's merchant's shop kept closing.");
            interactTries = 0;
            Enter(Phase.Talk, now);
            return StepOutcome.Running;
        }
        var stack = stacks[index];
        var name = itemName(stack.ItemId);
        switch (item)
        {
            case ItemStep.Idle:
            {
                if (SlotHolds(stack) <= 0) return Skip(now, $"{name} isn't where it was any more");
                Status = $"Selling {stack.Quantity} {name} ({index + 1}/{stacks.Count})";
                var inventory = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
                AgentInventoryContext.Instance()->OpenForItemSlot((InventoryType)stack.Container, stack.Slot, 0, inventory->GetAddonId());
                SetItem(ItemStep.MenuOpening, now);
                Wait(now);
                return StepOutcome.Running;
            }

            case ItemStep.MenuOpening:
            {
                var menu = screens.Ui.Ready("ContextMenu");
                if (menu == null) return now - itemSince > ItemTimeout ? Skip(now, $"{name}'s item menu didn't open") : StepOutcome.Running;
                var entries = GameUi.ContextMenuEntries(menu);
                var pick = entries.FindIndex(e => sellTexts.Contains(NpcScreens.Clean(e)));
                if (pick < 0)
                {
                    menu->Close(true);
                    return Skip(now, $"{name}'s menu has no Sell (it offers: {string.Join(" | ", entries)})");
                }
                GameUi.Fire(menu, 0, pick, 0);
                SetItem(ItemStep.Sold, now);
                Wait(now);
                return StepOutcome.Running;
            }

            default: // Sold: wait for the slot to empty
            {
                // Selling a fish asks nothing; a question means something unexpected: answer No and leave the stack.
                if (screens.YesNo(out var yesno) is { } prompt)
                {
                    GameUi.Fire(yesno.Value, 1);
                    return Skip(now, $"the game asked \"{prompt}\" (answered No)");
                }
                if (SlotHolds(stack) <= 0)
                {
                    sold++;
                    fishSold += stack.Quantity;
                    index++;
                    SetItem(ItemStep.Idle, now);
                    return StepOutcome.Running;
                }
                return now - itemSince > ItemTimeout ? Skip(now, $"{name} didn't sell") : StepOutcome.Running;
            }
        }
    }

    /// <summary>The menu entry that opens the shop: the shop's name from the game data, or one that sounds like buying.</summary>
    private int PickShop(List<string> entries)
    {
        if (shopName.Length > 0)
        {
            var exact = entries.FindIndex(e => string.Equals(NpcScreens.Clean(e), shopName, StringComparison.OrdinalIgnoreCase));
            if (exact >= 0) return exact;
        }
        return entries.FindIndex(e => e.Contains("purchase", StringComparison.OrdinalIgnoreCase)
                                      || e.Contains("buy", StringComparison.OrdinalIgnoreCase)
                                      || e.Contains("shop", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>How many of the stack's item its slot holds now (0 once sold, or when something else is there).</summary>
    private static int SlotHolds(BagStack stack)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        var container = inv->GetInventoryContainer((InventoryType)stack.Container);
        if (container == null || !container->IsLoaded) return 0;
        var slot = container->GetInventorySlot(stack.Slot);
        return slot == null || slot->ItemId != stack.ItemId ? 0 : (int)slot->Quantity;
    }

    /// <summary>The bag slots holding fish the desynthesis would take, as stacks to choose from.</summary>
    public static List<BagStack> Sellable(Func<uint, bool> wouldTake)
    {
        var list = new List<BagStack>();
        var inv = InventoryManager.Instance();
        if (inv == null) return list;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0 || slot->Quantity <= 0 || !wouldTake(slot->ItemId)) continue;
                list.Add(new BagStack((int)t, i, slot->ItemId, (int)slot->Quantity));
            }
        }
        return list;
    }

    /// <summary>The item ids in the four bags.</summary>
    public static HashSet<uint> InBags()
    {
        var ids = new HashSet<uint>();
        var inv = InventoryManager.Instance();
        if (inv == null) return ids;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId != 0) ids.Add(slot->ItemId);
            }
        }
        return ids;
    }

    public void Pause() => vnavmesh.StopMoving();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => vnavmesh.StopMoving();

    private IGameObject? Merchant(Vector3 from)
        => objects.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && o.BaseId == MerchantId)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, from))
            .FirstOrDefault();

    private StepOutcome Skip(DateTime now, string why)
    {
        skipped.Add(why);
        log(LogLevel.Warning, $"Didn't sell a stack: {why}.");
        var menu = screens.Ui.Visible("ContextMenu");
        if (menu != null) menu->Close(true);
        index++;
        SetItem(ItemStep.Idle, now);
        Wait(now);
        return StepOutcome.Running;
    }

    private string Summary()
    {
        var gil = NpcScreens.Gil() - gilBefore;
        return sold == 0
            ? "Sold nothing to the ship's merchant."
            : $"Sold {fishSold} fish ({sold} stack{(sold == 1 ? "" : "s")}) to the ship's merchant{(gil > 0 ? $" for {gil:N0} gil" : "")}: " +
              $"{DesynthRun.FreeBagSlots()} bag slots free.";
    }

    /// <summary>Ends the run as failed, out of the merchant's windows first (an open shop would hold the walk back).</summary>
    private StepOutcome Fail(DateTime now, string message)
    {
        vnavmesh.StopMoving();
        if (screens.Ui.Visible("ContextMenu") is var menu && menu != null) menu->Close(true);
        if (phase != Phase.Leave && (screens.InEvent || screens.Shop() != null || screens.Menu() != null))
        {
            failMessage = message;
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        Message = message;
        failed = true;
        return StepOutcome.Failed;
    }

    private void SetItem(ItemStep next, DateTime now)
    {
        item = next;
        itemSince = now;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = DateTime.MinValue;
        if (next == Phase.Walk)
        {
            lastMoved = now;
            lastPosition = objects.LocalPlayer?.Position ?? Vector3.Zero;
        }
    }

    private void Wait(DateTime now, int ms = 0) => nextAction = now + (ms > 0 ? TimeSpan.FromMilliseconds(ms) : Throttle);
}
