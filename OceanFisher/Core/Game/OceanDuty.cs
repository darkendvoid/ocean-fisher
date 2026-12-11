#pragma warning disable PendingExcelSchema // IKDRoute only exists in the experimental schema
using System;
using System.Collections.Generic;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using IKDRouteSheet = Lumina.Excel.Sheets.Experimental.IKDRoute;

namespace OceanFisher.Core.Game;

/// <summary>
/// Which duties are ocean fishing: the ContentFinderCondition of every IKDRoute (read from the game data, not
/// hardcoded), and what the duty finder has queued or popped. Keeps the runs from treating another queue as ours.
/// </summary>
public static unsafe class OceanDuty
{
    private static HashSet<uint>? ids;

    /// <summary>The ContentFinderCondition ids of the ocean fishing voyages (empty when the sheet couldn't be read).</summary>
    public static IReadOnlySet<uint> ContentIds(IDataManager data)
    {
        if (ids != null) return ids;
        var set = new HashSet<uint>();
        try
        {
            foreach (var route in data.GetExcelSheet<IKDRouteSheet>(ClientLanguage.English))
                if (route.RowId != 0 && route.Instance.RowId != 0) set.Add(route.Instance.RowId);
        }
        catch
        {
            return set;
        }
        if (set.Count > 0) ids = set;
        return set;
    }

    /// <summary>True when something is queued in the duty finder and every queued entry is an ocean voyage.</summary>
    public static bool QueuedIsOcean(IDataManager data)
    {
        var finder = ContentsFinder.Instance();
        if (finder == null) return false;
        var info = finder->GetQueueInfo();
        if (info == null) return false;
        var known = ContentIds(data);
        var any = false;
        foreach (var entry in info->QueuedEntries)
        {
            if (entry.ContentType == ContentsType.None) continue;
            if (entry.ContentType != ContentsType.Regular || !known.Contains(entry.Id)) return false;
            any = true;
        }
        return any;
    }

    /// <summary>True when the duty finder's popped duty is an ocean voyage.</summary>
    public static bool PoppedIsOcean(IDataManager data)
    {
        var finder = ContentsFinder.Instance();
        if (finder == null) return false;
        var info = finder->GetQueueInfo();
        if (info == null) return false;
        var entry = info->PoppedQueueEntry;
        // The popped entry isn't always filled in: then go by what's queued.
        if (entry.ContentType == ContentsType.None) return QueuedIsOcean(data);
        return entry.ContentType == ContentsType.Regular && ContentIds(data).Contains(entry.Id);
    }
}
