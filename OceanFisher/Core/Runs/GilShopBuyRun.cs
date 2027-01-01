using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using OceanFisher.Core.Game;
using OceanFisher.Integrations;

namespace OceanFisher.Core.Runs;

/// <summary>An item to top up at a gil shop: buy until the character has <paramref name="Target"/> of it.</summary>
public sealed record ShopWant(uint ItemId, string Name, int Target);

/// <summary>
/// Opens an NPC's gil shop and buys items up to target counts, in batches of at most 99: walks to the NPC, talks
/// to them (picking the shop from their menu), clicks Purchase for each batch and answers the confirmation, waits
/// for the items to arrive, then leaves the shop. Items the shop doesn't sell, no room or no gil are skipped
/// with a warning (the run ends with a warning); nothing is bought when everything is already at its target.
/// Adapted from Automator's BuyStepRun.
/// </summary>
public sealed unsafe class GilShopBuyRun : IStepRun
{
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(15);

    private enum Phase { Talk, Shopping, Leave }
    private enum Buying { Menu, Purchase, Confirm, Delivery }

    private readonly NpcContact contact;
    private readonly NpcScreens screens;
    private readonly IReadOnlyList<ShopWant> wants;
    private readonly IDataManager data;
    private readonly Action<LogLevel, string> log;
    private readonly string npcName;
    private readonly uint npcBaseId;
    private readonly HashSet<string> triedMenu = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, IReadOnlySet<string>> labelCache = new();

    private Phase phase;
    private Buying buying;
    private DateTime phaseSince;
    private DateTime itemSince;
    private DateTime nextAction;
    private int index;
    private int countBefore;
    private int pending;
    private int boughtThisItem;
    private int lastMenu = -1;
    private int totalBought;
    private readonly List<string> warnings = new();
    private bool failed;
    private bool done;

    public GilShopBuyRun(uint npcBaseId, string npcName, Vector3 position, IReadOnlyList<ShopWant> wants, NavigationIpc navigation,
        IObjectTable objects, NpcScreens screens, IDataManager data, Action<LogLevel, string> log)
    {
        this.npcName = npcName;
        this.npcBaseId = npcBaseId;
        this.screens = screens;
        this.wants = wants;
        this.data = data;
        this.log = log;
        contact = new NpcContact(npcBaseId, npcName, position, navigation, objects, screens);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        failed = done = false;
        Message = null;
        index = 0;
        totalBought = 0;
        warnings.Clear();
        triedMenu.Clear();
        lastMenu = -1;
        SkipSatisfied();
        if (index >= wants.Count)
        {
            done = true;
            Message = "Everything is already stocked.";
            return;
        }
        Status = $"Going to {npcName}";
        contact.Begin(now);
        Enter(Phase.Talk, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return warnings.Count > 0 ? StepOutcome.DoneWithWarning : StepOutcome.Done;

        switch (phase)
        {
            case Phase.Talk:
            {
                switch (contact.Tick(now, ShopOrMenuUp))
                {
                    case ContactResult.Failed:
                        return Fail(contact.Message ?? $"Couldn't reach {npcName}.");
                    case ContactResult.Opened:
                        BeginShopping(now);
                        return StepOutcome.Running;
                    default:
                        Status = contact.Status;
                        return StepOutcome.Running;
                }
            }

            case Phase.Shopping:
                return TickShopping(now);

            default: // Leave
            {
                Status = $"Leaving {npcName}";
                if (screens.Leave(now) != null && now - phaseSince < LeaveLimit) return StepOutcome.Running;
                done = true;
                Message = Summary();
                return warnings.Count > 0 ? StepOutcome.DoneWithWarning : StepOutcome.Done;
            }
        }
    }

    public void Pause() => contact.Stop();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => contact.Stop();

    private bool ShopOrMenuUp() => screens.Shop() != null || screens.Menu() != null;

    private StepOutcome TickShopping(DateTime now)
    {
        if (index >= wants.Count)
        {
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        if (now < nextAction) return StepOutcome.Running;
        var want = wants[index];
        var shop = screens.Shop();

        if (shop == null)
        {
            if (screens.AdvanceTalk(now)) return StepOutcome.Running;
            if (buying == Buying.Menu && screens.Menu() is { } menu)
            {
                var pick = ChooseMenuEntry(menu.Entries, want.ItemId);
                if (pick < 0) return SkipItem(now, $"{npcName}'s menu has no shop for it (it offers: {string.Join(" | ", menu.Entries)})");
                lastMenu = pick;
                triedMenu.Add(menu.Entries[pick]);
                GameUi.Fire(menu.Addon.Value, pick);
                nextAction = now + TimeSpan.FromMilliseconds(700);
                return StepOutcome.Running;
            }
            if (now - itemSince > PhaseTimeout) return SkipItem(now, "the shop didn't open");
            if (!screens.InEvent && now - itemSince > TimeSpan.FromSeconds(3))
            {
                // The conversation ended without a shop: talk to them again.
                contact.TalkAgain(now);
                buying = Buying.Menu;
                Enter(Phase.Talk, now);
            }
            return StepOutcome.Running;
        }

        switch (buying)
        {
            case Buying.Menu:
            case Buying.Purchase:
            {
                buying = Buying.Purchase;
                var have = NpcScreens.Count(want.ItemId);
                var need = want.Target - have;
                if (need <= 0) return NextItem(now);
                Status = $"Buying {want.Name}: {have:N0} / {want.Target:N0}";
                var row = NpcScreens.FindRow(shop, want.ItemId, out var price);
                if (row < 0)
                {
                    // This shop doesn't have it: try the NPC's other shops, if there are any left.
                    if (lastMenu >= 0)
                    {
                        screens.Leave(now);
                        contact.TalkAgain(now);
                        buying = Buying.Menu;
                        Enter(Phase.Talk, now);
                        return StepOutcome.Running;
                    }
                    return SkipItem(now, "the shop doesn't sell it");
                }
                var stack = (int)(data.GetExcelSheet<Item>().GetRowOrDefault(want.ItemId)?.StackSize ?? 999);
                var room = NpcScreens.RoomFor(want.ItemId, Math.Max(1, stack));
                var gil = NpcScreens.Gil();
                var quantity = (int)Math.Min(Math.Min(need, NpcScreens.MaxPerPurchase), room);
                if (price > 0) quantity = (int)Math.Min(quantity, gil / price);
                if (quantity <= 0)
                    return SkipItem(now, room <= 0 ? "no room left in the bags" : $"out of gil ({price:N0} each, {gil:N0} left)");
                countBefore = have;
                pending = quantity;
                screens.Buy(row, quantity);
                buying = Buying.Confirm;
                itemSince = now;
                nextAction = now + TimeSpan.FromMilliseconds(250);
                return StepOutcome.Running;
            }

            case Buying.Confirm:
            {
                if (NpcScreens.Count(want.ItemId) > countBefore)
                {
                    buying = Buying.Delivery;
                    return StepOutcome.Running;
                }
                var prompt = screens.YesNo(out var yesno);
                if (prompt == null)
                    return now - itemSince > ItemTimeout ? SkipItem(now, "the purchase didn't go through") : StepOutcome.Running;
                var ours = shop->TransactionItemId == want.ItemId || prompt.Contains(want.Name, StringComparison.OrdinalIgnoreCase);
                GameUi.Fire(yesno.Value, ours ? 0 : 1);
                if (!ours) return SkipItem(now, $"an unexpected question came up (\"{prompt}\"), answered No");
                buying = Buying.Delivery;
                nextAction = now + TimeSpan.FromMilliseconds(250);
                return StepOutcome.Running;
            }

            default: // Delivery
            {
                var count = NpcScreens.Count(want.ItemId);
                var settled = !shop->WaitingForTransactionToFinish;
                if (count >= countBefore + pending || (count > countBefore && settled))
                {
                    boughtThisItem += count - countBefore;
                    buying = Buying.Purchase;
                    return StepOutcome.Running;
                }
                return now - itemSince > ItemTimeout ? SkipItem(now, "the purchase didn't arrive") : StepOutcome.Running;
            }
        }
    }

    /// <summary>
    /// The entry of an NPC menu to open: the one whose text is the name of a gil shop (or of the topic leading to it)
    /// that sells the item, as the game data (client language) has it; entries already tried are skipped. When the
    /// data names none, falls back to a guess that the entry sounds like buying.
    /// </summary>
    private int ChooseMenuEntry(List<string> entries, uint itemId)
    {
        var labels = LabelsFor(itemId);
        if (labels.Count > 0)
        {
            for (var i = 0; i < entries.Count; i++)
                if (!triedMenu.Contains(entries[i]) && labels.Contains(NpcScreens.Clean(entries[i]))) return i;
            return -1;
        }
        var candidates = Enumerable.Range(0, entries.Count).Where(i => !triedMenu.Contains(entries[i])).ToList();
        var shopLike = candidates.FindAll(i => entries[i].Contains("purchase", StringComparison.OrdinalIgnoreCase)
                                               || entries[i].Contains("buy", StringComparison.OrdinalIgnoreCase)
                                               || entries[i].Contains("shop", StringComparison.OrdinalIgnoreCase)
                                               || entries[i].Contains("items", StringComparison.OrdinalIgnoreCase));
        if (shopLike.Count > 0) return shopLike[0];
        var notRepair = candidates.FindAll(i => !entries[i].Contains("repair", StringComparison.OrdinalIgnoreCase)
                                                && !entries[i].Contains("cancel", StringComparison.OrdinalIgnoreCase));
        return notRepair.Count > 0 ? notRepair[0] : -1;
    }

    /// <summary>The menu texts (shop names, topic names above them) that lead from this NPC to a gil shop selling the item.</summary>
    private IReadOnlySet<string> LabelsFor(uint itemId)
    {
        if (labelCache.TryGetValue(itemId, out var cached)) return cached;
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var gilShops = data.GetExcelSheet<GilShop>();
            var shopItems = data.GetSubrowExcelSheet<GilShopItem>();
            void Collect(RowRef r, List<string> path, int depth)
            {
                if (r.RowId == 0) return;
                if (r.Is<GilShop>())
                {
                    if (!shopItems.TryGetRow(r.RowId, out var rows)) return;
                    var sells = false;
                    foreach (var row in rows)
                        if (row.Item.RowId == itemId) { sells = true; break; }
                    if (!sells) return;
                    foreach (var l in path) labels.Add(l);
                    var name = NpcScreens.Clean(gilShops.GetRowOrDefault(r.RowId)?.Name.ExtractText() ?? "");
                    if (name.Length > 0) labels.Add(name);
                    return;
                }
                if (depth >= 2) return;
                if (r.TryGetValue<PreHandler>(out var pre))
                    Collect(pre.Target, path, depth + 1);
                else if (r.TryGetValue<TopicSelect>(out var topic))
                {
                    var name = NpcScreens.Clean(topic.Name.ExtractText());
                    var next = name.Length > 0 ? new List<string>(path) { name } : path;
                    foreach (var shop in topic.Shop) Collect(shop, next, depth + 1);
                }
            }
            if (data.GetExcelSheet<ENpcBase>().TryGetRow(npcBaseId, out var npc))
                foreach (var r in npc.ENpcData) Collect(r, [], 0);
        }
        catch (Exception ex)
        {
            log(LogLevel.Warning, $"Couldn't read {npcName}'s shops from the game data: {ex.Message}");
        }
        labelCache[itemId] = labels;
        return labels;
    }

    private void BeginShopping(DateTime now)
    {
        Enter(Phase.Shopping, now);
        buying = Buying.Menu;
        itemSince = now;
    }

    private StepOutcome NextItem(DateTime now)
    {
        FinishItem();
        index++;
        SkipSatisfied();
        ResetItem();
        itemSince = now;
        buying = Buying.Purchase;
        if (index >= wants.Count) Enter(Phase.Leave, now);
        return StepOutcome.Running;
    }

    private StepOutcome SkipItem(DateTime now, string why)
    {
        var want = wants[index];
        var text = $"Stopped buying {want.Name}: {why}";
        log(LogLevel.Warning, text);
        warnings.Add(text);
        FinishItem();
        index++;
        SkipSatisfied();
        ResetItem();
        itemSince = now;
        buying = Buying.Purchase;
        if (index >= wants.Count) Enter(Phase.Leave, now);
        return StepOutcome.Running;
    }

    private void FinishItem()
    {
        if (boughtThisItem <= 0) return;
        totalBought += boughtThisItem;
        var want = wants[index];
        log(LogLevel.Success, $"Bought {boughtThisItem:N0} {want.Name} (now {NpcScreens.Count(want.ItemId):N0})");
    }

    /// <summary>Moves past the items already at their target (so a visit isn't made for nothing).</summary>
    private void SkipSatisfied()
    {
        while (index < wants.Count && NpcScreens.Count(wants[index].ItemId) >= wants[index].Target) index++;
    }

    private void ResetItem()
    {
        boughtThisItem = 0;
        pending = 0;
        countBefore = 0;
        lastMenu = -1;
        triedMenu.Clear();
    }

    private string Summary()
        => totalBought > 0 ? $"Bought {totalBought:N0} items at {npcName}." : "Nothing needed buying.";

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
