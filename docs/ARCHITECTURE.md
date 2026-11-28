# RealCrash V - architecture

## The problem

GTA V crashes are cheap: a car bounces off a wall and drives on, or explodes. RealCrash V makes crashes between
other road users read like a physical event: the impact is measured as a change of speed (delta-V), the body
crumples where it was hit, parts fail (radiator, oil, fuel tank, tyres, steering), occupants are injured in
proportion to delta-V and the seat belt, drivers get out and argue or call 911, and a rollover crushes the roof. It
is a single SHVDN3 script (`RealCrashV.RealCrash`, split over `RealCrash.cs` and `CrashAftermath.cs`) with its pure
math in `CrashRules.cs`.

## Files

| File | Role |
| --- | --- |
| `src/CrashRules.cs` | Crash math with no GTA types (tested): delta-V on a ring buffer, severity, impact zones, crumple scale per vehicle class, engine damage, limp mode, overheating, occupant injury, belt usage, ejection, handling-multiplier sanity, teleport filter, airbag/injury/rollover odds, black-box line |
| `src/RealCrash.cs` | Main loop, settings, vehicle tracking, impact detection, deformation, mechanical failures, NPC reactions, seat belt, HUD |
| `src/CrashAftermath.cs` | Black box recorder, lasting injuries (kept for design reasons, see below), rollovers, knocked-out drivers, fender benders, 911 calls, hit-and-run |
| `tests/CrashTests.cs` | Test bench for `CrashRules` (70 checks) |

## Main loop

Vehicles within `[Performance] TrackRadius` (110 m, at most `MaxTrackedVehicles` = 48) are scanned every
`ScanIntervalMs` (400 ms) and their velocity is kept in a short ring buffer. An impact is the largest velocity change
between the newest sample and older samples inside `ImpactWindowMs` (130 ms), measured over `PeakHoldMs` before damage
is applied; the same hit is never counted twice (`CooldownMs`). Teleports and scripted speed changes (tow trucks, car
carriers, frozen vehicles) are rejected by a plausibility filter, and with `RequireCollisionFlag = false` very
violent decelerations are accepted even without a collision record. The consequences run in a fixed order: crumple
zones, engine damage by proximity to the engine block, fuel tank, radiator and oil, stall, wheels/tyres/steering,
doors/bonnet/boot/glass, occupants, then reactions of ambient drivers. A 4 Hz simulation continues the damage over
time (coolant loss, overheating, a wrecked engine that keeps dying, misfire stutter).

## Key design decisions

- **Delta-V, the quantity crash science uses.** Severity ramps from `MinImpactKmh` (12) to `FatalImpactKmh` (85) and
  drives every effect, so a 30 km/h bump and a 90 km/h wall do not need separate scripts. Gentle braking (0.9 g)
  is tested never to look like a crash.
- **Handling edited in memory, never on disk.** `fDeformationDamageMult` of each model is multiplied in memory (and
  capped), after a sanity check that the values read look like multipliers; originals are restored when the script
  stops. No `.meta` or `.rpf` is touched.
- **Deterministic belt usage.** `CrashRules.IsBelted` hashes the ped handle, so the same NPC does not change belt
  status between two crashes.
- **Failures cascade.** A punctured radiator loses coolant, overheats and kills the engine; a rear hit can puncture
  the tank (a fuel leak, never a forced explosion); `EngineHealthFloor` keeps the engine above the fire range.

## Player policy (important)

RealCrash was refactored on 2026-11-14 so that it applies to NPCs only; this is the project owner's "nothing can kill
me" rule. In code:

- Occupant injury and ejection loops skip the player (`if (isPlayer) continue;`), so the player takes no crash
  injury and cannot die from one. The `[Player]` settings for injuries (`Injury`, `CanDieInCrash`, `LastingInjuries`,
  `EjectionWhenUnbelted`, `DazeScreenEffect`, `BriefControlLoss`) are legacy options of the first version and have no
  effect in this build. If they were reactivated, `CanDieInCrash = false` keeps health above the fatal threshold + 20.
- Crumple zones, body parts, bent/broken wheels are applied to NPC cars only. Mechanical failures hit the player's car
  only if `[Player] MechanicalDamage = true` (default false).
- While the player drives a car, that model's handling is put back to vanilla (NPC cars of the same model lose the
  boost meanwhile).
- The shipped INI keeps the project defaults, including `CanDieInCrash = true` and `MechanicalDamage = false`; since
  the player injury code is skipped, the first setting does not make the player vulnerable.

What does reach the player: the seat belt key (Ctrl+Shift+L), an optional red SEATBELT warning, the HUD
diagnostics if enabled, and the consequence of an accident the player caused: if the player leaves the scene
(more than 90 m away) while a victim is around, the other driver or witnesses report the plate and the wanted level
is raised to 1 star (2 if a pedestrian was hurt or the crash was serious). Staying within 25 m for 20 s with the car
stopped settles it ("accident report"). This is the log's `HIT_AND_RUN` event.

## Interop

No AppDomain keys. The ini mentions `GameplayFixesV` (it already blocks player ejection).

## Test bench

`tests/CrashTests.cs` runs the math without the game: severity thresholds and midpoint; impact zones and contact
projection on a 2 x 4.6 x 1.5 box; deformation growth, cap and dead zone; engine damage, floor, proximity and
torque; coolant and overheating; injury scale, seat belt effect, ejection clamps; belt determinism; handling boost,
cap and plausibility filter; vehicle classes; teleport filter; peak delta-V on a ring buffer (25 to 5 m/s = 72 km/h);
brake-not-crash; airbag, injury and rollover odds; the black-box line.

## Limitations

- Crash effects on the player are intentionally absent, so the BeamNG-style experience is for what you watch.
- GTA physics decides the actual bounce; the mod adds damage after the fact.
- Detection thresholds were tuned on one laptop; very high NPC density can saturate the tracked-vehicle cap.
