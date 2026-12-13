using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;

namespace OceanFisher.Core.Game;

/// <summary>
/// An NPC's menus and its gil shop: the dialogue box, the menus (SelectString, SelectIconString), the yes/no
/// question, the Shop window's list and its purchase button, the bags and the gil. Adapted from Automator's
/// ShopScreens. Game thread only.
/// </summary>
public sealed unsafe class NpcScreens
{
    /// <summary>Most a gil shop sells in one purchase.</summary>
    public const int MaxPerPurchase = 99;

    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(400);

    private readonly GameUi ui;
    private readonly ICondition condition;
    private DateTime lastAction = DateTime.MinValue;

    public NpcScreens(GameUi ui, ICondition condition)
    {
        this.ui = ui;
        this.condition = condition;
    }

    public GameUi Ui => ui;

    /// <summary>In conversation with an NPC (any of its windows open, or the game still in the event).</summary>
    public bool InEvent => condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent];

    /// <summary>The open Shop window's handler, or null.</summary>
    public ShopEventHandler* Shop()
    {
        if (ui.Ready("Shop") == null) return null;
        var proxy = ShopEventHandler.AgentProxy.Instance();
        return proxy == null ? null : proxy->Handler;
    }

    /// <summary>Row of the item in the Shop window's list and its price, or -1 when this shop doesn't list it.</summary>
    public static int FindRow(ShopEventHandler* shop, uint itemId, out int price)
    {
        price = 0;
        if (shop == null) return -1;
        for (var row = 0; row < shop->VisibleItemsCount && row < shop->VisibleItems.Length; row++)
        {
            var index = shop->VisibleItems[row];
            if (index < 0 || index >= shop->ItemsCount || index >= shop->Items.Length) continue;
            ref var item = ref shop->Items[index];
            if (item.ItemId != itemId) continue;
            price = item.PriceBuy;
            return row;
        }
        return -1;
    }

    /// <summary>Clicks Purchase on a row of the Shop window for <paramref name="quantity"/>.</summary>
    public void Buy(int row, int quantity)
    {
        var addon = ui.Ready("Shop");
        if (addon == null) return;
        GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = row },
            new AtkValue { Type = AtkValueType.Int, Int = quantity },
            new AtkValue { Type = AtkValueType.Undefined },
        ]);
    }

    /// <summary>An NPC's menu (SelectIconString for NPCs with several shops, or SelectString), or null.</summary>
    public (Pointer<AtkUnitBase> Addon, List<string> Entries)? Menu()
    {
        var icon = ui.Ready("SelectIconString");
        if (icon != null)
        {
            var menu = &((AddonSelectIconString*)icon)->PopupMenu.PopupMenu;
            var list = new List<string>(menu->EntryCount);
            for (var i = 0; i < menu->EntryCount; i++) list.Add(Clean(GameUi.Text(menu->EntryNames[i].Value)));
            return ((Pointer<AtkUnitBase>)icon, list);
        }
        var select = ui.Ready("SelectString");
        if (select != null)
            return ((Pointer<AtkUnitBase>)select, GameUi.SelectStringEntries(select).ConvertAll(Clean));
        return null;
    }

    /// <summary>The question a SelectYesno is asking, or null when none is open.</summary>
    public string? YesNo(out Pointer<AtkUnitBase> addon)
    {
        var yn = ui.Ready("SelectYesno");
        addon = yn;
        return yn == null ? null : Clean(GameUi.YesNoPrompt(yn));
    }

    /// <summary>Clicks through an NPC's dialogue box if one is up. True while there is one.</summary>
    public bool AdvanceTalk(DateTime now)
    {
        var talk = ui.Ready("Talk");
        if (talk == null) return false;
        var said = TalkText(talk);
        if (said.Length > 0) LastTalk = said;
        if (now - lastAction < Throttle) return true;
        GameUi.ClickThrough(talk);
        lastAction = now;
        return true;
    }

    /// <summary>The text of the last dialogue box seen by <see cref="AdvanceTalk"/> (all its text nodes), or null.</summary>
    public string? LastTalk { get; set; }

    /// <summary>All the text showing in a dialogue box (speaker and line), flattened.</summary>
    public static string TalkText(AtkUnitBase* talk)
    {
        var sb = new System.Text.StringBuilder();
        var nodes = talk->UldManager.NodeList;
        for (var i = 0; nodes != null && i < talk->UldManager.NodeListCount; i++)
        {
            var node = nodes[i];
            if (node == null || node->Type != NodeType.Text) continue;
            var text = GameUi.Text(((AtkTextNode*)node)->GetText());
            if (text.Length > 0) sb.Append(text).Append(' ');
        }
        return string.Join(' ', sb.ToString().Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>One step out of the NPC's windows. Returns what it's doing, or null once out. Call every frame.</summary>
    public string? Leave(DateTime now)
    {
        if (now - lastAction < Throttle) return "leaving the NPC";
        var addon = ui.Ready("SelectYesno");
        if (addon != null)
        {
            GameUi.Fire(addon, 1);
            return Acted(now, "answering No");
        }
        foreach (var name in (string[])["Shop", "ItemSearchResult", "ItemSearch", "Repair"])
        {
            addon = ui.Ready(name);
            if (addon == null) continue;
            addon->Close(true);
            return Acted(now, "closing the shop");
        }
        foreach (var name in (string[])["SelectIconString", "SelectString"])
        {
            addon = ui.Ready(name);
            if (addon == null) continue;
            GameUi.Fire(addon, -1);
            return Acted(now, "closing the menu");
        }
        addon = ui.Ready("Talk");
        if (addon != null)
        {
            GameUi.ClickThrough(addon);
            return Acted(now, "ending the conversation");
        }
        return InEvent ? "waiting for the conversation to end" : null;
    }

    private string Acted(DateTime now, string what)
    {
        lastAction = now;
        return what;
    }

    /// <summary>How many of the item the character has (normal and high quality, bags and armoury).</summary>
    public static int Count(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || itemId == 0) return 0;
        var counted = (long)inv->GetInventoryItemCount(itemId) + inv->GetInventoryItemCount(itemId, true);
        return (int)Math.Min(int.MaxValue, counted);
    }

    public static long Gil()
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetGil();
    }

    /// <summary>How many more of the item fit in the four bags: empty slots plus room on its normal stacks.</summary>
    public static long RoomFor(uint itemId, int stackSize)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        long room = 0;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null) continue;
                if (slot->ItemId == 0) room += stackSize;
                else if (slot->ItemId == itemId && !slot->IsHighQuality()) room += Math.Max(0, stackSize - slot->Quantity);
            }
        }
        return room;
    }

    public static string Clean(string s) => s.Replace("\r", "").Replace("\n", "").Trim();
}
