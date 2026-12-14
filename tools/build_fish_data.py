#!/usr/bin/env python3
"""Merge tools/sources/* into OceanFisher/Data/ocean-fish.json (DESIGN.md section 4).

Run as: python3 -I tools/build_fish_data.py
Sources are untrusted data: they are only parsed with json, never executed.
Output is deterministic (no timestamps, sorted keys/ids).
"""
import json
import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "sources")
OUT = os.path.join(HERE, "..", "OceanFisher", "Data", "ocean-fish.json")

TC_BITE_TUG = {36: 1, 37: 2, 38: 3}
TC_HOOK = {4179: 1, 4103: 2}                  # Precision, Powerful
PFN_HOOK = {"Precision": 1, "Powerful": 2}
PFN_TIME = {"D": 1, "S": 2, "N": 3}
TC_TIME = {1: 2, 2: 1, 3: 3}                  # Teamcraft 1 Sunset, 2 Day, 3 Night -> game ids
MIN_SAMPLES = 10
# pf-n still uses the old English name of these items (game name wins in the output).
KNOWN_RENAMES = {40538}  # pf-n "Jade Shrimp" = game "Jade Mantis Shrimp"


def load(name):
    with open(os.path.join(SRC, name), encoding="utf-8") as f:
        return json.load(f)


def die(msg):
    print("ERROR: " + msg, file=sys.stderr)
    sys.exit(1)


def check(cond, msg):
    if not cond:
        die("sanity check failed: " + msg)


def percentile_window(pairs):
    """pairs: flat [sec, count, sec, count...]. Returns (p5, p95) or None if < MIN_SAMPLES."""
    samples = sorted((pairs[i], pairs[i + 1]) for i in range(0, len(pairs), 2))
    total = sum(c for _, c in samples)
    if total < MIN_SAMPLES:
        return None

    def at(p):
        target = max(1, math.ceil(total * p))
        acc = 0
        for s, c in samples:
            acc += c
            if acc >= target:
                return s
        return samples[-1][0]

    return at(0.05), at(0.95)


def yield_of(rng):
    lo, hi = rng
    return hi if lo == hi else int(math.floor((lo + hi) / 2 + 0.5))


def default_points(stars, spectral, intuition, spectral4=120):
    if spectral:
        if stars == 5:
            return 500
        if stars == 4:
            return spectral4
    if stars == 4 and intuition:
        return 250
    return {1: 10, 2: 30, 3: 50, 4: 100, 5: 500}[stars]


def main():
    game = load("game-ocean.json")
    pfn = load("pfn-spreadsheet-data.json")
    pfn_fishes = load("pfn-fishes.json")
    tc_fish = load("teamcraft-ocean-fish.json")
    tc_pools = load("teamcraft-ocean-spot-pools.json")

    meta = {f["itemId"]: f for f in game["fish"]}
    bait_ids = {b["itemId"] for b in game["baits"]}
    spots = {s["fishingSpot"]: s for s in game["spots"]}
    spot_by_name = {}
    for s in game["spots"]:
        check(s["name"] not in spot_by_name, "duplicate spot name " + s["name"])
        spot_by_name[s["name"]] = s
    for s in game["spots"]:
        for it in s["fish"]:
            check(it in meta, "spot %d lists unknown fish %d" % (s["fishingSpot"], it))

    # pf-n English name -> item id (checked against the game's own names)
    pfn_name_to_id = {}
    for k, v in pfn_fishes.items():
        iid = int(k)
        if iid == 0:
            continue
        nm = v["name"]["en"]
        check(nm not in pfn_name_to_id, "duplicate pf-n fish name " + nm)
        pfn_name_to_id[nm] = iid
        if iid in meta and iid not in KNOWN_RENAMES:
            check(meta[iid]["name"] == nm, "name mismatch for %d: %r vs %r" % (iid, meta[iid]["name"], nm))

    def resolve(name, spot):
        """Fish name -> item id, preferring the fish of `spot`, else any unique pf-n/game name."""
        in_spot = [i for i in spot["fish"] if meta[i]["name"] == name]
        if len(in_spot) == 1:
            return in_spot[0]
        if name in pfn_name_to_id and pfn_name_to_id[name] in meta:
            return pfn_name_to_id[name]
        anywhere = sorted({i for i, m in meta.items() if m["name"] == name})
        if len(anywhere) == 1:
            return anywhere[0]
        die("cannot resolve fish name %r (spot %s)" % (name, spot["name"]))

    # Teamcraft bite windows per spot: spot -> (bait, fish) -> (p5, p95)
    tc_windows = {}
    for sid, d in tc_pools["Spots"].items():
        sid = int(sid)
        if sid not in spots:
            continue
        w = {}
        for row in d["BiteTimes"]:
            win = percentile_window(row[2:])
            if win:
                w[(row[0], row[1])] = win
        tc_windows[sid] = w

    # Teamcraft sample counts: spot -> (bait, fish) -> samples; and per fish.
    tc_samples = {}
    for sid, d in tc_pools["Spots"].items():
        sid = int(sid)
        if sid not in spots:
            continue
        cnt = {}
        for row in d["BiteTimes"]:
            cnt[(row[0], row[1])] = sum(row[3::2])
        tc_samples[sid] = cnt

    tc_by_item = {}
    for x in tc_fish:
        if x["ItemId"] in meta:
            check(x["ItemId"] not in tc_by_item, "duplicate teamcraft fish %d" % x["ItemId"])
            tc_by_item[x["ItemId"]] = x

    def cats(item):
        m = meta[item]
        return sorted({c for c in (m["partyBonus"], m["individualBonus"]) if c})

    records = []
    pfn_used = set()
    for sec, lst in pfn.items():
        check(sec in spot_by_name, "pf-n section %r has no matching game spot" % sec)
        spot = spot_by_name[sec]
        check(len(lst) == len(spot["fish"]), "section %r: %d pf-n fish vs %d game fish" % (sec, len(lst), len(spot["fish"])))
        seen = set()
        for e in lst:
            iid = resolve(e["name"], spot)
            check(iid in spot["fish"], "%s not in spot %s" % (e["name"], sec))
            check(iid not in seen, "duplicate %s in %s" % (e["name"], sec))
            seen.add(iid)
            pfn_used.add((spot["fishingSpot"], iid))
            win = tc_windows.get(spot["fishingSpot"], {})

            baits, mooches = {}, {}
            for bk, bv in e["baits"].items():
                if not bv or not bv.get("usable"):
                    continue
                bid = int(bk)
                if bid == 0:
                    continue
                bt = bv.get("biteTime")
                baits[bid] = {"id": bid, "min": bt[0] if bt else None, "max": bt[1] if bt else None,
                              "best": bool(bv.get("best"))}
            for mn, mv in (e.get("mooches") or {}).items():
                if not mv or not mv.get("usable"):
                    continue
                mid = resolve(mn, spot)
                if mid == iid:
                    continue  # pf-n lists a fish as its own mooch source (Snapping Koban): not a real option
                bt = mv.get("biteTime")
                mooches[mid] = {"id": mid, "min": bt[0] if bt else None, "max": bt[1] if bt else None,
                                "best": bool(mv.get("best"))}
            # fill pf-n windows that are missing, and add baits pf-n doesn't list, from Teamcraft
            listed_baits = {int(k) for k in e["baits"] if k != "0"}
            listed_mooch = set(mooches)
            for (b, f), (lo, hi) in sorted(win.items()):
                if f != iid:
                    continue
                if b in meta and meta[b] is not None and b in spot["fish"] and b != iid:
                    tgt, known = mooches, listed_mooch
                elif b in bait_ids:
                    tgt, known = baits, listed_baits
                else:
                    continue
                if b in tgt:
                    if tgt[b]["min"] is None and tgt[b]["max"] is None:
                        tgt[b]["min"], tgt[b]["max"] = lo, hi
                elif b not in known:
                    tgt[b] = {"id": b, "min": lo, "max": hi, "best": False}

            tavail = [PFN_TIME[t] for t in e["timeAvailability"]]
            times = None if sorted(tavail) == [1, 2, 3] else sorted(tavail)
            wa = e["weatherAvailability"]
            wk = {"ALL": 0, "OK": 1, "NOT OK": 2}[wa["type"]]
            intu = []
            for r in e.get("intuitionFishes") or []:
                intu.append({"id": resolve(r["fish"], spot), "count": r["count"]})
            check(bool(intu) == bool(e["intuition"]), "intuition flag mismatch for " + e["name"])
            records.append({
                "itemId": iid, "name": meta[iid]["name"], "spot": spot["fishingSpot"],
                "spectral": spot["spectral"], "stars": meta[iid]["oceanStars"],
                "tug": e["tug"], "hookset": PFN_HOOK[e["hookset"]],
                "points": e["points"], "pointsKnown": True,
                "dh": yield_of(e["doubleHook"]), "th": yield_of(e["tripleHook"]),
                "baits": [baits[k] for k in sorted(baits)], "mooches": [mooches[k] for k in sorted(mooches)],
                "moochOnly": bool(e["moochOnly"]), "intuition": intu,
                "intuitionSeconds": e.get("intuitionDuration") or 0,
                "times": times, "weather": {"kind": wk, "ids": sorted(wa.get("weathers", []))},
                "legendary": meta[iid]["oceanStars"] == 5, "categories": cats(iid),
            })

    # Default points of a spectral 4-star fish without pf-n data: median of pf-n's (non-intuition) spectral 4-stars.
    sp4 = sorted(r["points"] for r in records if r["spectral"] and r["stars"] == 4 and not r["intuition"])
    check(len(sp4) > 0, "pf-n spectral 4-star points")
    spectral4 = sp4[len(sp4) // 2] if len(sp4) % 2 else int(round((sp4[len(sp4) // 2 - 1] + sp4[len(sp4) // 2]) / 2))

    # Fish without pf-n data: Teamcraft
    for s in game["spots"]:
        win = tc_windows.get(s["fishingSpot"], {})
        for iid in s["fish"]:
            if (s["fishingSpot"], iid) in pfn_used:
                continue
            x = tc_by_item.get(iid)
            check(x is not None, "no pf-n or Teamcraft data for %d %s" % (iid, meta[iid]["name"]))
            check(x["BiteType"] in TC_BITE_TUG and x["HookType"] in TC_HOOK, "unknown tug/hook for %d" % iid)
            stars = meta[iid]["oceanStars"]
            init = x["InitialBait"]
            lo, hi = int(x["BiteTimeMin"]), int(x["BiteTimeMax"])
            baits, mooches = {}, {}
            if init in meta:
                check(init in s["fish"], "mooch source %d of %d not in spot" % (init, iid))
                mooches[init] = {"id": init, "min": lo, "max": hi, "best": True}
            else:
                check(init in bait_ids, "unknown bait %d for %d" % (init, iid))
                baits[init] = {"id": init, "min": lo, "max": hi, "best": True}
            # Extra baits from the spot's bite times only when the sample share is meaningful. A fish whose
            # InitialBait is a fish is mooch-only: plain baits there are mislogged mooches.
            smp = tc_samples.get(s["fishingSpot"], {})
            fish_total = sum(n for (b2, f2), n in smp.items() if f2 == iid)
            for (b, f), (wlo, whi) in sorted(win.items()):
                if f != iid or b in baits or b in mooches:
                    continue
                if b in meta and b in s["fish"] and b != iid:
                    mooches[b] = {"id": b, "min": wlo, "max": whi, "best": False}
                elif b in bait_ids and init not in meta:
                    n = smp.get((b, iid), 0)
                    if n >= MIN_SAMPLES and n >= 0.05 * fish_total:
                        baits[b] = {"id": b, "min": wlo, "max": whi, "best": False}
            intu = [{"id": p["ItemId"], "count": p["Quantity"]} for p in (x.get("Predators") or [])]
            for p in intu:
                check(p["id"] in meta, "unknown predator %d for %d" % (p["id"], iid))
            oft = x.get("OceanFishingTime")
            times = [TC_TIME[oft]] if oft else None
            weathers = [w for w in (x.get("Weathers") or []) if w != 145]
            weather = {"kind": 1, "ids": sorted(weathers)} if weathers else {"kind": 0, "ids": []}
            nodh = stars == 5 or (stars == 4 and bool(intu))
            records.append({
                "itemId": iid, "name": meta[iid]["name"], "spot": s["fishingSpot"],
                "spectral": s["spectral"], "stars": stars,
                "tug": TC_BITE_TUG[x["BiteType"]], "hookset": TC_HOOK[x["HookType"]],
                "points": default_points(stars, s["spectral"], bool(intu), spectral4), "pointsKnown": False,
                "dh": 1 if nodh else 2, "th": 1 if nodh else 3,
                "baits": [baits[k] for k in sorted(baits)], "mooches": [mooches[k] for k in sorted(mooches)],
                "moochOnly": bool(mooches) and not baits, "intuition": intu,
                "intuitionSeconds": (15 if stars == 5 else 60) if intu else 0,
                "times": times, "weather": weather,
                "legendary": stars == 5, "categories": cats(iid),
            })

    # Measured points (large-sized fish counted twice) replace the default estimates; they stay estimates.
    measured = load("measured-points.json")["points"]
    for r in records:
        if not r["pointsKnown"] and r["name"] in measured:
            r["points"] = measured[r["name"]]
    check(set(measured) <= {r["name"] for r in records if not r["pointsKnown"]}, "measured points name unknown fish")

    records.sort(key=lambda r: (r["spot"], r["itemId"]))
    keys = [(r["spot"], r["itemId"]) for r in records]
    check(len(keys) == len(set(keys)), "duplicate (spot, item)")
    check(len(keys) == sum(len(s["fish"]) for s in game["spots"]), "record count != spot fish entries")

    # Pools
    pools = []
    for sid_s, d in sorted(tc_pools["Spots"].items(), key=lambda kv: int(kv[0])):
        sid = int(sid_s)
        if sid not in spots:
            continue
        agg = {}
        for bait, fish, _a, _m, count in d["Catches"]:
            c = agg.setdefault(bait, {})
            c[fish] = c.get(fish, 0) + count
        for bait in sorted(agg):
            c = agg[bait]
            pools.append({"spot": sid, "bait": bait, "escapes": c.pop(-1, 0),
                          "catches": {str(k): c[k] for k in sorted(c)}})

    out = {
        "generated": "game " + game["gameVersion"],
        "gameVersion": game["gameVersion"],
        "sources": ["pf-n spreadsheet (pfn-spreadsheet-data.json, pfn-fishes.json, pfn-baits.json)",
                    "Teamcraft via AutoHook (teamcraft-ocean-fish.json, teamcraft-ocean-spot-pools.json)",
                    "game-ocean.json (Lumina export)",
                    "measured-points.json (Thavnairian coast points measured in play)"],
        "fish": records,
        "pools": pools,
    }

    # Sanity checks
    by = {(r["spot"], r["itemId"]): r for r in records}
    distinct = {r["itemId"] for r in records}
    check(len(distinct) == 259, "distinct item ids = %d" % len(distinct))
    pfn_recs = [r for r in records if r["spot"] not in (334, 335, 336, 337)]
    check(len(pfn_recs) == 220 and all(r["pointsKnown"] for r in pfn_recs), "pf-n fish all pointsKnown")
    check(all(not r["pointsKnown"] for r in records if r["spot"] in (334, 335, 336, 337)), "Thavnair pointsKnown false")
    leg = {r["itemId"] for r in records if r["legendary"]}
    check(len(leg) == 13, "legendary count = %d" % len(leg))
    sothis = next(r for r in records if r["name"] == "Sothis")
    names = {i: m["name"] for i, m in meta.items()}
    check([(names[i["id"]], i["count"]) for i in sothis["intuition"]] == [("Heavenskey", 2), ("Navigator's Print", 1)],
          "Sothis intuition %r" % sothis["intuition"])
    check(any(b["id"] == 2603 for b in sothis["baits"]), "Sothis bait Glowworm 2603")
    plac = next(r for r in records if r["name"] == "Placodus")
    check(plac["moochOnly"] and [names[m["id"]] for m in plac["mooches"]] == ["Rothlyt Mussel"], "Placodus mooch")

    akupara = [r for r in records if r["name"] == "Akupara"]
    check(akupara and all(r["moochOnly"] and not r["baits"] for r in akupara), "Akupara is mooch-only")

    os.makedirs(os.path.dirname(os.path.abspath(OUT)), exist_ok=True)
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        json.dump(out, f, sort_keys=True, indent=None, separators=(",", ":"), ensure_ascii=False)
        f.write("\n")

    print("wrote %s" % os.path.normpath(OUT))
    print("fish records: %d (distinct items %d)" % (len(records), len(distinct)))
    print("pointsKnown: %d, estimated: %d" % (sum(r["pointsKnown"] for r in records), sum(not r["pointsKnown"] for r in records)))
    print("legendary: %d, mooch-only: %d, intuition: %d" % (len(leg), sum(r["moochOnly"] for r in records), sum(bool(r["intuition"]) for r in records)))
    print("spots with fish: %d, pools: %d" % (len({r["spot"] for r in records}), len(pools)))


if __name__ == "__main__":
    main()
