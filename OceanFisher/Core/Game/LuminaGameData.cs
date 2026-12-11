#pragma warning disable PendingExcelSchema // IKDRoute.PrerequisiteQuest and IKDFishParam only exist in the experimental schema
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using OceanFisher.Core.Pure;
using FishParameterSheet = Lumina.Excel.Sheets.FishParameter;
using IKDFishParamSheet = Lumina.Excel.Sheets.Experimental.IKDFishParam;
using IKDRouteSheet = Lumina.Excel.Sheets.Experimental.IKDRoute;

namespace OceanFisher.Core.Game;

/// <summary>One ocean fish as the game's sheets describe it (English name).</summary>
public sealed record FishMeta(
    uint ItemId, string Name, uint FishParameterId, int OceanStars, bool IsInLog, int Rarity, uint Desynth,
    uint PartyBonus, uint IndividualBonus)
{
    /// <summary>Five stars, or a blue ("Rare") item: the ocean's legendary fish.</summary>
    public bool Legendary => OceanStars >= 5 || Rarity >= 3;

    /// <summary>The IKDContentBonus ids this fish counts for (party and individual, non-zero).</summary>
    public IReadOnlyList<uint> Categories
        => new[] { PartyBonus, IndividualBonus }.Where(b => b != 0).Distinct().ToList();
}

/// <summary>A row of IKDPlayerMissionCondition: its (English) text and how many catches it asks for.</summary>
public sealed record MissionRow(uint Id, string Text, int Target);

/// <summary>
/// The ocean-fishing tables read from the live game data (Lumina), in the contract types: routes with their
/// stops, the route table, fish and their stars, bonus categories, desynthesis value, and mission texts.
/// Built once, lazily, on the framework thread. Names are English whatever the client's language.
/// </summary>
public sealed class LuminaGameData
{
    /// <summary>Routes 1-12 are the Indigo line, 13-18 Ruby Price / One River, 19-21 the Thavnairian coast.</summary>
    public const uint LastIndigoRoute = 12;

    private readonly IDataManager data;
    private readonly IPluginLog log;
    private bool built;
    private readonly Dictionary<uint, RouteInfo> routes = new();
    private readonly List<(uint Indigo, uint Second)> routeTable = new();
    private readonly Dictionary<uint, FishMeta> fish = new();
    private readonly Dictionary<uint, MissionRow> missions = new();
    private readonly Dictionary<uint, string> itemNames = new();

    public LuminaGameData(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
    }

    /// <summary>Every route by id (IKDRoute row).</summary>
    public IReadOnlyDictionary<uint, RouteInfo> Routes
    {
        get { Build(); return routes; }
    }

    /// <summary>The rotating schedule: row n = (Indigo route id, second-line route id).</summary>
    public IReadOnlyList<(uint Indigo, uint Second)> RouteTable
    {
        get { Build(); return routeTable; }
    }

    /// <summary>Every fish caught in any ocean spot (main or spectral), by item id.</summary>
    public IReadOnlyDictionary<uint, FishMeta> Fish
    {
        get { Build(); return fish; }
    }

    public IReadOnlyDictionary<uint, MissionRow> Missions
    {
        get { Build(); return missions; }
    }

    public RouteInfo? Route(uint routeId) => Routes.GetValueOrDefault(routeId);

    public FishMeta? FishOf(uint itemId) => Fish.GetValueOrDefault(itemId);

    /// <summary>English item name (cached), "" when unknown.</summary>
    public string ItemName(uint itemId)
    {
        Build();
        if (itemNames.TryGetValue(itemId, out var cached)) return cached;
        var name = data.GetExcelSheet<Item>(ClientLanguage.English).GetRowOrDefault(itemId)?.Name.ExtractText() ?? "";
        itemNames[itemId] = name;
        return name;
    }

    private void Build()
    {
        if (built) return;
        built = true;
        try
        {
            BuildRoutes();
            BuildFish();
            BuildMissions();
            log.Information("Ocean data from the game: {Routes} routes, {Table} schedule rows, {Fish} fish, {Missions} missions",
                routes.Count, routeTable.Count, fish.Count, missions.Count);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Couldn't read the ocean fishing tables");
        }
    }

    private void BuildRoutes()
    {
        var spots = data.GetExcelSheet<IKDSpot>(ClientLanguage.English);
        var fishingSpots = data.GetExcelSheet<FishingSpot>(ClientLanguage.English);
        foreach (var r in data.GetExcelSheet<IKDRouteSheet>(ClientLanguage.English))
        {
            if (r.RowId == 0) continue;
            var stops = new List<StopInfo>();
            for (var i = 0; i < r.Spot.Count && i < r.Time.Count; i++)
            {
                var spotId = r.Spot[i].RowId;
                if (!spots.TryGetRow(spotId, out var spot)) continue;
                var name = fishingSpots.GetRowOrDefault(spot.SpotMain.RowId)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
                var time = (TimeOfDay)Math.Clamp(r.Time[i].RowId, 1u, 3u);
                stops.Add(new StopInfo(i, spotId, spot.SpotMain.RowId, spot.SpotSub.RowId, time, name));
            }
            routes[r.RowId] = new RouteInfo(r.RowId, r.Name.ExtractText(), r.RowId <= LastIndigoRoute, stops, r.PrerequisiteQuest.RowId);
        }
        foreach (var row in data.GetExcelSheet<IKDRouteTable>(ClientLanguage.English))
            routeTable.Add((row.Route.RowId, row.Unknown0));
    }

    private void BuildFish()
    {
        var items = data.GetExcelSheet<Item>(ClientLanguage.English);
        var fishingSpots = data.GetExcelSheet<FishingSpot>(ClientLanguage.English);
        var parameters = data.GetExcelSheet<FishParameterSheet>(ClientLanguage.English);
        var paramByItem = new Dictionary<uint, FishParameterSheet>();
        foreach (var p in parameters)
            if (p.Item.RowId != 0) paramByItem.TryAdd(p.Item.RowId, p);
        var bonus = new Dictionary<uint, IKDFishParamSheet>();
        foreach (var b in data.GetExcelSheet<IKDFishParamSheet>(ClientLanguage.English))
            bonus.TryAdd(b.Fish.RowId, b);

        foreach (var spot in data.GetExcelSheet<IKDSpot>(ClientLanguage.English))
        {
            if (spot.RowId == 0) continue;
            foreach (var spotId in new[] { spot.SpotMain.RowId, spot.SpotSub.RowId })
            {
                if (!fishingSpots.TryGetRow(spotId, out var fs)) continue;
                foreach (var itemRef in fs.Item)
                {
                    var id = itemRef.RowId;
                    if (id == 0 || fish.ContainsKey(id) || !items.TryGetRow(id, out var item)) continue;
                    var hasParam = paramByItem.TryGetValue(id, out var p);
                    var hasBonus = hasParam && bonus.TryGetValue(p.RowId, out var b);
                    var party = hasBonus ? bonus[p.RowId].PartyBonus.RowId : 0;
                    var individual = hasBonus ? bonus[p.RowId].IndividualBonus.RowId : 0;
                    fish[id] = new FishMeta(id, item.Name.ExtractText(), hasParam ? p.RowId : 0, hasParam ? p.OceanStars : 0,
                        hasParam && p.IsInLog, item.Rarity, item.Desynth, party, individual);
                }
            }
        }
    }

    private void BuildMissions()
    {
        foreach (var m in data.GetExcelSheet<IKDPlayerMissionCondition>(ClientLanguage.English))
            if (m.RowId != 0) missions[m.RowId] = new MissionRow(m.RowId, m.Unknown0.ExtractText(), m.Unknown1);
    }
}
