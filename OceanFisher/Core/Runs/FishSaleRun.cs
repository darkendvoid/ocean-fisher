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

/// <summary>A merchant to sell to: who, what to call them, where they stand, and whether it's aboard (a straight walk across the deck).</summary>
public sealed record MerchantSpot(uint NpcId, string Label, Vector3 Position, bool OnShip);

/// <summary>
/// Makes room in the bags by selling fish to a merchant: aboard, puts the rod away and walks across the deck to the
/// ship's Merchant &amp; Mender (straight there, once the ship's mesh is ready); ashore, walks to the dock's merchant with
/// <see cref="Walker"/>. Opens their gil shop and sells the given stacks one by one through each item's right-click "Sell", then
/// leaves the shop. Going back to the railing is the caller's (the voyage's positioning).
/// A stack that has moved or won't sell is skipped; the run fails only when the merchant can't be reached or opened.
/// </summary>
public sealed unsafe class FishSaleRun : IStepRun
{
    /// <summary>
    /// The ship's Merchant &amp; Mender (ENpcBase 1032822), the same on both ships (territories 900 and 1163): the middle of
    /// the deck, at the railing's height (planevent layout of both ships).
    /// </summary>
    public static readonly MerchantSpot Ship = new(1032822, "the ship's merchant", new Vector3(-0.01f, 6.71f, 0.55f), true);

    private static readonly TimeSpan LandWalkTimeout = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The most a sale waits for the ship to be mapped. The mesh was there for the walk to the rail, so one that is
    /// gone is being rebuilt for a layout change, which this covers. A sale at a stop's end has only its last 30 s and
    /// the sail before the next stop's fishing, so waiting much longer costs casts; giving up is cheap (the voyage goes
    /// back to the rail, and the next stop's end sells again).
    /// </summary>
    private static readonly TimeSpan ShipMeshLimit = TimeSpan.FromSeconds(60);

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
    private readonly NavigationIpc navigation;
    private readonly MeshWait mesh = new(ShipMeshLimit);
    private readonly IObjectTable objects;
    private readonly NpcScreens screens;
    private readonly Func<uint, string> itemName;
    private readonly Action<LogLevel, string> log;
    private readonly MerchantSpot spot;
    private readonly string label;
    private readonly Walker walker;
    private readonly HashSet<string> shopNames;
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

    public FishSaleRun(IReadOnlyList<BagStack> stacks, MerchantSpot spot, ICondition condition, NavigationIpc navigation, IObjectTable objects, NpcScreens screens,
        IDataManager data, Func<uint, string> itemName, Action<LogLevel, string> log)
    {
        this.stacks = stacks;
        this.spot = spot;
        label = spot.Label.Length > 0 ? char.ToUpperInvariant(spot.Label[0]) + spot.Label[1..] : "The merchant";
        walker = new Walker(navigation, objects);
        this.condition = condition;
        this.navigation = navigation;
        this.objects = objects;
        this.screens = screens;
        this.itemName = itemName;
        this.log = log;
        shopNames = ShopNames(data, spot.NpcId);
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
        mesh.Reset();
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
                if (npc != null && Vector3.Distance(me.Position, npc.Position) <= InteractRange)
                {
                    navigation.StopMoving();
                    Enter(Phase.Talk, now);
                    Wait(now, 300);
                    return StepOutcome.Running;
                }
                if (!spot.OnShip)
                {
                    // Ashore there is a navmesh: walk to them (to where they stand until they load in).
                    var result = walker.Tick(now, npc?.Position ?? spot.Position, InteractRange - 1f, LandWalkTimeout, spot.Label);
                    if (result == WalkResult.Failed) return Fail(now, walker.Message ?? $"Couldn't walk to {spot.Label}.");
                    if (result == WalkResult.Arrived && npc == null) return Fail(now, $"{label} isn't where the game data puts them.");
                    Status = walker.Status.Length > 0 ? walker.Status : $"Walking to {spot.Label}";
                    return StepOutcome.Running;
                }
                if (!navigation.Available) return Fail(now, $"Couldn't walk to {spot.Label}: {NavigationRules.NotThere}.");
                // A walk is due at first, and again when the last one stopped without getting there.
                var due = !walkIssued || (now - lastMoved > StuckAfter && !navigation.PathIsRunning && !navigation.Starting);
                var progress = navigation.MeshProgress;
                var uncounted = mesh.Tick(now, progress == null, due);
                phaseSince += uncounted;
                lastMoved += uncounted;
                if (mesh.Holding)
                {
                    walkIssued = false;
                    if (mesh.Expired) return Fail(now, navigation.MeshFailText("the ship"));
                    Status = navigation.MeshWaitText("the ship", progress!.Value);
                    return StepOutcome.Running;
                }
                if (npc == null) return now - phaseSince > TimeSpan.FromSeconds(3) ? Fail(now, $"{label} isn't on deck.") : StepOutcome.Running;
                var distance = Vector3.Distance(me.Position, npc.Position);
                Status = $"Walking to {spot.Label} ({distance:0} y)";
                if (now - phaseSince > WalkTimeout) return Fail(now, $"Couldn't walk to {spot.Label} in time.");
                if (Vector3.Distance(me.Position, lastPosition) > 0.05f)
                {
                    lastPosition = me.Position;
                    lastMoved = now;
                }
                if (due)
                {
                    // A walk lost to the mesh going away isn't one of the three.
                    if (mesh.TakeLost() && walkIssues > 0) walkIssues--;
                    if (walkIssues >= 3) return Fail(now, $"The walk to {spot.Label} got nowhere.");
                    // Straight across the deck, stopping a little short of them, on our side.
                    var away = me.Position - npc.Position;
                    away.Y = 0;
                    var target = away.LengthSquared() < 0.01f ? npc.Position : npc.Position + Vector3.Normalize(away) * StandOff;
                    target.Y = npc.Position.Y;
                    if (!navigation.MoveTo([target])) return Fail(now, $"MappingTheRealm didn't take the walk to {spot.Label}.");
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
                Status = $"Talking to {spot.Label}";
                if (now - phaseSince > OpenTimeout) return Fail(now, $"{label}'s shop didn't open.");
                if (screens.AdvanceTalk(now)) return StepOutcome.Running;
                if (screens.Menu() is { } menu)
                {
                    var pick = PickShop(menu.Entries);
                    if (pick < 0) return Fail(now, $"{label}'s menu has no shop (it offers: {string.Join(" | ", menu.Entries)}).");
                    GameUi.Fire(menu.Addon.Value, pick);
                    Wait(now, 700);
                    return StepOutcome.Running;
                }
                if (screens.InEvent) return StepOutcome.Running;
                if (interactTries >= MaxInteractTries) return Fail(now, $"{label} didn't answer.");
                var npc = Merchant(me.Position);
                if (npc == null) return Fail(now, $"{label} isn't here.");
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
                Status = $"Leaving {spot.Label}";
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
            if (++reopens > 2) return Fail(now, $"{label}'s shop kept closing.");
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
        var exact = entries.FindIndex(e => shopNames.Contains(NpcScreens.Clean(e)));
        if (exact >= 0) return exact;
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

    public void Pause() => navigation.StopMoving();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => navigation.StopMoving();


    /// <summary>The names of the NPC's gil shops (and the topics above them): the menu entries that open a shop.</summary>
    private static HashSet<string> ShopNames(IDataManager data, uint npcId)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shops = data.GetExcelSheet<GilShop>();
        void Collect(Lumina.Excel.RowRef r, int depth)
        {
            if (r.RowId == 0 || depth > 2) return;
            if (r.Is<GilShop>())
            {
                var name = NpcScreens.Clean(shops.GetRowOrDefault(r.RowId)?.Name.ExtractText() ?? "");
                if (name.Length > 0) names.Add(name);
            }
            else if (r.TryGetValue<PreHandler>(out var pre)) Collect(pre.Target, depth + 1);
            else if (r.TryGetValue<TopicSelect>(out var topic))
            {
                var name = NpcScreens.Clean(topic.Name.ExtractText());
                if (name.Length > 0) names.Add(name);
                foreach (var shop in topic.Shop) Collect(shop, depth + 1);
            }
        }
        if (data.GetExcelSheet<ENpcBase>().TryGetRow(npcId, out var npc))
            foreach (var r in npc.ENpcData) Collect(r, 0);
        return names;
    }

    private IGameObject? Merchant(Vector3 from)
        => objects.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && o.BaseId == spot.NpcId)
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
            ? $"Sold nothing to {spot.Label}."
            : $"Sold {fishSold} fish ({sold} stack{(sold == 1 ? "" : "s")}) to {spot.Label}{(gil > 0 ? $" for {gil:N0} gil" : "")}: " +
              $"{DesynthRun.FreeBagSlots()} bag slots free.";
    }

    /// <summary>Ends the run as failed, out of the merchant's windows first (an open shop would hold the walk back).</summary>
    private StepOutcome Fail(DateTime now, string message)
    {
        navigation.StopMoving();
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
            mesh.NewWalk();
            walker.Begin(now);
            lastMoved = now;
            lastPosition = objects.LocalPlayer?.Position ?? Vector3.Zero;
        }
    }

    private void Wait(DateTime now, int ms = 0) => nextAction = now + (ms > 0 ? TimeSpan.FromMilliseconds(ms) : Throttle);
}
