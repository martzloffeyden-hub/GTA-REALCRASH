<p align="center"><img src="docs/media/banner.png" alt="RealCrash V - BeamNG-style crash consequences for every car you see crash" width="100%"></p>

<p align="center">
  <a href="https://github.com/martzloffeyden-hub/GTA-REALCRASH/releases/latest"><img alt="download" src="https://img.shields.io/badge/download-v1.0.0-FFC24D?style=for-the-badge&labelColor=0B1220"></a>
  <a href="#status"><img alt="status" src="https://img.shields.io/badge/status-field--tested-7CFFB2?style=for-the-badge&labelColor=0B1220"></a>
  <img alt="tests" src="https://img.shields.io/badge/tests-70%20checks-7CFFB2?style=for-the-badge&labelColor=0B1220">
  <img alt="warnings" src="https://img.shields.io/badge/warnings-0-7CFFB2?style=for-the-badge&labelColor=0B1220">
  <img alt="GTA V" src="https://img.shields.io/badge/GTA%20V-Legacy-E8F1FF?style=for-the-badge&labelColor=0B1220">
  <a href="#compatibility"><img alt="Enhanced" src="https://img.shields.io/badge/Enhanced-compiles-00D2E6?style=for-the-badge&labelColor=0B1220"></a>
  <a href="LICENSE"><img alt="license" src="https://img.shields.io/badge/license-MIT-E8F1FF?style=for-the-badge&labelColor=0B1220"></a>
</p>

<p align="center">
  <a href="https://github.com/martzloffeyden-hub/GTA-REALCRASH/releases/latest"><b>Download</b></a> &nbsp;·&nbsp; <a href="#install">Install</a> &nbsp;·&nbsp; <a href="#controls">Controls</a> &nbsp;·&nbsp; <a href="#configuration">Configuration</a> &nbsp;·&nbsp; <a href="docs/ARCHITECTURE.md">Architecture</a> &nbsp;·&nbsp; <a href="https://github.com/martzloffeyden-hub/LOS-SANTOS-ATELIER">Driving mods in Los Santos Atelier</a>
</p>

---

**RealCrash V** · Crashes between traffic cars are measured by delta-V and answered with crumpled bodies, burst radiators, flat tyres, stalled engines, injured and ejected occupants, rollovers, 911 calls and drivers arguing at the roadside. The player is never injured or killed by a crash.

## Highlights

- Impact detection from velocity change over a ring buffer, with teleport and scripted-stop filters
- Localized crumple zones, doors, bonnet and glass, scaled by impact energy and vehicle class
- Radiator leak to overheating, oil leak, fuel tank leak, stall, tyre bursts and bent steering
- Occupant injury by delta-V and seat belt; knocked-out drivers slump on the horn
- Rollovers, fender benders, 911 ambulance and police calls, hit-and-run consequences
- Handling multipliers edited in memory only and restored on exit

## Status

> [!NOTE]
> **Field-tested.** Played in the project owner's game (GTA V Legacy) across several sessions. RealCrashV.log has 786 lines over 2026-11-13 to 2026-11-16: 338 crash events, 123 rollovers, 222 911 calls, 34 hit-and-run events, 32 knockouts and 28 fender benders; no errors.

## Install

**1. Script-mod basics** (GTA V Legacy, story mode):

|  | Version |  |
|---|---|---|
| ScriptHookV | matching your game build | [link](http://www.dev-c.com/gtav/scripthookv/) |
| ScriptHookVDotNet 3 | 3.7.0 nightly (built against nightly.188) | [link](https://github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases) |

**2. [Download RealCrash V](https://github.com/martzloffeyden-hub/GTA-REALCRASH/releases/latest)** (`GTA-REALCRASH-v1.0.0.zip`), right-click the zip → *Properties* → *Unblock*, then copy its `scripts` folder into your GTA V folder. It adds:

```
scripts/RealCrashV.dll
scripts/RealCrashV.ini
```

**3. Play.** Load story mode and press <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>L</kbd> to toggle the player's seat belt.

Uninstall: delete those files (or run `scripts\uninstall.ps1 -GameDir "<GTA V>"` from a clone, which moves them aside). Your existing `.ini` is never overwritten by `scripts\install.ps1`.

> [!WARNING]
> Single-player only. Never load script mods in GTA Online.

## Controls

| Keys | Action |
|---|---|
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>L</kbd> | Toggle the player's seat belt |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>R</kbd> | Mod on/off |

## How it works

Tracked vehicles within 110 m are scanned every 400 ms and their velocities stored in a ring buffer; a delta-V above the threshold inside a 130 ms window is an impact. CrashRules turns it into severity, zone and per-effect amounts; RealCrash applies them in a fixed order and a 4 Hz loop continues coolant loss and overheating. All player-facing injury and mechanical effects are skipped, so only NPCs and NPC cars suffer.

The full design (main loop, engine facts it relies on, decisions and their reasons) is in **[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)**.

**Player safety.** Occupant injury and ejection skip the player (if (isPlayer) continue), so a crash cannot injure or kill the player. Crumple, part and wheel damage are NPC-car only; mechanical failures hit the player's car only if MechanicalDamage = true (default false). The player's car model is put back to vanilla handling while driven. The [Player] injury options are legacy and inactive in this build. One consequence remains: leaving the scene of an accident you caused can raise the wanted level (hit-and-run).

## Configuration

Everything lives in `scripts/RealCrashV.ini` (created by the zip, commented in English, never overwritten by the installer).

<details><summary>All 61 settings</summary>

| Key | Default | Meaning |
|---|---|---|
| `[General]` `Enabled` | `true` | Enabled |
| `[General]` `ShowDamageReport` | `true` | Notification "IMPACT 54 km/h (front) - radiator burst, front-left tyre flat" |
| `[General]` `DebugOverlay` | `false` | Diagnostic text at the top left (tracked vehicles, last impact) |
| `[General]` `LogCrashes` | `true` | Log scripts\RealCrashV.log (player's impacts and impacts > 35 km/h) |
| `[Detection]` `MinImpactKmh` | `12` | An impact = a sudden change of speed (delta-V) within ImpactWindowMs. Below MinImpactKmh: original GTA behaviour. |
| `[Detection]` `MinLandingImpactKmh` | `22` | Landing after a jump (impact from below): higher threshold |
| `[Detection]` `FatalImpactKmh` | `85` | Delta-V considered "fatal" (maximum severity of all effects) |
| `[Detection]` `ImpactWindowMs` | `130` | ImpactWindowMs |
| `[Detection]` `PeakHoldMs` | `90` | Time spent measuring the impact peak before applying damage |
| `[Detection]` `CooldownMs` | `250` | CooldownMs |
| `[Detection]` `RequireCollisionFlag` | `false` | true = only accept impacts reported by the game's physics engine. false = also accepts very violent decelerations (more robust). |
| `[Deformation]` `ExtraDeformation` | `1.0` | Extra localized deformation (crumple zones). 0 = none. |
| `[Deformation]` `CrumpleZones` | `true` | Several impact points + intrusion into the cabin on a violent impact |
| `[Deformation]` `PedestrianImpactDents` | `true` | Bonnet dented / windscreen starred when a pedestrian is hit |
| `[Deformation]` `WheelsCanBend` | `true` | Bent wheels and wheels that can come off (GTA physics) |
| `[Deformation]` `WheelsCanBreakOff` | `true` | WheelsCanBreakOff |
| `[Deformation]` `SkipIfModelDeformationBelow` | `0.2` | Added vehicles whose creator disabled deformation: no extra deformation |
| `[Handling]` `Enabled` | `true` | Multiplies fDeformationDamageMult of each model IN MEMORY (no .meta file or .rpf modified, original values restored when the script stops). |
| `[Handling]` `DeformationMultiplier` | `2.0` | DeformationMultiplier |
| `[Handling]` `DeformationCap` | `2.6` | DeformationCap |
| `[Handling]` `CollisionDamageMultiplier` | `1.0` | CollisionDamageMultiplier |
| `[Handling]` `EngineDamageMultiplier` | `1.0` | EngineDamageMultiplier |
| `[Mechanical]` `EngineDamage` | `1.0` | Engine damage depends on the distance between the impact and the engine block |
| `[Mechanical]` `EngineHealthFloor` | `30` | Minimum engine health after an impact (above 0 = no fire caused) |
| `[Mechanical]` `StallMinKmh` | `22` | StallMinKmh |
| `[Mechanical]` `RadiatorMinKmh` | `22` | RadiatorMinKmh |
| `[Mechanical]` `WindscreenBreakKmh` | `45` | WindscreenBreakKmh |
| `[Mechanical]` `RadiatorAndOverheat` | `true` | Punctured radiator -> coolant loss -> overheating -> engine dies |
| `[Mechanical]` `OilLeaks` | `true` | OilLeaks |
| `[Mechanical]` `FuelTankLeaks` | `true` | Violent rear impact -> punctured fuel tank (fuel leak, no forced explosion) |
| `[Mechanical]` `TyreDamage` | `true` | TyreDamage |
| `[Mechanical]` `SteeringMisalignment` | `true` | Bent front axle: the car pulls to one side |
| `[Mechanical]` `MaxSteeringPull` | `0.22` | MaxSteeringPull |
| `[Mechanical]` `PowerLossWhenDamaged` | `true` | Power loss when the engine is damaged (limp mode) |
| `[Mechanical]` `DeadEngineHealth` | `100` | Below this: the engine no longer restarts |
| `[Mechanical]` `DoorsHoodTrunkBreak` | `true` | DoorsHoodTrunkBreak |
| `[Mechanical]` `WindowsBreak` | `true` | WindowsBreak |
| `[Occupants]` `Enabled` | `true` | Enabled |
| `[Occupants]` `NpcInjury` | `1.0` | NPC injuries proportional to delta-V (seat belt = -55 %) |
| `[Occupants]` `NpcSeatbeltPercent` | `90` | NpcSeatbeltPercent |
| `[Occupants]` `NpcEjection` | `true` | NPCs without a seat belt are thrown through the windscreen in a violent frontal impact |
| `[Occupants]` `EjectionMinKmh` | `50` | EjectionMinKmh |
| `[Occupants]` `BloodAndBruises` | `true` | BloodAndBruises |
| `[Player]` `LastingInjuries` | `false` | LastingInjuries |
| `[Player]` `MechanicalDamage` | `false` | Mechanical failures (engine, radiator, oil, stall, tyres, steering): false = NPCs only |
| `[Player]` `Injury` | `0.85` | Player injuries (1.0 = same as NPCs) |
| `[Player]` `CanDieInCrash` | `true` | false = the impact cannot kill the player (health kept above the fatal threshold) |
| `[Player]` `AutoBuckleSeatbelt` | `true` | AutoBuckleSeatbelt |
| `[Player]` `EjectionWhenUnbelted` | `true` | Left at false: GameplayFixesV already blocks the player's ejection (existing choice) |
| `[Player]` `CameraShake` | `true` | CameraShake |
| `[Player]` `DazeScreenEffect` | `false` | Blurred vision after a big impact |
| `[Player]` `BriefControlLoss` | `false` | Stunned for a short moment after an impact > 45 km/h |
| `[Player]` `ControlLossMaxMs` | `1200` | ControlLossMaxMs |
| `[Player]` `SeatbeltWarning` | `true` | Red "SEATBELT" text if not buckled while driving |
| `[NPC]` `Reactions` | `true` | NPC drivers: brake, hazard lights, get out of the vehicle on heavy damage, call for help |
| `[NPC]` `ReactionMinKmh` | `20` | ReactionMinKmh |
| `[Performance]` `TrackRadius` | `110` | TrackRadius |
| `[Performance]` `MaxTrackedVehicles` | `48` | MaxTrackedVehicles |
| `[Performance]` `ScanIntervalMs` | `400` | ScanIntervalMs |
| `[Keys]` `Seatbelt` | `Control+Shift+L` | Format: Control+Shift+L  (free keys according to the key audit of your mods) |
| `[Keys]` `ToggleMod` | `Control+Alt+R` | ToggleMod |

</details>

INI key names are kept from the original release so existing configurations keep working.

## Compatibility

|  |  |
|---|---|
| GTA V Legacy | supported (built and checked against game build 1.0.3889) |
| ScriptHookVDotNet | 3.7.0 nightly (built against nightly.188) |
| GTA V Enhanced | compiles against ScriptHookVDotNet Enhanced 3.9.0; not run in game yet |

Every PC owner of GTA V Enhanced also owns GTA V Legacy (Steam, Epic and Rockstar Launcher list both), which is where the script-mod ecosystem lives.

## Build from source

```powershell
.\scripts\build.ps1 -GameDir "C:\Path\To\Grand Theft Auto V"
.\scripts\install.ps1 -GameDir "C:\Path\To\Grand Theft Auto V"
```

The build uses the .NET Framework 4 compiler that ships with Windows, treats every warning as an error, runs the test benches, checks the script entry points by reflection and writes `build\BUILD_REPORT.txt` with SHA-256 hashes. The game folder is only read, for compile-time references. Add `-ShvdnEnhancedDir <folder>` to probe the API against ScriptHookVDotNet Enhanced.

**Test bench:** 70 automated checks in `tests/CrashTests.cs` - CrashRules math: severity, zones, deformation, engine damage, overheating, injuries, belts, ejection, handling sanity, teleport filter, delta-V ring buffer, braking-is-not-a-crash, airbag/injury/rollover odds, black-box line.

## Limitations

- The player never feels crash injuries by design
- Hit-and-run can give the player 1-2 wanted stars
- GTA physics decides the bounce; damage is applied after the fact
- Tuned on one laptop; dense traffic can reach the tracked-vehicle cap

## Roadmap

- Optional opt-in player injuries
- Enhanced SHVDN runtime test

## Credits

Concept, game design, rules and in-game testing by **[martzloffeyden-hub](https://github.com/martzloffeyden-hub)**. Code, test benches and documentation written with **[Claude](https://www.anthropic.com/claude)** (Anthropic) in Claude Code, as an AI pair-programmer. Decisions that shaped this mod:

- The project owner set the 'nothing can kill me' rule: crash death and injuries are NPC-only
- The project owner asked for BeamNG.drive-style realism for crashes between other drivers
- The project owner noted that GameplayFixesV already blocks the player's ejection, so that option stays off

Part of **[Los Santos Atelier](https://github.com/martzloffeyden-hub/LOS-SANTOS-ATELIER)**, an ecosystem of GTA V mods built by one player and Claude.

## Legal

RealCrash V is an independent, non-commercial fan project. It is not affiliated with or endorsed by Rockstar Games or Take-Two Interactive. *Grand Theft Auto* and *GTA V* are trademarks of Take-Two Interactive. This repository contains no game files; the mod uses the game you own at runtime. Code is released under the [MIT License](LICENSE).
