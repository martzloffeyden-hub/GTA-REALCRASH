using System;
using System.Collections.Generic;
using System.Drawing;
using GTA;
using GTA.Math;
using GTA.Native;

namespace RealCrashV
{
    // RealCrash 2: what happens after the impact.
    // Rollovers crush the roof. A black box (EDR) records your last 5 seconds. Injuries last:
    // concussion, whiplash, broken leg, arm or ribs, until they heal or a hospital treats you (and
    // bills you). Knocked-out drivers slump on the horn. Two drivers in a fender bender get out,
    // inspect the damage and argue. Serious crashes bring an ambulance and the police; leave the
    // scene of an accident you caused and the other driver reports your plate.
    public sealed partial class RealCrash
    {
        private sealed class Injury { public int Kind, Until; }
        private sealed class Knockout { public Ped P; public Vehicle V; public int WakeAt, NextCheck; public bool Horn; }
        private sealed class Mark { public int At; public Vector3 Pos; public float Dv; }
        private sealed class Scene { public Vector3 Pos; public int At, CallAt, StayMs, ReportAt; public bool Player, PedHurt, Settled, Reported, Called, Serious; public Ped Other; public Vehicle OtherVeh; }
        private sealed class Argue { public Ped A, B; public Vehicle VA, VB; public int Stage, NextAt, Until, NextLine; public bool ATurn; }
        private struct EdrSample { public float Kmh; public bool Brake; }

        private const string SlumpDict = "random@crash_rescue@car_death@std_car";
        private static readonly string[] InjuryNames = { "concussion", "whiplash", "broken leg", "broken arm", "broken ribs" };
        private static readonly string[] InjuryEffects = { "dizziness and blurred vision", "stiff neck", "cannot run or jump", "you can no longer aim straight", "short of breath, painful sprint" };
        private static readonly Vector2[] Hospitals = { new Vector2(298f, -584f), new Vector2(-449f, -340f), new Vector2(340f, -1396f), new Vector2(1839f, 3672f), new Vector2(-247f, 6331f) };

        private readonly EdrSample[] edr = new EdrSample[60];
        private int edrHead, edrCount, nextEdr, nextAfter, nextHospital, nextDizzy, ribRunSince, ribBlockUntil, lastPedHitSeen;
        private bool armShake, playerLasting, playerMechanical;
        private readonly List<Injury> injuries = new List<Injury>();
        private readonly List<Knockout> knockouts = new List<Knockout>();
        private readonly Dictionary<int, Mark> marks = new Dictionary<int, Mark>();
        private readonly List<Scene> scenes = new List<Scene>();
        private readonly List<Argue> argues = new List<Argue>();
        private readonly Dictionary<int, float> lastSpeed = new Dictionary<int, float>();
        private readonly HashSet<int> rolled = new HashSet<int>();
        private GTA.UI.TextElement injuryText;

        // =================================================================== on impact
        private void AfterCrash(VehState s, ImpactZone zone, float dvKmh, Vector3 preVel, bool isPlayerVeh, bool rollover, int now)
        {
            Vehicle v = s.Veh;
            if (v == null || !v.Exists()) return;
            bool bike = CrashRules.IsTwoWheeler((int)v.ClassType);
            bool airbag = !bike && (CrashRules.AirbagDeploys(zone, dvKmh) || (rollover && dvKmh > 25f));
            Mark mark = new Mark { At = now, Pos = v.Position, Dv = dvKmh };
            marks[v.Handle] = mark;

            // A parked car that gets hit starts screaming.
            if (!isPlayerVeh && v.Driver == null && dvKmh >= 8f && !v.IsDead)
            {
                Function.Call(Hash.SET_VEHICLE_ALARM, v, true);
                Function.Call(Hash.START_VEHICLE_ALARM, v);
            }

            if (isPlayerVeh)
            {
                // Nothing happens to you: no black-box message, no injury (RealCrash is for NPCs only).
            }
            else if (!bike)
            {
                Ped[] occ = v.Occupants;
                foreach (Ped p in occ)
                {
                    if (p == null || !p.Exists() || p.IsDead || p.IsPlayer || p.IsPersistent) continue;
                    bool belted = CrashRules.IsBelted(p.Handle, npcBeltPercent);
                    if (!Chance(CrashRules.UnconsciousChance(dvKmh, belted, airbag, rollover))) continue;
                    KnockOut(p, v, now);
                    if (p == v.Driver) { s.NpcStage = 0; Hazards(v, true); }
                }
            }

            // Two cars hitting each other at the same moment.
            Vehicle other = Partner(v, mark);
            bool playerInvolved = isPlayerVeh || (other != null && other.Handle == playerVehicle);
            if (playerInvolved && other != null)
            {
                Vehicle npcCar = isPlayerVeh ? other : v;
                OpenScene(npcCar.Position, npcCar.Driver, npcCar, dvKmh >= 55f || rollover, false, now);
            }
            else if (other != null && CrashRules.FenderBender(dvKmh) && !rollover)
                StartArgue(v, other, now);

            if (dvKmh >= 55f || rollover) OpenScene(v.Position, null, null, true, false, now);
        }

        private Vehicle Partner(Vehicle v, Mark mine)
        {
            foreach (KeyValuePair<int, Mark> kv in marks)
            {
                if (kv.Key == v.Handle || mine.At - kv.Value.At > 1500 || kv.Value.Pos.DistanceTo(mine.Pos) > 9f) continue;
                Vehicle o = Entity.FromHandle(kv.Key) as Vehicle;
                if (o != null && o.Exists()) return o;
            }
            return null;
        }

        // =================================================================== black box
        private void RecordEdr(Ped player)
        {
            Vehicle v = player.CurrentVehicle;
            edrHead = (edrHead + 1) % edr.Length;
            edr[edrHead].Kmh = v != null && v.Exists() ? v.Speed * 3.6f : 0f;
            edr[edrHead].Brake = v != null && Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, (int)GTA.Control.VehicleBrake);
            if (edrCount < edr.Length) edrCount++;
        }

        private EdrSample EdrBack(int tenthsAgo)
        {
            int k = Math.Max(0, Math.Min(tenthsAgo, edrCount - 1));
            return edr[(edrHead - k + edr.Length * 2) % edr.Length];
        }

        // Braking started this many seconds before the impact (-1: no braking).
        private string Edr(float dvKmh, bool airbag)
        {
            float brake = -1f;
            int n = Math.Min(50, edrCount);
            if (n > 0 && EdrBack(1).Brake)
            {
                int k = 1;
                while (k < n && EdrBack(k).Brake) k++;
                brake = k / 10f;
            }
            return CrashRules.EdrSummary(EdrBack(50).Kmh, EdrBack(20).Kmh, EdrBack(10).Kmh, brake, dvKmh, CrashRules.PeakG(dvKmh, windowMs), airbag);
        }

        // =================================================================== lasting injuries
        private void PlayerInjuries(ImpactZone zone, float dvKmh, bool airbag, bool rollover, int now)
        {
            bool belted = playerBelted;
            if (Chance(CrashRules.ConcussionChance(dvKmh, belted, airbag, rollover))) AddInjury(0, now);
            if (Chance(CrashRules.WhiplashChance(zone, dvKmh))) AddInjury(1, now);
            if (Chance(CrashRules.LegFractureChance(zone, dvKmh))) AddInjury(2, now);
            if (Chance(CrashRules.ArmFractureChance(zone, zone == ImpactZone.Left, dvKmh))) AddInjury(3, now);
            if (Chance(CrashRules.RibFractureChance(dvKmh, belted))) AddInjury(4, now);
        }

        private void AddInjury(int kind, int now)
        {
            foreach (Injury i in injuries) if (i.Kind == kind) { i.Until = Math.Max(i.Until, now + CrashRules.HealMinutes(kind) * 60000); return; }
            injuries.Add(new Injury { Kind = kind, Until = now + CrashRules.HealMinutes(kind) * 60000 });
            GTA.UI.Notification.PostTicker("~r~Injury: " + InjuryNames[kind] + "~s~ - " + InjuryEffects[kind] + ". A hospital can treat you.", true, false);
            Log("INJURY " + InjuryNames[kind]);
        }

        private bool Has(int kind)
        {
            foreach (Injury i in injuries) if (i.Kind == kind) return true;
            return false;
        }

        private void InjuryFrame(Ped player, int now)
        {
            if (injuries.Count == 0) { if (armShake) { Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, false); armShake = false; } return; }
            if (player.IsDead) { injuries.Clear(); return; }
            for (int i = injuries.Count - 1; i >= 0; i--)
                if (now >= injuries[i].Until) { GTA.UI.Notification.PostTicker("~g~Healed~s~: " + InjuryNames[injuries[i].Kind] + ".", false, false); injuries.RemoveAt(i); }

            bool onFoot = !player.IsInVehicle();
            if (Has(2) && onFoot)
            {
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.Sprint, true);
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.Jump, true);
                Function.Call(Hash.SET_PED_MOVE_RATE_OVERRIDE, player, .72f);
            }
            if (Has(4) && onFoot)
            {
                if (now < ribBlockUntil) Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.Sprint, true);
                else if (player.IsSprinting) { if (ribRunSince == 0) ribRunSince = now; if (now - ribRunSince > 3000) { ribBlockUntil = now + 5000; ribRunSince = 0; } }
                else ribRunSince = 0;
            }
            bool aiming = Game.Player.IsAiming;
            if (Has(3) && aiming && !armShake) { Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "HAND_SHAKE", 1.6f); armShake = true; }
            else if (armShake && (!aiming || !Has(3))) { Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, false); armShake = false; }
            if (Has(0) && now >= nextDizzy)
            {
                nextDizzy = now + 40000 + rng.Next(40000);
                Function.Call(Hash.ANIMPOSTFX_PLAY, DazeFx, 2500, false);
                fxActive = true;
                fxStopAt = Math.Max(fxStopAt, now + 2500);
            }

            if (injuryText == null) injuryText = new GTA.UI.TextElement("", new PointF(18f, 520f), .32f, Color.FromArgb(230, 255, 110, 90), GTA.UI.Font.ChaletLondon, GTA.UI.Alignment.Left, true, false);
            string t = "Injuries:";
            foreach (Injury i in injuries) t += " " + InjuryNames[i.Kind] + " (" + Math.Max(1, (i.Until - now) / 60000) + " min)";
            injuryText.Caption = t;
            injuryText.Draw();
        }

        // Treated (and billed) at any hospital.
        private void Hospital(Ped player)
        {
            if (injuries.Count == 0) return;
            foreach (Vector2 h in Hospitals)
            {
                if (new Vector2(player.Position.X, player.Position.Y).DistanceTo(h) > 35f) continue;
                int bill = 350 * injuries.Count;
                Game.Player.Money = Math.Max(0, Game.Player.Money - bill);
                injuries.Clear();
                GTA.UI.Notification.PostTicker("~g~Treated at the hospital~s~: x-rays, cast, stitches. Bill: " + bill + " $.", true, false);
                Log("HOSPITAL bill=" + bill);
                return;
            }
        }

        // =================================================================== knocked out
        private void KnockOut(Ped p, Vehicle v, int now)
        {
            Function.Call(Hash.REQUEST_ANIM_DICT, SlumpDict);
            p.BlockPermanentEvents = true;
            Knockout k = new Knockout { P = p, V = v, WakeAt = now + 90000 + rng.Next(150000) };
            if (p == v.Driver)
            {
                Function.Call(Hash.START_VEHICLE_HORN, v, 240000, Function.Call<int>(Hash.GET_HASH_KEY, "HELDDOWN"), false);
                k.Horn = true;
            }
            knockouts.Add(k);
            Log("KNOCKOUT horn=" + k.Horn);
        }

        private void Knockouts(int now)
        {
            bool dict = Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, SlumpDict);
            for (int i = knockouts.Count - 1; i >= 0; i--)
            {
                Knockout k = knockouts[i];
                if (!k.P.Exists() || k.P.IsDead || !k.P.IsInVehicle()) { StopHorn(k); knockouts.RemoveAt(i); continue; }
                if (now >= k.WakeAt)
                {
                    StopHorn(k);
                    k.P.Task.ClearAll();
                    k.P.BlockPermanentEvents = false;
                    Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_NATIVE, k.P, "GENERIC_SHOCKED_MED", "SPEECH_PARAMS_FORCE", 0);
                    Function.Call(Hash.TASK_LEAVE_VEHICLE, k.P, k.V, 0);
                    knockouts.RemoveAt(i);
                    continue;
                }
                if (dict && now >= k.NextCheck)
                {
                    k.NextCheck = now + 1500;
                    if (!Function.Call<bool>(Hash.IS_ENTITY_PLAYING_ANIM, k.P, SlumpDict, "loop", 3))
                        Function.Call(Hash.TASK_PLAY_ANIM, k.P, SlumpDict, "loop", 8f, -8f, -1, 1, 0f, false, false, false);
                }
            }
        }

        private static void StopHorn(Knockout k)
        {
            if (k.Horn && k.V != null && k.V.Exists()) Function.Call(Hash.START_VEHICLE_HORN, k.V, 1, Function.Call<int>(Hash.GET_HASH_KEY, "NORMAL"), false);
            k.Horn = false;
        }

        // =================================================================== rollovers
        private void Rollovers(int now)
        {
            for (int i = 0; i < stateList.Count; i++)
            {
                VehState s = stateList[i];
                Vehicle v = s.Veh;
                if (v == null || !v.Exists() || v.IsDead || CrashRules.IsTwoWheeler((int)v.ClassType)) continue;
                float prevSpeed;
                lastSpeed.TryGetValue(s.Handle, out prevSpeed);
                lastSpeed[s.Handle] = v.Speed;
                bool over = CrashRules.RolledOver(v.Rotation.Y);
                if (!over) { rolled.Remove(s.Handle); continue; }
                if (rolled.Contains(s.Handle) || prevSpeed < 4f) { rolled.Add(s.Handle); continue; }
                rolled.Add(s.Handle);
                Rollover(s, prevSpeed * 3.6f, now);
            }
        }

        private void Rollover(VehState s, float kmh, int now)
        {
            Vehicle v = s.Veh;
            ModelInfo m = GetModel(v);
            float dv = Math.Min(90f, kmh * .6f);
            bool isPlayer = v.Handle == playerVehicle;
            if (!isPlayer)   // crushed roof and smashed glass: NPC cars only
            {
                if (s.AllowDeform)
                {
                    SetDamage(v, new Vector3(0f, m.Max.Y * .2f, m.Max.Z), 120f + kmh * 6f, 1.8f);
                    SetDamage(v, new Vector3(0f, m.Min.Y * .3f, m.Max.Z), 90f + kmh * 4f, 1.6f);
                }
                SmashWindow(v, VehicleWindowIndex.Windshield);
                SmashWindow(v, VehicleWindowIndex.FrontLeftWindow);
                SmashWindow(v, VehicleWindowIndex.FrontRightWindow);
            }
            if (occupants) Occupants(s, m, ImpactZone.Roof, 0f, dv, v.Velocity, now);
            AfterCrash(s, ImpactZone.Roof, dv, v.Velocity, isPlayer, true, now);
            Log("ROLLOVER veh=" + v.Handle + " " + (int)kmh + " km/h");
        }

        // =================================================================== fender bender
        private void StartArgue(Vehicle a, Vehicle b, int now)
        {
            Ped da = a.Driver, db = b.Driver;
            if (da == null || db == null || !da.Exists() || !db.Exists() || da.IsPlayer || db.IsPlayer || da.IsPersistent || db.IsPersistent) return;
            foreach (Argue x in argues) if (x.A == da || x.B == da || x.A == db || x.B == db) return;
            foreach (Knockout k in knockouts) if (k.P == da || k.P == db) return;
            VehState sa, sb;
            if (states.TryGetValue(a.Handle, out sa)) sa.NpcStage = 0;
            if (states.TryGetValue(b.Handle, out sb)) sb.NpcStage = 0;
            argues.Add(new Argue { A = da, B = db, VA = a, VB = b, NextAt = now + 1200, Until = now + 25000 + rng.Next(20000) });
            Log("FENDER_BENDER");
        }

        private void Argues(int now)
        {
            for (int i = argues.Count - 1; i >= 0; i--)
            {
                Argue g = argues[i];
                bool ok = g.A.Exists() && g.B.Exists() && g.A.IsAlive && g.B.IsAlive && !g.A.IsFleeing && !g.B.IsFleeing && !g.A.IsInCombat && !g.B.IsInCombat;
                if (!ok) { argues.RemoveAt(i); continue; }
                if (g.Stage == 3 && now >= g.NextLine)
                {
                    g.NextLine = now + 3500 + rng.Next(2000);
                    Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_NATIVE, g.ATurn ? g.A : g.B, g.ATurn ? "GENERIC_INSULT_MED" : "GENERIC_CURSE_MED", "SPEECH_PARAMS_FORCE", 0);
                    g.ATurn = !g.ATurn;
                }
                if (now < g.NextAt) continue;
                switch (g.Stage)
                {
                    case 0: // stop, hazards on
                        if (g.VA.Exists()) { g.VA.BringToHalt(3f, 3, false); Hazards(g.VA, true); }
                        if (g.VB.Exists()) { g.VB.BringToHalt(3f, 3, false); Hazards(g.VB, true); }
                        g.Stage = 1; g.NextAt = now + 1500;
                        break;
                    case 1: // both get out
                        Function.Call(Hash.TASK_LEAVE_VEHICLE, g.A, g.VA, 0);
                        Function.Call(Hash.TASK_LEAVE_VEHICLE, g.B, g.VB, 0);
                        g.Stage = 2; g.NextAt = now + 3000;
                        break;
                    case 2: // face each other
                        g.A.Task.FollowNavMeshTo(g.B.Position + (g.A.Position - g.B.Position).Normalized * 1.3f, PedMoveBlendRatio.Walk, 8000, .5f, (FollowNavMeshFlags)0, 40000f);
                        g.B.Task.TurnTo(g.A, 3000);
                        g.Stage = 3; g.NextAt = now + 5000;
                        break;
                    case 3: // the argument; one photographs the damage
                        if (now >= g.Until) { g.Stage = 4; g.NextAt = now; break; }
                        g.A.Task.TurnTo(g.B, 2000);
                        g.B.Task.StartScenarioInPlace(rng.Next(3) == 0 ? "WORLD_HUMAN_MOBILE_FILM_SHOCKING" : "WORLD_HUMAN_STAND_IMPATIENT", 0, false);
                        g.NextAt = now + 9000;
                        break;
                    case 4: // back in the cars
                        Function.Call(Hash.TASK_ENTER_VEHICLE, g.A, g.VA, 10000, -1, 1f, 1, 0);
                        Function.Call(Hash.TASK_ENTER_VEHICLE, g.B, g.VB, 10000, -1, 1f, 1, 0);
                        g.Stage = 5; g.NextAt = now + 9000;
                        break;
                    default: // and away
                        if (g.VA.Exists()) { Hazards(g.VA, false); if (g.A.IsInVehicle(g.VA)) Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, g.A, g.VA, 14f, 786603); }
                        if (g.VB.Exists()) { Hazards(g.VB, false); if (g.B.IsInVehicle(g.VB)) Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, g.B, g.VB, 14f, 786603); }
                        argues.RemoveAt(i);
                        break;
                }
            }
        }

        // =================================================================== the scene: 911 and hit-and-run
        private void OpenScene(Vector3 pos, Ped other, Vehicle otherVeh, bool serious, bool pedHurt, int now)
        {
            bool player = other != null || pedHurt;
            foreach (Scene sc in scenes)
                if (sc.Pos.DistanceTo(pos) < 30f && now - sc.At < 120000)
                {
                    sc.Serious |= serious; sc.PedHurt |= pedHurt; sc.Player |= player;
                    if (sc.Other == null) { sc.Other = other; sc.OtherVeh = otherVeh; }
                    if (sc.Serious && sc.CallAt == 0) sc.CallAt = now + 30000 + rng.Next(30000);
                    return;
                }
            Scene s = new Scene { Pos = pos, At = now, Other = other, OtherVeh = otherVeh, Serious = serious, PedHurt = pedHurt, Player = player };
            if (serious) s.CallAt = now + 30000 + rng.Next(30000);
            scenes.Add(s);
            // The other driver gets out and photographs your plate.
            if (other == null || !other.Exists() || !other.IsAlive || other.IsPlayer || other.IsPersistent || otherVeh == null) return;
            foreach (Knockout k in knockouts) if (k.P == other) return;
            VehState os;
            if (states.TryGetValue(otherVeh.Handle, out os)) os.NpcStage = 0;
            TaskSequence seq = new TaskSequence();
            seq.AddTask.LeaveVehicle(otherVeh, LeaveVehicleFlags.None);
            seq.AddTask.TurnTo(Game.Player.Character, 1500);
            seq.AddTask.StartScenarioInPlace("WORLD_HUMAN_MOBILE_FILM_SHOCKING", 0, true);
            seq.Close();
            other.Task.PerformSequence(seq);
            seq.Dispose();
        }

        private void Scenes(Ped player, int now, float dt)
        {
            Vehicle pv = player.CurrentVehicle;
            for (int i = scenes.Count - 1; i >= 0; i--)
            {
                Scene s = scenes[i];
                if (now - s.At > 240000) { scenes.RemoveAt(i); continue; }
                if (s.CallAt > 0 && !s.Called && now >= s.CallAt)
                {
                    s.Called = true;
                    OutputArgument id = new OutputArgument();
                    Function.Call<bool>(Hash.CREATE_INCIDENT, 5, s.Pos.X, s.Pos.Y, s.Pos.Z, 1, 3f, id, 0, 0);
                    OutputArgument id2 = new OutputArgument();
                    Function.Call<bool>(Hash.CREATE_INCIDENT, 1, s.Pos.X, s.Pos.Y, s.Pos.Z, 1, 3f, id2, 0, 0);
                    GTA.UI.Notification.PostTicker("~r~911~s~: serious accident reported on " + World.GetStreetName(s.Pos) + ". Ambulance and police on the way.", false, false);
                    Log("CALL911 crash");
                }
                if (!s.Player || s.Settled || s.Reported) continue;
                float d = player.Position.DistanceTo(s.Pos);
                bool stopped = pv == null || pv.Speed < 1f;
                if (d < 25f && stopped) s.StayMs += (int)(dt * 1000f);
                if (s.StayMs >= 20000)
                {
                    s.Settled = true;
                    GTA.UI.Notification.PostTicker("~g~Accident report~s~: you exchange insurance and contact details.", false, false);
                    if (s.Other != null && s.Other.Exists() && s.OtherVeh != null && s.OtherVeh.Exists())
                        Function.Call(Hash.TASK_ENTER_VEHICLE, s.Other, s.OtherVeh, 10000, -1, 1f, 1, 0);
                    continue;
                }
                bool victimAround = (s.Other != null && s.Other.Exists() && s.Other.IsAlive) || s.PedHurt;
                if (d > 90f && s.ReportAt == 0 && victimAround) s.ReportAt = now + 15000;
                if (s.ReportAt > 0 && now >= s.ReportAt)
                {
                    s.Reported = true;
                    int stars = s.PedHurt || s.Serious ? 2 : 1;
                    if (Game.Player.Wanted.WantedLevel < stars)
                    {
                        Game.Player.Wanted.SetWantedLevel(stars, false);
                        Game.Player.Wanted.ApplyWantedLevelChangeNow(false);
                    }
                    GTA.UI.Notification.PostTicker("~b~Hit and run~s~: " + (s.PedHurt ? "witnesses have" : "the other driver has") + " noted your plate.", true, false);
                    Log("HIT_AND_RUN stars=" + stars);
                }
            }
        }

        // =================================================================== every frame
        private void AftermathTick(Ped player, int now)
        {
            InjuryFrame(player, now);
            if (now >= nextEdr) { nextEdr = now + 100; RecordEdr(player); }
            if (now < nextAfter) return;
            nextAfter = now + 250;
            Rollovers(now);
            Knockouts(now);
            Argues(now);
            // A pedestrian you just ran over makes this a scene too.
            VehState ps;
            if (playerVehicle != 0 && states.TryGetValue(playerVehicle, out ps) && ps.LastPedHitAt != lastPedHitSeen && now - ps.LastPedHitAt < 1000)
            {
                lastPedHitSeen = ps.LastPedHitAt;
                OpenScene(player.Position, null, null, false, true, now);
            }
            Scenes(player, now, .25f);
            if (now >= nextHospital) { nextHospital = now + 2000; Hospital(player); }
            if (marks.Count > 80)
            {
                var old = new List<int>();
                foreach (KeyValuePair<int, Mark> kv in marks) if (now - kv.Value.At > 5000) old.Add(kv.Key);
                foreach (int k in old) marks.Remove(k);
            }
        }

        private void ClearAftermath()
        {
            foreach (Knockout k in knockouts)
            {
                StopHorn(k);
                if (k.P.Exists()) { k.P.Task.ClearAll(); k.P.BlockPermanentEvents = false; }
            }
            knockouts.Clear();
            argues.Clear();
            scenes.Clear();
            marks.Clear();
            if (armShake) { Function.Call(Hash.STOP_GAMEPLAY_CAM_SHAKING, false); armShake = false; }
        }
    }
}
