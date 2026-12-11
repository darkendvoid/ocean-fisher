using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace OceanFisher.Core.Game;

/// <summary>
/// An aetheryte or aethernet shard as a place to arrive at: where it stands (X/Z, from its map marker), the
/// PlaceName id Lifestream's aethernet call takes, and the main aetheryte to teleport to first (itself for a main one).
/// </summary>
public sealed record AetherPoint(uint AetheryteId, uint MainId, uint PlaceNameId, uint Territory, Vector2 Position, string Name)
{
    public bool IsMain => AetheryteId == MainId;
}

/// <summary>The aetherytes and aethernet shards of a zone, read from the Aetheryte and MapMarker sheets.</summary>
public static unsafe class AetherPoints
{
    public static bool Attuned(uint aetheryteId)
    {
        var ui = UIState.Instance();
        return ui != null && ui->IsAetheryteUnlocked(aetheryteId);
    }

    /// <summary>Every aetheryte and shard that has a map marker in the territory (attuned or not).</summary>
    public static List<AetherPoint> InTerritory(IDataManager data, uint territory)
    {
        var points = new List<AetherPoint>();
        if (!data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var tt) || tt.Map.ValueNullable is not { } map) return points;
        var aetherytes = data.GetExcelSheet<Aetheryte>();
        var shardByPlaceName = new Dictionary<uint, Aetheryte>();
        var mainOfGroup = new Dictionary<byte, uint>();
        foreach (var a in aetherytes)
        {
            if (a.Territory.RowId != territory) continue;
            if (a.IsAetheryte)
            {
                if (a.AethernetGroup != 0) mainOfGroup.TryAdd(a.AethernetGroup, a.RowId);
            }
            else if (a.AethernetName.RowId != 0)
            {
                shardByPlaceName.TryAdd(a.AethernetName.RowId, a);
            }
        }

        if (!data.GetSubrowExcelSheet<MapMarker>().TryGetRow(map.MapMarkerRange, out var rows)) return points;
        var scale = map.SizeFactor / 100f;
        var seen = new HashSet<uint>();
        foreach (var m in rows)
        {
            Aetheryte a;
            if (m.DataType == 3 && aetherytes.TryGetRow(m.DataKey.RowId, out var main) && main.IsAetheryte) a = main;
            else if (m.DataType == 4 && shardByPlaceName.TryGetValue(m.DataKey.RowId, out var shard)) a = shard;
            else continue;
            if (a.Territory.RowId != territory || !seen.Add(a.RowId)) continue;
            var mainId = a.IsAetheryte ? a.RowId : mainOfGroup.GetValueOrDefault(a.AethernetGroup);
            if (mainId == 0) continue;
            var name = (a.IsAetheryte ? a.PlaceName.ValueNullable?.Name.ExtractText() : a.AethernetName.ValueNullable?.Name.ExtractText()) ?? "";
            var pos = new Vector2((m.X - 1024f) / scale - map.OffsetX, (m.Y - 1024f) / scale - map.OffsetY);
            points.Add(new AetherPoint(a.RowId, mainId, a.AethernetName.RowId, territory, pos, name.Trim()));
        }
        return points;
    }

    /// <summary>
    /// Of <paramref name="points"/>, the attuned one (whose main aetheryte is attuned too) nearest the position, and
    /// its distance from it; null when none.
    /// </summary>
    public static AetherPoint? Best(IEnumerable<AetherPoint> points, Vector3 position, out float distance)
    {
        AetherPoint? best = null;
        distance = float.MaxValue;
        var target = new Vector2(position.X, position.Z);
        foreach (var p in points)
        {
            if (!Attuned(p.AetheryteId) || !Attuned(p.MainId)) continue;
            var d = Vector2.Distance(p.Position, target);
            if (d >= distance) continue;
            distance = d;
            best = p;
        }
        return best;
    }
}
