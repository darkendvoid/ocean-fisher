# Ocean Fisher

Dalamud plugin (API 15) that does Ocean Fishing end to end, with no profiles to make. It picks a voyage from the
game's schedule, pauses Automator, switches to your Fisher gearset, travels to Limsa Lominsa, tops up bait,
registers with Dryskthota and boards. On deck it walks to the railing and fishes all three stops with a strategy
built from fish data, for the goal you choose. Afterwards it desynthesizes the catch (never the legendary fish),
puts your gearset back and resumes Automator. It needs Lifestream and vnavmesh; Automator and AutoHook are optional.

## Install

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Paste this URL into an empty row and click **+**:

   ```
   https://raw.githubusercontent.com/darkendvoid/DalamudPlugins/main/repo.json
   ```

3. Make sure its **Enabled** box is ticked, then click **Save and Close**.
4. Open `/xlplugins`, search for **Ocean Fisher** and click **Install**. Install **Lifestream** and **vnavmesh** the
   same way if you don't have them.
5. Open it with `/oceanfisher` (or `/ofish`).

## Requirements

| Plugin | Needed for |
| --- | --- |
| Lifestream | **required**: teleporting to Limsa Lominsa and the aethernet |
| vnavmesh | **required**: walking to the NPCs and to the railing on deck |
| Automator | optional: paused before a voyage and resumed afterwards, so the two can share one character |
| AutoHook | optional: switched off while Ocean Fisher fishes and back on afterwards |

You also need a Fisher gearset, and the Ocean Fishing quest done (the Ruby Sea / One River line and the Thavnairian
coast have their own unlock quests; voyages on a line you haven't unlocked are skipped). Desynthesis needs
Culinarian's desynthesis unlocked; without it the fish stay in your bags.

## Goals

Set on the **Settings** tab (*Goal*):

- **Points**: the most points per voyage. Picks the bait with the best expected points per second at each stop, uses
  Double and Triple Hook (and Identical Cast in a spectral current) when the bite is worth it, chases the legendary
  ("blue") fish when it can (optional in this mode), and favours fish that advance your missions.
- **Missing from fish log**: chases the ocean fish you haven't caught yet: bait changes, mooch chains and Fisher's
  Intuition chains included. Voyages with nothing left to catch are skipped; once everything on a stop is caught it
  plays for points.
- **Leveling**: points plus a bonus for every fish landed, for the experience.

## The voyage flow

1. **Hand-off**: pauses Automator if it is running and waits (up to a minute) for the character to be free (not
   crafting, gathering, in combat, casting or in a menu).
2. **Gearset**: switches to the Fisher gearset (remembering the one you wore).
3. **Travel**: teleports to Limsa Lominsa and takes the aethernet to the shard nearest Dryskthota.
4. **Bait**: tops up Ragworm, Krill and Plump Worm at the bait merchant, and the special baits the route's chases need
   at Syneyhil in the Fishermen's Guild.
5. **Registration**: waits for boarding to open, talks to Dryskthota, registers for the route, and accepts the duty
   when it pops.
6. **On deck**: walks to the railing, then fishes each stop: bait, cast, hook by tug and timing, mooch, reel in early
   when the bite window has passed, cordials and Thaliak's Favor for GP, and spectral currents at full tilt.
7. **Results**: closes the results window, waits to be back ashore.
8. **After**: desynthesizes the ocean fish (not legendary ones, not your keep list), restores the gearset, switches
   AutoHook back on and resumes Automator.

Any failure ends the voyage cleanly: it stops moving, closes the NPC windows, puts everything back and says why in the
Activity log and in chat. If you are already aboard when you start it, it goes straight to fishing.

## Windows

**Main window** (`/oceanfisher`):

- **Status**: the phase, **Start** / **Stop**, the **Auto-join** switch, the voyage under way (stop, time left, spectral
  current, points, fish landed, missions with progress, the strategy's current plan) or the next voyage, and the
  Activity log.
- **Voyages**: the next twelve boardings on both lines: time, route, the three stops with their time of day, blue fish
  available, how many fish you still lack, and the score for the goal. The voyage Auto-join would take is highlighted.
- **Fish**: pick a route; per stop (normal water and spectral current) every fish with stars, bait, tug, bite window,
  points and whether it is in your fish log. Estimated points are dimmed with a `~` (hover: "Estimated — learned in play").
- **Settings**: every option, grouped, each with a tooltip (below).
- **About**: what it does, commands and credits.

**Overlay**: a small window while aboard (Settings → *Show the voyage overlay*): the stop, time left and spectral
timer, the plan, GP and points.

## Settings

| Group | Option | What it does |
| --- | --- | --- |
| Goal & schedule | Goal | Points, Missing from fish log, Leveling |
| | Line | Auto (better of the two), Indigo line, Second line (Ruby / One River / Thavnair) |
| | Auto-join voyages | join voyages by itself |
| | Lead time (minutes) | start this long before boarding opens (default 3) |
| Hand-off | Pause Automator | pause it for the voyage and resume it after; re-paused if something resumes it |
| | Switch AutoHook off | off while fishing, back on after (only if it was on) |
| | Switch to the Fisher gearset / Restore the gearset afterwards | |
| Bait | Ragworm / Krill / Plump Worm stock | buy up to this many before each voyage (default 99) |
| | Buy special baits, Special bait stock | Syneyhil's baits for the route's chases (default 20 each) |
| Actions | Double Hook, Triple Hook, Identical Cast, Thaliak's Favor, Cordials | which GP actions it may use |
| | Chase blue fish in Points mode | |
| | Triple / Double Hook minimum value | expected points a bite needs before the hook is used (700 / 200) |
| After the voyage | Desynthesize the catch, keep list | legendary fish are always kept |
| Advanced | Show the voyage overlay, Debug logging | debug logging writes decisions to the Dalamud log (`/xllog`) |
| | Learned fish | values learned in play; can be cleared |

## Commands

| Command | What it does |
| --- | --- |
| `/oceanfisher` (`/ofish`) | open or close the main window |
| `/oceanfisher go` | start the next voyage now (waits at the dock if boarding hasn't opened); aboard, fishes from there |
| `/oceanfisher stop` | stop, close the NPC windows and hand everything back |
| `/oceanfisher fish` | the on-deck part only, for a voyage you boarded yourself |
| `/oceanfisher auto on` / `off` | join voyages automatically (no argument toggles) |
| `/oceanfisher help` | list the commands |

## IPC for other plugins

Every call starts with `OceanFisher.`.

| Name | Type | What it gives or does |
| --- | --- | --- |
| `OceanFisher.IsBusy` | `bool` | a voyage is under way |
| `OceanFisher.GetState` | `string` | the phase: `Idle`, `Hand-off`, `Gearset`, `Travel to Limsa`, `Buying bait`, `Walk to Dryskthota`, `Waiting for boarding`, `Register`, `Waiting for the voyage`, `Aboard`, `Taking position`, `Waiting for the next stop`, `Fishing`, `Results`, `Waiting ashore`, `Desynth`, `Restoring gearset`, `Hand-back`, `Aborting` |
| `OceanFisher.NextVoyageUnix` | `long` | boarding start (Unix seconds) of the next voyage it would join; 0 when none |
| `OceanFisher.Start` | `bool` | like `/oceanfisher go`; true when it started |
| `OceanFisher.Stop` | `bool` | like `/oceanfisher stop`; true when a voyage was stopped |
| `OceanFisher.StateChanged` | event `(string state)` | sent whenever the phase changes |

## Data sources and credits

Fish data is built into the plugin by `tools/build_fish_data.py` from pinned sources in `tools/sources/`, together
with the live game tables read at runtime.

- **pf-n.co ocean fishing (Lulu's Tools, by Lulu Pillow)**: per-spot fish, points, tugs, double / triple hook yields,
  bite times and the voyage pattern it was checked against.
- **Tyo'to Tayuun's Ocean Fishing Spreadsheet**: the community data behind it.
- **Teamcraft bite data, via AutoHook (BSD-3)**: bite windows, tug types, mooch chains, intuition requirements and
  per-bait catch samples.

The **Thavnairian coast** routes exist only in Teamcraft's data, without points or Double / Triple Hook yields. Their
points are estimates (by stars and spot type) until the plugin has seen them in play: it reads the points the game
awards per fish at the end of each stop and the numbers landed by each Double / Triple Hook, keeps them in its
configuration and uses them from then on. The Fish tab shows estimates dimmed with a `~`.

## Building

```
cd OceanFisher && dotnet build -c Release     # the plugin (dist/)
cd OceanFisher.Tests && dotnet test           # the unit tests (strategy, data, schedule)
```

`DESIGN.md` has the design: game facts, the strategy model and the build stages.

## License

AGPL-3.0-or-later. See `LICENSE`.
