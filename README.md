# Ocean Fisher

Dalamud plugin (API 15) that does Ocean Fishing end to end, with no profiles to make. It picks a voyage from the
game's schedule, pauses Automator, switches to your Fisher gearset, travels to Limsa Lominsa, tops up bait,
registers with Dryskthota and boards. On deck it walks to the railing and fishes all three stops with a strategy
built from fish data, for the goal you choose. Afterwards it desynthesizes the catch (never the legendary fish),
puts your gearset back and resumes Automator. It needs Lifestream and MappingTheRealm; Automator and AutoHook are optional.

## Install

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Paste this URL into an empty row and click **+**:

   ```
   https://raw.githubusercontent.com/darkendvoid/DalamudPlugins/main/repo.json
   ```

3. Make sure its **Enabled** box is ticked, then click **Save and Close**.
4. Open `/xlplugins`, search for **Ocean Fisher** and click **Install**. Ocean Fisher also needs **Lifestream** and
   **MappingTheRealm**; install them if you don't have them (MappingTheRealm's repository is
   `https://love.puni.sh/ment.json`, added the same way).
5. Open it with `/oceanfisher` (or `/ofish`).

Updates arrive through `/xlplugins` like any other plugin. Releases and changelogs:
[github.com/darkendvoid/ocean-fisher/releases](https://github.com/darkendvoid/ocean-fisher/releases).

## Requirements

| Plugin | Needed for |
| --- | --- |
| Lifestream | **required**: teleporting to Limsa Lominsa and the aethernet |
| MappingTheRealm | **required**: walking to the NPCs and to the railing on deck (custom repository `https://love.puni.sh/ment.json`) |
| Automator | optional: paused before a voyage and resumed afterwards, so the two can share one character |
| AutoHook | optional: switched off while Ocean Fisher fishes and back on afterwards |
| AutoRetainer | optional: a task it is still running (a Grand Company delivery, say) or its multi mode is waited for before setting off |

You also need a Fisher gearset, and the Ocean Fishing quest done (the Ruby Sea / One River line and the Thavnairian
coast have their own unlock quests; voyages on a line you haven't unlocked are skipped). Desynthesis needs
Culinarian's desynthesis unlocked; without it the fish stay in your bags.

## Goals

Set on the **Settings** tab (*Goal*):

- **Points**: the highest score per voyage. Before a stop's spectral current it fishes for the fish that may start one
  (see Spectral currents below); otherwise it picks the bait with the best expected points per second, uses
  Double and Triple Hook (and Identical Cast in a spectral current, to repeat a catch worth a Triple Hook: the 1050 GP
  the pair costs may count what Thaliak's Favor and a cordial put back after it, as their settings allow, and a
  cordial only when it is off its recast) when the bite is worth it, chases the legendary
  ("blue") fish when it can (optional in this mode), favours fish that advance your missions, and plans for the
  end-of-voyage bonus multipliers (missions, individual catch counts, spectral catches, rare catches) from how the
  voyage is going so far. A catch-count bonus is worth what a catch adds to the chance of reaching it, so next to
  nothing once it is all but sure or out of reach.
- **Missing from fish log**: chases the ocean fish you haven't caught yet: bait changes, mooch chains and Fisher's
  Intuition chains included. A chase that may not fit the time left still goes ahead while it has a fair chance (10%
  or more) of earning the intuition in time, once nothing missing is surer. Auto-join prefers a voyage with fish left
  to catch. When neither voyage of a round has any, it still joins the better one for points (for experience while
  Fisher is below level 100), and a stop with nothing missing is fished the same way.
- **Leveling**: points plus a flat bonus for every fish landed, for the experience.

With Fisher's Intuition up (any goal), only the fish whose requirement earned it is chased: bites that can't be it
(wrong tug, or outside its bite window) are let go at once while the next cast can still bring it (counting the GP and
the second a new Chum takes), and a common fish that does get landed is Surface Slapped
(200 GP) so it stops biting for the rest of the window. While it is still building intuition, a requirement fish that
is still short (say 1 of 3 Metallic Boxfish) is repeated with Identical Cast (350 GP) when that saves real time over
waiting for it to bite again. For a fish missing from the log, a requirement fish that two or more are still needed of
is Double Hooked when that covers them (a fish cast for off the bait only if a Chum is still affordable afterwards), and
a multi hook on the last one needed leaves 400 GP for Surface Slap and two Chums. An intuition is no sure thing: in our logs about 1 cast in 10 under it got the fish (a
60-second intuition lands it about a third of the time, a 15-second one in a spectral current about a tenth), and the
plans count on those odds.

Mooching follows the fish's size: Mooch takes only large-sized catches, Mooch II (100 GP, 3-minute recast) the
average-sized ones. Before casting for a fish a chase means to mooch (Ghoul Barracuda for Gladius, say), Makeshift
Bait (5 Angler's Art) goes up when an average-sized catch couldn't be mooched otherwise: Mooch II is recharging, or the
chain has two mooches. Thaliak's Favor leaves those 5 stacks alone meanwhile, unless Mooch II is only short of GP
(Thaliak's Favor then restores the 150 GP that pays for it). Angler's Art comes one stack per large-sized fish landed. In plain points play Makeshift Bait is used only with 8 or more stacks, before a bait that often brings a fish
worth mooching. Short of Angler's Art, Prize Catch (200 GP) does the same job: the next fish hooked comes out
large-sized, and other bites are let go while it is up. Plans count a mooch with none of these to hand as working only
about half the time.

Chum (100 GP) makes the next fish bite sooner: the wait once the line is in shrinks to roughly 0.5-0.6 of usual
(the game says 40% sooner; the slow fish bite sooner still), while the cast itself, about 1.5 s, stays the same. It goes on before a cast for a fish whose intuition is running (more tries before it ends, with 200 GP kept
only while a Surface Slap is still to come), and before any cast when GP is full and would otherwise go to waste. Bites on a cast under Chum are
matched against the whole of that range, so a bite that may be the fish wanted is never let go for coming too soon.
Prize Catch is a points tool as well, since a large-sized fish is worth double: in a spectral current it goes on
before a cast while 700 GP stay for a Triple Hook (an Identical Cast's cast included), and in normal water when GP is
full (before Chum). Not for Leveling. Prize Catch and Chum each have a toggle in the settings.

**Spectral currents**: nearly all points come in them (40-60 points a second against 1-4 in normal water). Each normal
zone has one "Spectral" fish (Spectral Coelacanth, Spectral Grouper..., and Spectresaur in Outer Rothlyt Sound) whose
catch, by anyone aboard, may start the stop's current; one current per stop, none with under 1:30 left. Until the
current has come, that fish is valued for the current it may start (its chance, about 1 in 8 in our logs, times what
the current adds over normal water), so the bait goes to the one it bites best, and intuition chases for points wait
until the current has come or no longer can. Missing fish still come first in the Missing from fish log goal. *Fish
for spectral currents* turns this off.

A Triple Hook (700 GP) is justified by the fish's own points and the missions, not by the catch-count bonuses: a
bite reaching the minimum, or one whose Triple Hook adds at least 0.6 times the minimum (420) over a plain hook. That
takes the fish that come six or seven at a time (Ghost Shark, Gugrusaurus) and leaves the three-at-a-time ones of 70-80
points. While a missing fish may need the GP (at this stop, or at a later one that would be reached short of 700 GP),
only the minimum counts and GP is used as before.

In a spectral current, GP the rest of the current can't spend on a hook worth the minimum (counting regeneration and
Thaliak's Favor until it ends) goes on a Double or Triple Hook of any bite instead of being left unspent when it ends.

The *Double / Triple Hook minimum value* and *Chase blue fish in Points mode* settings apply to Points and Missing from
fish log; Leveling ignores them (they are greyed out while it is selected). Every setting has a (?) explaining it, also
when it is greyed out. Number boxes are saved a second after you stop typing.

## The voyage flow

1. **Hand-off**: pauses Automator if it is running, closes the crafting log or gathering window it left open, and waits
   for the character to be free (not crafting, gathering, in combat, casting or in a menu). It keeps waiting for as long
   as boarding still leaves time to reach the dock. If AutoRetainer is at work (a Grand Company delivery Automator
   asked for, say), has multi mode on, or Automator holds itself paused for it, it waits: up to 3 minutes (8 for
   Automator's hold), and never so long that the voyage would be missed. Then it stops AutoRetainer's tasks and sets
   off; multi mode is left on, with a warning. Automator is paused again whenever it runs during the voyage. With
   *Pause Automator* off and Automator running, it won't start (both would drive the character).
2. **Gearset**: switches to the Fisher gearset (remembering the one you wore).
3. **Travel**: teleports to Limsa Lominsa and takes the aethernet to the shard nearest Dryskthota.
   **Repair**: if any equipped item is below 25%, Repair All: self-repair with Dark Matter when your crafters and
   Dark Matter cover it, otherwise at the bait merchant (a mender); the log says why it went to the merchant.
4. **Bait**: tops up Ragworm, Krill and Plump Worm at the bait merchant, and the special baits the route's chases need
   at Syneyhil in the Fishermen's Guild.
5. **Registration**: waits for boarding to open, talks to Dryskthota, registers for the route, and accepts the duty
   when it pops.
6. **On deck**: walks to the railing, then fishes each stop: bait, cast, hook by tug and timing, mooch, reel in early
   when the bite window has passed, cordials and Thaliak's Favor for GP, and spectral currents at full tilt.
7. **Results**: closes the results window, waits to be back ashore.
8. **After**: desynthesizes the ocean fish (not legendary ones, not your keep list), restores the gearset, switches
   AutoHook back on and resumes Automator. If Automator was stopped during the voyage it stays stopped; if it was
   reloaded (an update, say), which loses the paused run, it is started again from the beginning of its selected
   sequence, or you are told to start it.

Any failure ends the voyage cleanly: it stops moving, closes the NPC windows, puts everything back and says why in the
Activity log and in chat. A failure on the ship waits there (Automator stays paused, AutoHook off) until you are back
ashore before handing back; an odd error on deck is retried for a few seconds before it counts as a failure. *Stop* hands
back at once. If you are already aboard when you start it (or use `/oceanfisher fish`), it skips the hand-off and travel
but still pauses Automator, switches AutoHook off, fishes, and desynthesizes afterwards.

On deck it walks to the railing whenever it isn't at it (any stop); if casting keeps being refused away from the
railing it walks back, and says so in the Activity log.

## Windows

**Main window** (`/oceanfisher`): a header with the state (green while running, amber while paused, grey while idle),
the run time and the status, or the next voyage while idle, then the tabs. Open, closed or minimized, it comes back the
way it was left when the plugin loads, without taking keyboard focus.

- **Status**: the phase, **Start** / **Stop**, the **Auto-join** switch, the voyage under way (stop, time left, spectral
  current, points, fish landed, missions with progress, the strategy's current plan) or the next voyage, and the
  Activity log.
  A boarding Auto-join was on for and missed gets one line in the Activity log with the reason (what was in the way);
  with *Debug logging* on, changes of Auto-join's state and the other missed boardings go to the Dalamud log.
- **Voyages**: the next twelve boardings on both lines: time, route, the three stops with their time of day, blue fish
  available, how many fish you still lack, and the score for the goal. The voyage Auto-join would take is highlighted
  (skipping a voyage already registered for, one whose auto-join run you stopped, or one auto-join already tried three
  times without getting registered; a run that ends before registering, such as a test press of Start, doesn't count).
  The scoring is cached and refreshed when the slot, goal or settings change.
- **Fish**: pick a route (it switches to the voyage's route when one starts, and marks the stop you are at); per stop (normal water and spectral current) every fish with stars, bait, tug, bite window,
  points, whether it is in your fish log, and a **Keep** checkbox (kept fish are never desynthesized; legendary fish are
  always kept and shown locked). Estimated points are dimmed with a `~` (hover: "Estimated — learned in play"). The Thavnairian coast's
  points start from values measured in play and are learned per fish from what the game awards (a large-sized fish
  counts double).
- **Settings**: every option, grouped, each with a (?) explaining it (below). The plugin installer's Settings button
  opens this tab.
- **About**: what it does, commands and credits.

**Pause** (aboard only, between boarding and the results): nothing is cast, hooked or walked until Resume, so you can
fish by hand; the voyage itself carries on, and the pause ends by itself at the results.

**Overlay**: a small window while aboard (Settings → *Show the voyage overlay*): the stop, time left and spectral
timer, the plan, GP and points. Closing it with its X keeps it closed for that voyage.

**Mini window**: the main window's minimize button (title bar) swaps it for a small floating status window: the phase
and run time, the next voyage, Start / Pause / Stop and Auto-join, and while a voyage is under way its stop, timers, plan, GP and points
(the overlay stays hidden meanwhile). Its restore button, `/oceanfisher` or the plugin installer's Open and Settings
buttons bring the full window back; it stays minimized across reloads. Its close button closes it without bringing the
main window back.

## Settings

| Group | Option | What it does |
| --- | --- | --- |
| Goal & schedule | Goal | Points, Missing from fish log, Leveling |
| | Line | Auto (better of the two), Indigo line, Second line (Ruby / One River / Thavnair) |
| | Auto-join voyages | join voyages by itself |
| | Lead time (minutes) | start this long before boarding opens (default 3) |
| Hand-off | Pause Automator | pause it for the voyage (also when you fish a voyage you boarded) and resume it after; re-paused if something resumes it |
| | Switch AutoHook off | off while fishing, back on after (only if it was on) |
| | Switch to the Fisher gearset / Restore the gearset afterwards | |
| | Repair gear | Repair All below 25% (Dark Matter, else the bait merchant) |
| Bait | Ragworm / Krill / Plump Worm stock | buy up to this many before each voyage (default 99) |
| | Buy special baits, Special bait stock | Syneyhil's baits for the route's chases (default 20 each) |
| Actions | Double Hook, Triple Hook, Identical Cast, Makeshift Bait, Thaliak's Favor, Cordials | which GP actions it may use |
| | Chase blue fish in Points mode | |
| | Triple / Double Hook minimum value | expected points a bite needs before the hook is used (700 / 200; a Triple Hook also goes on a bite it adds 0.6 times its minimum to); not used by Leveling |
| After the voyage | Desynthesize the catch, keep list | after every voyage, on deck-only runs too; the keep list is edited with the Fish tab's **Keep** checkboxes and listed here with Remove buttons; legendary fish are always kept |
| | Show the results for (seconds) | how long the end-of-voyage results window stays up before it's closed (default 15) |
| Advanced | Prevent going AFK during a run | on by default: while a run is under way (including the wait at the dock) the game's inactivity timer is kept at zero, so there's no 5-minute AFK warning or removal for inactivity |
| | Show the voyage overlay, Debug logging | debug logging writes decisions to the Dalamud log (`/xllog`) |
| | Learned fish | values learned in play; can be cleared |

## Commands

| Command | What it does |
| --- | --- |
| `/oceanfisher` (`/ofish`) | open or close the main window (brings it back if minimized) |
| `/oceanfisher go` | start the next voyage now (waits at the dock if boarding hasn't opened); aboard, fishes from there |
| `/oceanfisher stop` | stop, close the NPC windows and hand everything back |
| `/oceanfisher pause` | pause or resume the fishing aboard (fish by hand meanwhile) |
| `/oceanfisher fish` | the on-deck part only, for a voyage you boarded yourself |
| `/oceanfisher auto on` / `off` | join voyages automatically (no argument toggles) |
| `/oceanfisher help` | list the commands (an unknown option says so and lists them too) |

## IPC for other plugins

Every call starts with `OceanFisher.`.

Calls may come from any thread: `Start` and `Stop` run on the game thread (queued to the next framework update when
called from elsewhere); the getters answer with values refreshed every framework update; `StateChanged` is sent on the
next update, not from inside the change.

| Name | Type | What it gives or does |
| --- | --- | --- |
| `OceanFisher.IsBusy` | `bool` | a voyage is under way |
| `OceanFisher.GetState` | `string` | the phase: `Idle`, `Hand-off`, `Gearset`, `Travel to Limsa`, `Buying bait`, `Walk to Dryskthota`, `Waiting for boarding`, `Register`, `Waiting for the voyage`, `Aboard`, `Taking position`, `Waiting for the next stop`, `Fishing`, `Results`, `Waiting ashore`, `Desynth`, `Restoring gearset`, `Hand-back`, `Aborting` |
| `OceanFisher.NextVoyageUnix` | `long` | boarding start (Unix seconds) of the next voyage auto-join would take (same rule); 0 when none |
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
configuration and uses them from then on (a Double / Triple Hook yield only after three observed catches, averaged with
the data's own estimate). The Fish tab shows estimates dimmed with a `~`.

## Building

```
cd OceanFisher && dotnet build -c Release     # the plugin (dist/)
cd OceanFisher.Tests && dotnet test           # the unit tests (strategy, data, schedule)
```

`DESIGN.md` has the design: game facts, the strategy model and the build stages.

## License

AGPL-3.0-or-later. See `LICENSE`.
