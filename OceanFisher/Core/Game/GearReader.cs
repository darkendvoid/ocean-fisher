using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Game;

/// <summary>The condition of the equipped gear and the Dark Matter in the bags, for repairs. Game thread only.</summary>
public static unsafe class GearReader
{
    /// <summary>Each equipped item that can be repaired: its condition, Dark Matter grade and the crafter self-repair needs.</summary>
    public static List<GearCondition> Equipped(IDataManager data)
    {
        var list = new List<GearCondition>();
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (container == null) return list;
        var items = data.GetExcelSheet<Item>();
        var player = PlayerState.Instance();
        for (var i = 0; i < container->Size; i++)
        {
            var slot = container->GetInventorySlot(i);
            if (slot == null || slot->ItemId == 0 || !items.TryGetRow(slot->ItemId, out var item)) continue;
            if (item.ClassJobRepair.RowId == 0 || item.ItemRepair.RowId == 0 || !item.ClassJobRepair.IsValid) continue;
            var job = item.ClassJobRepair.Value;
            var level = 0;
            if (player != null && job.ExpArrayIndex >= 0 && job.ExpArrayIndex < player->ClassJobLevels.Length)
                level = player->ClassJobLevels[job.ExpArrayIndex];
            var crafter = job.Name.ExtractText();
            if (crafter.Length > 0) crafter = char.ToUpperInvariant(crafter[0]) + crafter[1..];
            list.Add(new GearCondition(item.Name.ExtractText(), slot->Condition / 300.0, (int)item.ItemRepair.RowId, crafter,
                Math.Max(1, item.LevelEquip - 10), level));
        }
        return list;
    }

    /// <summary>Dark Matter in the bags by grade (ItemRepairResource row).</summary>
    public static Dictionary<int, int> DarkMatter(IDataManager data)
    {
        var have = new Dictionary<int, int>();
        foreach (var row in data.GetExcelSheet<ItemRepairResource>())
        {
            if (row.Item.RowId == 0) continue;
            var n = NpcScreens.Count(row.Item.RowId);
            if (n > 0) have[(int)row.RowId] = n;
        }
        return have;
    }

    /// <summary>The Dark Matter item's name for a grade ("Grade 8 Dark Matter").</summary>
    public static string GradeName(IDataManager data, int grade)
    {
        var row = data.GetExcelSheet<ItemRepairResource>().GetRowOrDefault((uint)grade);
        var name = row is { } r && r.Item.IsValid ? r.Item.Value.Name.ExtractText() : "";
        return name.Length > 0 ? name : $"grade {grade} Dark Matter";
    }
}
