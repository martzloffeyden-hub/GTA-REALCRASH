using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using GTA;
using GTA.Math;
using GTA.Native;
using Keys = System.Windows.Forms.Keys;
using KeyEventArgs = System.Windows.Forms.KeyEventArgs;

namespace RealCrashV
{
    // BeamNG-inspired crash consequences for GTA V Legacy (ScriptHookVDotNet 3).
    // Impacts are detected from the velocity change (delta-V) of every nearby vehicle, then the mod
    // applies localized crumpling, mechanical failures (engine, radiator, oil, fuel, tyres, steering)
    // and occupant injuries proportional to that delta-V, the physical quantity crash science uses.
    public sealed partial class RealCrash : Script
    {
        private const int Hist = 8;
        private const string IniPath = @"scripts\RealCrashV.ini";
        private const string LogPath = @"scripts\RealCrashV.log";
        private const string DazeFx = "Dont_tazeme_bro";
        private const float SeizeFloor = 80f;

        private sealed class ModelInfo
        {
            public Vector3 Min, Max, Engine;
            public bool EngineFront;
            public readonly List<int> Tyres = new List<int>();
            public readonly List<Vector3> TyrePos = new List<Vector3>();
        }

        private sealed class HandlingEntry
        {
            public HandlingData Data;
            public float Def, Col, Eng;
        }

        private sealed class Pending
        {
            public int At;
            public Action Run;
        }

        private sealed class VehState
        {
            public Vehicle Veh;
            public int Handle, TrackedAt;
            public bool Seen, AllowDeform;
            public readonly VelSample[] Ring = new VelSample[Hist];
            public int Count, Head, LastSampleAt, CooldownUntil;
            public int LastCollidedAt = -100000;
            public Vector3 LastPos;
            public bool InEvent;
            public int EventStart;
            public Vector3 EventPreVel, EventDv;
            public float EventDvKmh;
            public bool HasDamage, Stalled, Seized;
            public float Coolant = 1f, RadiatorLeak, OilLeak, SteerBias;
            public int StalledAt, NextRestartAt;
            public int NpcStage, NpcNextAt;
            public bool NpcSevere;
            public Ped NpcDriver;
            public int LastPedHit, LastPedHitAt;
        }

        // ---- settings (defaults = recommended "realistic" profile) ----
        private bool enabled = true, showReport = true, debugOverlay, logCrashes = true;
        private float minDvKmh = 12f, underMinDvKmh = 22f, severeDvKmh = 85f;
        private int windowMs = 130, eventHoldMs = 90, cooldownMs = 250, scanIntervalMs = 400, maxTracked = 48;
        private float trackRadius = 110f;
        private bool requireCollision;
        private float deformBoost = 1f, minOriginalDeform = 0.2f;
        private bool extraPoints = true, pedImpactDents = true, deformWheels = true, wheelsCanBreak = true;
        private bool handlingEnabled = true;
        private float deformMult = 1.6f, deformCap = 2.2f, collisionMult = 1f, engineMult = 1f;
        private float engineScale = 1f, engineFloor = 30f, stallMinDv = 22f, radiatorMinDv = 22f, windscreenDv = 45f;
        private float maxSteerBias = 0.22f, deadEngine = 100f;
        private bool overheat = true, oilLeaks = true, fuelLeaks = true, tyreDamage = true, steeringDamage = true;
        private bool limpMode = true, partsBreak = true, windowsBreak = true;
        private bool occupants = true, npcEjection = true, bloodDecals = true;
        private float npcInjuryScale = 1f, ejectMinDv = 50f;
        private int npcBeltPercent = 80;
        private float playerInjuryScale = 0.6f;
        private bool playerCanDie, autoBuckle = true, playerEjection, cameraShake = true, screenFx = true, stun = true, beltIndicator = true;
        private int stunMaxMs = 1200;
        private bool npcReactions = true;
        private float npcReactMinDv = 20f;
        private Keys beltKey = Keys.Control | Keys.Shift | Keys.L;
        private Keys toggleKey = Keys.Control | Keys.Alt | Keys.R;

        // ---- runtime ----
        private readonly Dictionary<int, VehState> states = new Dictionary<int, VehState>();
        private readonly List<VehState> stateList = new List<VehState>();
        private readonly Dictionary<int, ModelInfo> models = new Dictionary<int, ModelInfo>();
        private readonly Dictionary<long, HandlingEntry> handling = new Dictionary<long, HandlingEntry>();
        private readonly HashSet<long> handlingRejected = new HashSet<long>();
        private readonly HashSet<int> stalledHandles = new HashSet<int>();
        private readonly List<Pending> pending = new List<Pending>();
        private readonly Dictionary<string, int> logThrottle = new Dictionary<string, int>();
        private readonly Random rng = new Random();
        private bool playerBelted = true, fxActive;
        private int playerVehicle, stunUntil, fxStopAt, lastReportAt, lastScanAt, lastSlowAt, beltHints;
        private int crashes, lastDvShown;
        private string lastCrashText = "-";
        private GTA.UI.TextElement beltText, debugText;

        public RealCrash()
        {
            Interval = 0;
            LoadSettings();
            Tick += OnTick;
            KeyDown += OnKeyDown;
            Aborted += OnAborted;
            Log("LOADED RealCrashV 1.0 deformMult=" + deformMult + " deformBoost=" + deformBoost + " radius=" + trackRadius + " enabled=" + enabled);
        }

        // =====================================================================================
        // Settings
        // =====================================================================================
        private void LoadSettings()
        {
            try
            {
                ScriptSettings c = ScriptSettings.Load(IniPath);
                enabled = c.GetValue("General", "Enabled", enabled);
                showReport = c.GetValue("General", "ShowDamageReport", showReport);
                debugOverlay = c.GetValue("General", "DebugOverlay", debugOverlay);
                logCrashes = c.GetValue("General", "LogCrashes", logCrashes);

                minDvKmh = CrashRules.Clamp(F(c, "Detection", "MinImpactKmh", minDvKmh), 5f, 60f);
                underMinDvKmh = CrashRules.Clamp(F(c, "Detection", "MinLandingImpactKmh", underMinDvKmh), 8f, 80f);
                severeDvKmh = CrashRules.Clamp(F(c, "Detection", "FatalImpactKmh", severeDvKmh), minDvKmh + 10f, 250f);
                windowMs = CrashRules.Clamp(c.GetValue("Detection", "ImpactWindowMs", windowMs), 40, 400);
                eventHoldMs = CrashRules.Clamp(c.GetValue("Detection", "PeakHoldMs", eventHoldMs), 0, 300);
                cooldownMs = CrashRules.Clamp(c.GetValue("Detection", "CooldownMs", cooldownMs), 50, 3000);
                requireCollision = c.GetValue("Detection", "RequireCollisionFlag", requireCollision);

                deformBoost = CrashRules.Clamp(F(c, "Deformation", "ExtraDeformation", deformBoost), 0f, 3f);
                extraPoints = c.GetValue("Deformation", "CrumpleZones", extraPoints);
                pedImpactDents = c.GetValue("Deformation", "PedestrianImpactDents", pedImpactDents);
                deformWheels = c.GetValue("Deformation", "WheelsCanBend", deformWheels);
                wheelsCanBreak = c.GetValue("Deformation", "WheelsCanBreakOff", wheelsCanBreak);
                minOriginalDeform = CrashRules.Clamp(F(c, "Deformation", "SkipIfModelDeformationBelow", minOriginalDeform), 0f, 2f);

                handlingEnabled = c.GetValue("Handling", "Enabled", handlingEnabled);
                deformMult = CrashRules.Clamp(F(c, "Handling", "DeformationMultiplier", deformMult), 0.1f, 4f);
                deformCap = CrashRules.Clamp(F(c, "Handling", "DeformationCap", deformCap), 0.5f, 6f);
                collisionMult = CrashRules.Clamp(F(c, "Handling", "CollisionDamageMultiplier", collisionMult), 0.1f, 4f);
                engineMult = CrashRules.Clamp(F(c, "Handling", "EngineDamageMultiplier", engineMult), 0.1f, 4f);

                engineScale = CrashRules.Clamp(F(c, "Mechanical", "EngineDamage", engineScale), 0f, 4f);
                engineFloor = CrashRules.Clamp(F(c, "Mechanical", "EngineHealthFloor", engineFloor), -4000f, 900f);
                stallMinDv = CrashRules.Clamp(F(c, "Mechanical", "StallMinKmh", stallMinDv), 5f, 200f);
                radiatorMinDv = CrashRules.Clamp(F(c, "Mechanical", "RadiatorMinKmh", radiatorMinDv), 5f, 200f);
                windscreenDv = CrashRules.Clamp(F(c, "Mechanical", "WindscreenBreakKmh", windscreenDv), 10f, 200f);
                overheat = c.GetValue("Mechanical", "RadiatorAndOverheat", overheat);
                oilLeaks = c.GetValue("Mechanical", "OilLeaks", oilLeaks);
                fuelLeaks = c.GetValue("Mechanical", "FuelTankLeaks", fuelLeaks);
                tyreDamage = c.GetValue("Mechanical", "TyreDamage", tyreDamage);
                steeringDamage = c.GetValue("Mechanical", "SteeringMisalignment", steeringDamage);
                maxSteerBias = CrashRules.Clamp(F(c, "Mechanical", "MaxSteeringPull", maxSteerBias), 0f, 0.6f);
                limpMode = c.GetValue("Mechanical", "PowerLossWhenDamaged", limpMode);
                deadEngine = CrashRules.Clamp(F(c, "Mechanical", "DeadEngineHealth", deadEngine), -4000f, 600f);
                partsBreak = c.GetValue("Mechanical", "DoorsHoodTrunkBreak", partsBreak);
                windowsBreak = c.GetValue("Mechanical", "WindowsBreak", windowsBreak);

                occupants = c.GetValue("Occupants", "Enabled", occupants);
                npcInjuryScale = CrashRules.Clamp(F(c, "Occupants", "NpcInjury", npcInjuryScale), 0f, 4f);
                npcBeltPercent = CrashRules.Clamp(c.GetValue("Occupants", "NpcSeatbeltPercent", npcBeltPercent), 0, 100);
                npcEjection = c.GetValue("Occupants", "NpcEjection", npcEjection);
                ejectMinDv = CrashRules.Clamp(F(c, "Occupants", "EjectionMinKmh", ejectMinDv), 20f, 250f);
                bloodDecals = c.GetValue("Occupants", "BloodAndBruises", bloodDecals);

                playerInjuryScale = CrashRules.Clamp(F(c, "Player", "Injury", playerInjuryScale), 0f, 4f);
                playerCanDie = c.GetValue("Player", "CanDieInCrash", playerCanDie);
                autoBuckle = c.GetValue("Player", "AutoBuckleSeatbelt", autoBuckle);
                playerEjection = c.GetValue("Player", "EjectionWhenUnbelted", playerEjection);
                cameraShake = c.GetValue("Player", "CameraShake", cameraShake);
                screenFx = c.GetValue("Player", "DazeScreenEffect", screenFx);
                stun = c.GetValue("Player", "BriefControlLoss", stun);
                playerLasting = c.GetValue("Player", "LastingInjuries", playerLasting);
                playerMechanical = c.GetValue("Player", "MechanicalDamage", playerMechanical);
                stunMaxMs = CrashRules.Clamp(c.GetValue("Player", "ControlLossMaxMs", stunMaxMs), 0, 4000);
                beltIndicator = c.GetValue("Player", "SeatbeltWarning", beltIndicator);

                npcReactions = c.GetValue("NPC", "Reactions", npcReactions);
                npcReactMinDv = CrashRules.Clamp(F(c, "NPC", "ReactionMinKmh", npcReactMinDv), 5f, 200f);

                trackRadius = CrashRules.Clamp(F(c, "Performance", "TrackRadius", trackRadius), 30f, 300f);
                maxTracked = CrashRules.Clamp(c.GetValue("Performance", "MaxTrackedVehicles", maxTracked), 4, 120);
                scanIntervalMs = CrashRules.Clamp(c.GetValue("Performance", "ScanIntervalMs", scanIntervalMs), 100, 2000);

                beltKey = ParseKeys(c.GetValue("Keys", "Seatbelt", "Control+Shift+L"), beltKey);
                toggleKey = ParseKeys(c.GetValue("Keys", "ToggleMod", "Control+Alt+R"), toggleKey);
            }
            catch (Exception e) { Log("INI " + e.Message); }
        }

        // Decimal values are parsed with the invariant culture: on a French Windows "1.6" must stay 1.6.
        private static float F(ScriptSettings c, string section, string key, float fallback)
        {
            string raw = c.GetValue(section, key, "");
            if (string.IsNullOrEmpty(raw)) return fallback;
            int comment = raw.IndexOf(';');
            if (comment >= 0) raw = raw.Substring(0, comment);
            float v;
            return float.TryParse(raw.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static Keys ParseKeys(string text, Keys fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            Keys result = Keys.None;
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) part = "Control";
                Keys k;
                try { k = (Keys)Enum.Parse(typeof(Keys), part, true); }
                catch { return fallback; }
                result |= k;
            }
            return result == Keys.None ? fallback : result;
        }

        // =====================================================================================
        // Main loop
        // =====================================================================================
        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                if (!enabled) return;
                int now = Game.GameTime;
                Ped player = Game.Player.Character;
                if (player == null || !player.Exists()) return;
                if (IsWorldFrozen()) { ResetHistories(); return; }

                if (lastScanAt == 0 || now - lastScanAt >= scanIntervalMs) { lastScanAt = now; Scan(player, now); }
                RunPending(now);

                int processed = 0;
                for (int i = 0; i < stateList.Count; i++)
                {
                    VehState s = stateList[i];
                    if (s.Veh == null || !s.Veh.Exists()) continue;
                    if (Sample(s, now, processed < 3)) processed++;
                }

                PlayerFrame(player, now);
                AftermathTick(player, now);

                if (lastSlowAt == 0 || now - lastSlowAt >= 250)
                {
                    float dt = lastSlowAt == 0 ? 0.25f : Math.Min(1f, (now - lastSlowAt) / 1000f);
                    lastSlowAt = now;
                    SlowUpdate(player, now, dt);
                }
                if (debugOverlay) DrawDebug();
            }
            catch (Exception ex) { LogThrottled("TICK", "TICK " + ex); }
        }

        private static bool IsWorldFrozen()
        {
            return Game.IsPaused || Game.IsCutsceneActive
                || Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS)
                || Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT);
        }

        private void ResetHistories()
        {
            for (int i = 0; i < stateList.Count; i++) { stateList[i].Count = 0; stateList[i].InEvent = false; }
        }

        private void Scan(Ped player, int now)
        {
            for (int i = 0; i < stateList.Count; i++) stateList[i].Seen = false;

            Vehicle mine = player.CurrentVehicle;
            if (mine != null && mine.Exists()) Track(mine, now, true);

            Vector3 center = player.Position;
            Vehicle[] near = World.GetNearbyVehicles(center, trackRadius);
            if (near.Length > maxTracked)
            {
                float[] d = new float[near.Length];
                for (int i = 0; i < near.Length; i++) d[i] = near[i].Position.DistanceToSquared(center);
                Array.Sort(d, near);
            }
            int limit = Math.Min(near.Length, maxTracked);
            for (int i = 0; i < limit; i++) Track(near[i], now, false);

            for (int i = stateList.Count - 1; i >= 0; i--)
            {
                VehState s = stateList[i];
                if (s.Seen && s.Veh != null && s.Veh.Exists()) continue;
                states.Remove(s.Handle);
                stateList.RemoveAt(i);
            }
        }

        private void Track(Vehicle v, int now, bool isPlayers)
        {
            if (v == null || !v.Exists()) return;
            VehState s;
            if (states.TryGetValue(v.Handle, out s)) { s.Seen = true; return; }
            int cls = (int)v.ClassType;
            if (!CrashRules.IsSimulatedClass(cls) || v.IsTrailer || v.IsTrain) return;
            s = new VehState();
            s.Veh = v;
            s.Handle = v.Handle;
            s.Seen = true;
            s.TrackedAt = now;
            s.LastPos = v.Position;
            s.LastSampleAt = now;
            if (stalledHandles.Contains(s.Handle)) { s.Stalled = true; s.HasDamage = true; s.StalledAt = now; }
            states[s.Handle] = s;
            stateList.Add(s);
            Prepare(s, isPlayers);
        }

        private void Prepare(VehState s, bool isPlayers)
        {
            Vehicle v = s.Veh;
            try
            {
                float originalDeform = handlingEnabled ? BoostHandling(v) : v.HandlingData.DeformationDamageMultiplier;
                s.AllowDeform = originalDeform >= minOriginalDeform;
                v.IsRecordingCollisions = true; // makes HasCollided reliable for this vehicle
                if (!v.IsPersistent && !isPlayers)   // bending / breaking wheels: NPC cars only
                {
                    if (wheelsCanBreak) Function.Call(Hash.SET_VEHICLE_WHEELS_CAN_BREAK, v, true);
                    if (deformWheels) Function.Call(Hash.SET_VEHICLE_CAN_DEFORM_WHEELS, v, true);
                }
            }
            catch (Exception ex) { s.AllowDeform = true; LogThrottled("PREPARE", "PREPARE " + ex.Message); }
        }

        // Boosts the shared handling of this model once; returns the ORIGINAL deformation multiplier.
        private float BoostHandling(Vehicle v)
        {
            HandlingData hd = v.HandlingData;
            if (hd == null || !hd.IsValid) return 1f;
            long key = hd.MemoryAddress.ToInt64();
            if (key == heldKey) return hd.DeformationDamageMultiplier;   // the model you drive stays vanilla
            HandlingEntry known;
            if (handling.TryGetValue(key, out known)) return known.Def;
            if (handlingRejected.Contains(key)) return 1f;
            float def = hd.DeformationDamageMultiplier, col = hd.CollisionDamageMultiplier, eng = hd.EngineDamageMultiplier;
            if (!CrashRules.PlausibleMult(def) || !CrashRules.PlausibleMult(col) || !CrashRules.PlausibleMult(eng))
            {
                handlingRejected.Add(key);
                LogThrottled("HANDLING", "HANDLING_SKIPPED implausible values def=" + def + " col=" + col + " eng=" + eng);
                return 1f;
            }
            HandlingEntry entry = new HandlingEntry();
            entry.Data = hd; entry.Def = def; entry.Col = col; entry.Eng = eng;
            handling[key] = entry;
            hd.DeformationDamageMultiplier = CrashRules.BoostedMult(def, deformMult, deformCap);
            if (Math.Abs(collisionMult - 1f) > 0.001f) hd.CollisionDamageMultiplier = CrashRules.BoostedMult(col, collisionMult, 5f);
            if (Math.Abs(engineMult - 1f) > 0.001f) hd.EngineDamageMultiplier = CrashRules.BoostedMult(eng, engineMult, 5f);
            return def;
        }

        // Handling is shared by every car of a model: while you drive one, that model is put back to vanilla
        // (NPC cars of the same model lose the boost meanwhile). Wheels of your car cannot bend or break.
        private long heldKey;

        private void PlayerCarVanilla(Vehicle v)
        {
            long key = 0;
            try { HandlingData hd = v == null ? null : v.HandlingData; if (hd != null && hd.IsValid) key = hd.MemoryAddress.ToInt64(); } catch { }
            heldKey = key;
            if (v == null) return;
            Function.Call(Hash.SET_VEHICLE_WHEELS_CAN_BREAK, v, false);
            Function.Call(Hash.SET_VEHICLE_CAN_DEFORM_WHEELS, v, false);
            HandlingEntry e;
            if (key == 0 || !handling.TryGetValue(key, out e)) return;
            try { e.Data.DeformationDamageMultiplier = e.Def; e.Data.CollisionDamageMultiplier = e.Col; e.Data.EngineDamageMultiplier = e.Eng; } catch { }
            handling.Remove(key);   // boosted again by the next NPC car of this model once you leave it
        }

        private void RestoreHandling()
        {
            foreach (HandlingEntry e in handling.Values)
            {
                try
                {
                    e.Data.DeformationDamageMultiplier = e.Def;
                    e.Data.CollisionDamageMultiplier = e.Col;
                    e.Data.EngineDamageMultiplier = e.Eng;
                }
                catch { }
            }
            handling.Clear();
        }

        // =====================================================================================
        // Impact detection
        // =====================================================================================
        private bool Sample(VehState s, int now, bool allowCrash)
        {
            Vehicle v = s.Veh;
            // Car carriers, tow trucks and vehicles frozen by other scripts stop instantly without a crash.
            if (v.IsAttached() || v.IsPositionFrozen) { s.Count = 0; s.InEvent = false; return false; }
            Vector3 vel = v.Velocity;
            Vector3 pos = v.Position;
            if (s.Count > 0)
            {
                VelSample last = s.Ring[s.Head];
                float lastSpeed = (float)Math.Sqrt(last.X * last.X + last.Y * last.Y + last.Z * last.Z);
                if (CrashRules.IsTeleport(pos.DistanceTo(s.LastPos), Math.Max(lastSpeed, vel.Length()), (now - s.LastSampleAt) / 1000f))
                {
                    s.Count = 0;
                    s.InEvent = false;
                }
            }
            s.LastPos = pos;
            s.LastSampleAt = now;
            s.Head = (s.Head + 1) % Hist;
            s.Ring[s.Head].X = vel.X; s.Ring[s.Head].Y = vel.Y; s.Ring[s.Head].Z = vel.Z; s.Ring[s.Head].T = now;
            if (s.Count < Hist) s.Count++;

            if (v.HasCollided)
            {
                s.LastCollidedAt = now;
                if (pedImpactDents) CheckPedImpact(s, vel, now);
            }

            if (s.InEvent)
            {
                Vector3 dvVec = vel - s.EventPreVel;
                float dvk = dvVec.Length() * CrashRules.MsToKmh;
                if (dvk > s.EventDvKmh) { s.EventDvKmh = dvk; s.EventDv = dvVec; }
                if (now - s.EventStart < eventHoldMs || !allowCrash) return false;
                s.InEvent = false;
                s.CooldownUntil = now + cooldownMs;
                s.Count = 1; // keep only the post-impact sample: the same hit is never counted twice
                try { OnCrash(s, s.EventDv, s.EventPreVel, s.EventDvKmh, now); }
                catch (Exception ex) { LogThrottled("CRASH", "CRASH " + ex); }
                return true;
            }

            if (now < s.CooldownUntil || s.Count < 2 || now - s.TrackedAt < 1000) return false;
            float dv;
            int pre = CrashRules.PeakDelta(s.Ring, s.Count, s.Head, windowMs, out dv);
            if (pre < 0) return false;
            float dvKmh = dv * CrashRules.MsToKmh;
            if (dvKmh < minDvKmh) return false;
            Vector3 preVel = new Vector3(s.Ring[pre].X, s.Ring[pre].Y, s.Ring[pre].Z);
            bool collided = now - s.LastCollidedAt <= 160;
            if (!collided)
            {
                // No collision record: only accept a violent deceleration (scripted speed changes and
                // explosions push the car faster, a wall or another car stops it).
                if (requireCollision) return false;
                if (dvKmh < Math.Max(24f, minDvKmh * 2f) || vel.Length() > preVel.Length() - 0.5f * dv) return false;
            }
            s.InEvent = true;
            s.EventStart = now;
            s.EventPreVel = preVel;
            s.EventDv = vel - preVel;
            s.EventDvKmh = dvKmh;
            if (eventHoldMs <= 0 && allowCrash) return Sample(s, now, true);
            return false;
        }

        private void CheckPedImpact(VehState s, Vector3 vel, int now)
        {
            try
            {
                float kmh = vel.Length() * CrashRules.MsToKmh;
                if (kmh < 22f || !s.AllowDeform) return;
                Ped p = s.Veh.PedCollidingWith;
                if (p == null || !p.Exists() || p.IsInVehicle()) return;
                if (p.Handle == s.LastPedHit && now - s.LastPedHitAt < 2500) return;
                Vector3 rel = s.Veh.GetPositionOffset(p.Position);
                if (rel.Y < 0.2f) return; // only pedestrians hit by the front end dent the bonnet
                s.LastPedHit = p.Handle;
                s.LastPedHitAt = now;
                ModelInfo m = GetModel(s.Veh);
                float dmg = CrashRules.Clamp((float)Math.Pow(kmh - 20f, 1.3) * 3f * deformBoost, 0f, 600f);
                SetDamage(s.Veh, new Vector3(0f, m.Max.Y * 0.62f, m.Min.Z + (m.Max.Z - m.Min.Z) * 0.62f), dmg, 0.55f);
                if (windowsBreak && kmh > windscreenDv && Chance(CrashRules.Clamp((kmh - windscreenDv) / 35f, 0.2f, 0.9f)))
                    SmashWindow(s.Veh, VehicleWindowIndex.Windshield);
                s.HasDamage = true;
            }
            catch (Exception ex) { LogThrottled("PEDHIT", "PEDHIT " + ex.Message); }
        }

        // =====================================================================================
        // Crash consequences
        // =====================================================================================
        private void OnCrash(VehState s, Vector3 dvWorld, Vector3 preVel, float dvKmh, int now)
        {
            Vehicle v = s.Veh;
            if (v == null || !v.Exists() || v.IsDead || v.IsInvincible) return;
            float len = dvWorld.Length();
            if (len < 0.01f) return;
            Vector3 f = dvWorld * (1f / len);
            // The car's velocity changes in the direction of the force; the contact is on the opposite side.
            float cx = -Vector3.Dot(f, v.RightVector), cy = -Vector3.Dot(f, v.ForwardVector), cz = -Vector3.Dot(f, v.UpVector);
            ImpactZone zone = CrashRules.Zone(cx, cy, cz);
            if (zone == ImpactZone.Under && dvKmh < underMinDvKmh) return;

            ModelInfo m = GetModel(v);
            int cls = (int)v.ClassType;
            bool bike = CrashRules.IsTwoWheeler(cls);
            float px, py, pz;
            CrashRules.ContactOnBox(cx, cy, cz, m.Min.X, m.Min.Y, m.Min.Z, m.Max.X, m.Max.Y, m.Max.Z, out px, out py, out pz);
            if (zone != ImpactZone.Roof && zone != ImpactZone.Under) pz = m.Min.Z + (m.Max.Z - m.Min.Z) * 0.38f; // bumper / sill height
            Vector3 contact = new Vector3(px, py, pz);
            Vector3 cdir = new Vector3(cx, cy, cz);
            float sev = CrashRules.Severity(dvKmh, minDvKmh, severeDvKmh);
            bool isPlayerVeh = v.Handle == playerVehicle;
            List<string> report = new List<string>();

            float eh0 = v.EngineHealth, ph0 = v.PetrolTankHealth;

            // 1) Crumple zones: localized, multi-point deformation scaled with impact energy. NPC cars only.
            if (s.AllowDeform && !isPlayerVeh) Safe("CRUMPLE", delegate { Crumple(v, m, zone, contact, cdir, dvKmh, sev, CrashRules.ClassCrumple(cls)); });

            // Steps 2-6 (mechanical failures) are for NPC cars only unless [Player] MechanicalDamage = true.
            bool mech = !isPlayerVeh || playerMechanical;
            if (mech) Mechanical(s, v, m, zone, contact, dvKmh, sev, bike, eh0, ph0, report, now);

            // 7) Doors, bonnet, boot and glass.
            if (!bike && !isPlayerVeh && (partsBreak || windowsBreak)) Safe("PARTS", delegate { BodyParts(v, zone, contact, dvKmh, sev); });

            if (mech) s.HasDamage = true;
            Finish(s, v, zone, cy, dvKmh, sev, preVel, isPlayerVeh, cls, report, now);
        }

        private void Mechanical(VehState s, Vehicle v, ModelInfo m, ImpactZone zone, Vector3 contact, float dvKmh, float sev, bool bike, float eh0, float ph0, List<string> report, int now)
        {
            // 2) Engine damage depends on how close the hit landed to the engine block.
            float halfLen = (m.Max.Y - m.Min.Y) * 0.5f;
            float prox = CrashRules.EngineProximity(contact.DistanceTo(m.Engine), halfLen);
            if (zone == ImpactZone.Under) prox = Math.Max(prox, 0.35f);
            v.EngineHealth = CrashRules.EngineAfterCrash(eh0, CrashRules.EngineDamage(dvKmh, prox, engineScale), engineFloor);

            // 3) Fuel tank (rear / underside). Extra deformation never ruptures the tank by itself.
            float tank = ph0;
            if (fuelLeaks && (zone == ImpactZone.Rear || zone == ImpactZone.Under) && dvKmh > 35f)
            {
                tank = ph0 - (dvKmh - 35f) * 9f * (zone == ImpactZone.Rear ? 1f : 0.6f);
                if (tank < 120f) tank = Math.Min(ph0, 120f);
                if (tank < 650f) report.Add("punctured tank");
            }
            v.PetrolTankHealth = tank;

            // 4) Radiator and oil sump.
            bool engineSide = (zone == ImpactZone.Front && m.EngineFront) || (zone == ImpactZone.Rear && !m.EngineFront);
            if (overheat && engineSide && !bike && dvKmh >= radiatorMinDv)
            {
                float leak = CrashRules.Lerp(0.004f, 0.05f, sev);
                if (leak > s.RadiatorLeak) { s.RadiatorLeak = leak; report.Add(leak > 0.02f ? "radiator burst" : "radiator leak"); }
            }
            if (oilLeaks && (zone == ImpactZone.Under || (engineSide && sev > 0.5f && Chance(0.4f))))
            {
                float oil = CrashRules.Lerp(0.002f, 0.03f, sev);
                if (oil > s.OilLeak) { s.OilLeak = oil; report.Add("oil leak"); }
            }

            // 5) Stall.
            if (dvKmh >= stallMinDv && Chance(CrashRules.StallChance(sev, prox))) { Stall(s, now); report.Add("engine stalled"); }

            // 6) Wheels, tyres and steering geometry.
            if (tyreDamage || steeringDamage) Safe("WHEELS", delegate { Wheels(s, m, contact, zone, dvKmh, sev, report); });
        }

        private void Finish(VehState s, Vehicle v, ImpactZone zone, float cy, float dvKmh, float sev, Vector3 preVel, bool isPlayerVeh, int cls, List<string> report, int now)
        {
            ModelInfo m = GetModel(v);
            bool bike = CrashRules.IsTwoWheeler(cls);
            // 8) Occupants.
            if (occupants && !bike) Safe("OCCUPANTS", delegate { Occupants(s, m, zone, cy, dvKmh, preVel, now); });

            // 9) Ambient drivers react like real people after a crash.
            if (npcReactions && !isPlayerVeh && dvKmh >= npcReactMinDv) Safe("NPC", delegate { StartNpcReaction(s, dvKmh, now); });

            crashes++;
            lastDvShown = (int)dvKmh;
            lastCrashText = (int)dvKmh + " km/h " + CrashRules.ZoneLabel(zone) + " sev=" + sev.ToString("0.00") + " moteur=" + (int)v.EngineHealth;
            // (No player feedback any more: no shake, daze or stun; RealCrash applies to NPCs only.)
            Safe("AFTER", delegate { AfterCrash(s, zone, dvKmh, preVel, isPlayerVeh, false, now); });
            if (logCrashes && (isPlayerVeh || dvKmh >= 35f))
                Log("CRASH #" + crashes + " veh=" + v.Handle + (isPlayerVeh ? " (player)" : "") + " " + lastCrashText + (report.Count > 0 ? " | " + string.Join(", ", report.Distinct().ToArray()) : ""));
        }

        private void Crumple(Vehicle v, ModelInfo m, ImpactZone zone, Vector3 p, Vector3 c, float dvKmh, float sev, float crumple)
        {
            float dmg = CrashRules.DeformDamage(dvKmh, crumple, deformBoost);
            if (dmg < 1f) return;
            float rad = CrashRules.DeformRadius(dvKmh);
            SetDamage(v, p, dmg, rad);
            if (!extraPoints) return;
            float w = m.Max.X - m.Min.X, l = m.Max.Y - m.Min.Y;
            Vector3 t = Vector3.Zero;
            if (zone == ImpactZone.Front || zone == ImpactZone.Rear) t = new Vector3(w * 0.3f, 0f, 0f);
            else if (zone == ImpactZone.Left || zone == ImpactZone.Right || zone == ImpactZone.Roof) t = new Vector3(0f, l * 0.22f, 0f);
            if (t.LengthSquared() > 0f)
            {
                SetDamage(v, Clip(m, p + t), dmg * 0.55f, rad * 0.85f);
                SetDamage(v, Clip(m, p - t), dmg * 0.55f, rad * 0.85f);
            }
            if (sev > 0.45f && zone != ImpactZone.Under)
            {
                float depth = Math.Min(0.7f, 0.25f + 0.5f * sev);
                SetDamage(v, Clip(m, p - c * depth), dmg * 0.5f, rad * 0.9f); // intrusion into engine bay / cabin
            }
            if (zone == ImpactZone.Roof && sev > 0.3f) SetDamage(v, new Vector3(0f, 0f, m.Max.Z), dmg * 0.7f, rad); // pillars fold
        }

        private void Wheels(VehState s, ModelInfo m, Vector3 contact, ImpactZone zone, float dvKmh, float sev, List<string> report)
        {
            if (dvKmh < 18f) return;
            const float reach = 1.25f;
            bool steerReported = false;
            bool canBurst = s.Veh.CanTiresBurst;
            for (int i = 0; i < m.Tyres.Count; i++)
            {
                Vector3 w = m.TyrePos[i];
                float d;
                if (zone == ImpactZone.Under) d = reach * 0.5f; // hard landing loads every wheel
                else
                {
                    float dx = contact.X - w.X, dy = contact.Y - w.Y;
                    d = (float)Math.Sqrt(dx * dx + dy * dy);
                }
                if (d > reach) continue;
                float k = (1f - d / reach) * sev;
                if (k < 0.08f) continue;
                int tyre = m.Tyres[i];
                if (tyreDamage && canBurst)
                {
                    double r = rng.NextDouble();
                    if (k > 0.55f && r < k * 0.6f)
                    {
                        Function.Call(Hash.SET_VEHICLE_TYRE_BURST, s.Veh, tyre, sev > 0.85f, 1000f);
                        report.Add("tyre " + TyreLabel(tyre) + " burst");
                    }
                    else if (r < k * 0.9f)
                    {
                        Function.Call(Hash.SET_VEHICLE_TYRE_BURST, s.Veh, tyre, false, 250f);
                        report.Add("tyre " + TyreLabel(tyre) + " flat");
                    }
                }
                if (steeringDamage && w.Y > 0f && k > 0.12f)
                {
                    float sign = w.X < 0f ? 1f : -1f; // a bent left wheel pulls the car left
                    s.SteerBias = CrashRules.Clamp(s.SteerBias + sign * k * 0.12f, -maxSteerBias, maxSteerBias);
                    if (!steerReported) { report.Add("steering bent"); steerReported = true; }
                }
            }
        }

        private void BodyParts(Vehicle v, ImpactZone zone, Vector3 contact, float dvKmh, float sev)
        {
            if (dvKmh < 18f) return;
            switch (zone)
            {
                case ImpactZone.Front:
                    Panel(v, VehicleDoorIndex.Hood, sev, 0.25f, 0.72f);
                    if (windowsBreak && dvKmh >= windscreenDv && Chance(CrashRules.Lerp(0.3f, 1f, sev))) SmashWindow(v, VehicleWindowIndex.Windshield);
                    if (sev > 0.65f)
                    {
                        Panel(v, VehicleDoorIndex.FrontLeftDoor, sev * 0.4f, 0.2f, 2f); // bent A-pillar pops the doors
                        Panel(v, VehicleDoorIndex.FrontRightDoor, sev * 0.4f, 0.2f, 2f);
                    }
                    break;
                case ImpactZone.Rear:
                    Panel(v, VehicleDoorIndex.Trunk, sev, 0.25f, 0.72f);
                    if (windowsBreak && dvKmh >= windscreenDv && Chance(CrashRules.Lerp(0.25f, 0.9f, sev))) SmashWindow(v, VehicleWindowIndex.BackWindshield);
                    break;
                case ImpactZone.Left:
                case ImpactZone.Right:
                    bool left = zone == ImpactZone.Left, front = contact.Y >= 0f;
                    VehicleDoorIndex nearDoor = left ? (front ? VehicleDoorIndex.FrontLeftDoor : VehicleDoorIndex.BackLeftDoor) : (front ? VehicleDoorIndex.FrontRightDoor : VehicleDoorIndex.BackRightDoor);
                    VehicleDoorIndex farDoor = left ? (front ? VehicleDoorIndex.BackLeftDoor : VehicleDoorIndex.FrontLeftDoor) : (front ? VehicleDoorIndex.BackRightDoor : VehicleDoorIndex.FrontRightDoor);
                    Panel(v, nearDoor, sev, 0.3f, 0.65f);
                    Panel(v, farDoor, sev * 0.5f, 0.3f, 0.8f);
                    if (windowsBreak)
                    {
                        VehicleWindowIndex nearWin = left ? (front ? VehicleWindowIndex.FrontLeftWindow : VehicleWindowIndex.BackLeftWindow) : (front ? VehicleWindowIndex.FrontRightWindow : VehicleWindowIndex.BackRightWindow);
                        VehicleWindowIndex farWin = left ? (front ? VehicleWindowIndex.BackLeftWindow : VehicleWindowIndex.FrontLeftWindow) : (front ? VehicleWindowIndex.BackRightWindow : VehicleWindowIndex.FrontRightWindow);
                        if (Chance(0.35f + sev * 0.6f)) SmashWindow(v, nearWin);
                        if (Chance(sev * 0.5f)) SmashWindow(v, farWin);
                    }
                    break;
                case ImpactZone.Roof:
                    if (windowsBreak)
                    {
                        if (Chance(0.4f + sev * 0.6f)) SmashWindow(v, VehicleWindowIndex.Windshield);
                        if (Chance(sev * 0.7f)) SmashWindow(v, VehicleWindowIndex.FrontLeftWindow);
                        if (Chance(sev * 0.7f)) SmashWindow(v, VehicleWindowIndex.FrontRightWindow);
                        if (Chance(sev * 0.6f)) SmashWindow(v, VehicleWindowIndex.BackLeftWindow);
                        if (Chance(sev * 0.6f)) SmashWindow(v, VehicleWindowIndex.BackRightWindow);
                    }
                    break;
            }
        }

        private void Panel(Vehicle v, VehicleDoorIndex idx, float sev, float openAt, float breakAt)
        {
            if (!partsBreak || sev < openAt || !v.Doors.Contains(idx)) return;
            VehicleDoor d = v.Doors[idx];
            if (d.IsBroken) return;
            if (sev >= breakAt && Chance((sev - breakAt) / Math.Max(0.01f, 1f - breakAt) * 0.6f + 0.15f))
            {
                d.Break(true); // stays in the world as debris
                return;
            }
            if (Chance(sev)) d.Open(true, false); // latch gone: the panel swings loose
        }

        private void Occupants(VehState s, ModelInfo m, ImpactZone zone, float cy, float dvKmh, Vector3 preVel, int now)
        {
            Vehicle v = s.Veh;
            Ped[] occ = v.Occupants;
            if (occ == null || occ.Length == 0) return;
            int playerHandle = Game.Player.Character.Handle;
            float frontal = CrashRules.Clamp(cy, 0f, 1f);
            for (int i = 0; i < occ.Length; i++)
            {
                Ped p = occ[i];
                if (p == null || !p.Exists() || p.IsDead) continue;
                bool isPlayer = p.Handle == playerHandle;
                if (isPlayer) continue;   // crash injuries and ejection are for NPCs only
                bool belted = isPlayer ? playerBelted : CrashRules.IsBelted(p.Handle, npcBeltPercent);
                float hp = CrashRules.InjuryHp(dvKmh, belted, isPlayer ? playerInjuryScale : npcInjuryScale);
                if (zone == ImpactZone.Rear) hp *= 0.5f; // the seat back absorbs most of it
                else if (zone == ImpactZone.Left || zone == ImpactZone.Right)
                    hp *= (IsLeftSeat(p.SeatIndex) == (zone == ImpactZone.Left)) ? 1.25f : 0.7f;

                bool mayEject = isPlayer ? playerEjection : (npcEjection && !p.IsPersistent);
                if (mayEject && !belted && Chance(CrashRules.EjectChance(dvKmh, frontal, ejectMinDv)) && Eject(p, v, m, preVel, now))
                    hp *= 1.3f;

                if (hp >= 1f) Injure(p, isPlayer, hp);
                if (bloodDecals && hp > 25f) Function.Call(Hash.APPLY_PED_DAMAGE_PACK, p, hp > 70f ? "Car_Crash_Heavy" : "Car_Crash_Light", 0f, 1f);
                if (!isPlayer && hp > 8f && p.IsAlive && Chance(0.5f))
                    Function.Call(Hash.PLAY_PED_AMBIENT_SPEECH_NATIVE, p, "GENERIC_SHOCKED_HIGH", "SPEECH_PARAMS_FORCE_SHOUTED", 0);
            }
        }

        private static bool IsLeftSeat(VehicleSeat seat)
        {
            return seat == VehicleSeat.Driver || seat == VehicleSeat.LeftRear;
        }

        private void Injure(Ped p, bool isPlayer, float hp)
        {
            float threshold = p.FatalInjuryHealthThreshold;
            if (threshold <= 0f || threshold > 150f) threshold = 100f;
            bool mayDie = isPlayer ? playerCanDie : !p.IsPersistent; // mission peds are hurt but never killed
            if (mayDie) { p.ApplyDamage((int)Math.Ceiling(hp)); return; }
            float floor = threshold + 20f, h = p.HealthFloat;
            if (h <= floor) return;
            p.HealthFloat = Math.Max(floor, h - hp);
        }

        private bool Eject(Ped p, Vehicle v, ModelInfo m, Vector3 preVel, int now)
        {
            if (preVel.Length() < 8f) return false;
            Vector3 pos = v.GetOffsetPosition(new Vector3(0f, m.Max.Y + 0.8f, m.Max.Z * 0.5f + 0.35f));
            SmashWindow(v, VehicleWindowIndex.Windshield);
            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, p);
            p.Position = pos;
            Function.Call(Hash.SET_PED_TO_RAGDOLL, p, 6000, 9000, 0, false, false, false);
            Vector3 fly = preVel * 0.8f + v.UpVector * 1.8f;
            p.Velocity = fly;
            Ped ped = p;
            // Ragdoll bodies take the entity velocity a frame later; push again so the body really flies.
            Schedule(now + 1, delegate { if (ped.Exists() && ped.IsRagdoll) ped.Velocity = fly; });
            Schedule(now + 40, delegate { if (ped.Exists() && ped.IsRagdoll) ped.Velocity = fly * 0.95f; });
            return true;
        }

        private void Stall(VehState s, int now)
        {
            if (s.Stalled) return;
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, s.Veh, false, true, true);
            s.Stalled = true;
            s.StalledAt = now;
            s.NextRestartAt = now + 1200;
            stalledHandles.Add(s.Handle);
        }

        private void Restart(VehState s)
        {
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, s.Veh, true, false, false);
            s.Stalled = false;
            stalledHandles.Remove(s.Handle);
        }

        private void StartNpcReaction(VehState s, float dvKmh, int now)
        {
            Vehicle v = s.Veh;
            Ped d = v.Driver;
            if (d == null || !d.Exists() || d.IsDead || d.IsPlayer || d.IsPersistent) return;
            if (v.IsSirenActive || v.ClassType == VehicleClass.Emergency || d.IsInCombat || d.IsFleeing) return;
            if (s.NpcStage != 0) return;
            s.NpcDriver = d;
            s.NpcSevere = s.Stalled || v.EngineHealth < 450f || dvKmh > 45f;
            s.NpcStage = 1;
            s.NpcNextAt = now + 700;
        }

        private void NpcUpdate(VehState s, int now)
        {
            if (s.NpcStage == 0 || now < s.NpcNextAt) return;
            Vehicle v = s.Veh;
            Ped d = s.NpcDriver;
            if (d == null || !d.Exists() || d.IsDead) { s.NpcStage = 0; Hazards(v, false); return; }
            switch (s.NpcStage)
            {
                case 1: // just after the hit: stop and put the hazards on
                    if (d.IsInVehicle(v)) v.BringToHalt(4f, 3, false);
                    Hazards(v, true);
                    s.NpcStage = s.NpcSevere ? 2 : 3;
                    s.NpcNextAt = now + (s.NpcSevere ? 2200 : 4500);
                    break;
                case 2: // real damage: the driver gets out and calls for help
                    if (d.IsInVehicle(v)) Function.Call(Hash.TASK_LEAVE_VEHICLE, d, v, 0);
                    s.NpcStage = 4;
                    s.NpcNextAt = now + 2600;
                    break;
                case 3: // light bump: try the engine and carry on
                    Hazards(v, false);
                    if (s.Stalled && !s.Seized && Chance(CrashRules.RestartChance(v.EngineHealth, deadEngine))) Restart(s);
                    if (!s.Stalled && d.IsInVehicle(v)) Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, d, v, 14f, 786603);
                    s.NpcStage = 0;
                    break;
                case 4:
                    if (!d.IsInVehicle()) Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, d, "WORLD_HUMAN_STAND_MOBILE", 0, true);
                    s.NpcStage = 0;
                    break;
                default:
                    s.NpcStage = 0;
                    break;
            }
        }

        private static void Hazards(Vehicle v, bool on)
        {
            if (v == null || !v.Exists()) return;
            v.IsLeftIndicatorLightOn = on;
            v.IsRightIndicatorLightOn = on;
        }

        // =====================================================================================
        // Continuous damage simulation (4 Hz)
        // =====================================================================================
        private void SlowUpdate(Ped player, int now, float dt)
        {
            for (int i = 0; i < stateList.Count; i++)
            {
                VehState s = stateList[i];
                Vehicle v = s.Veh;
                if (!s.HasDamage || v == null || !v.Exists() || v.IsDead) continue;
                try
                {
                    if (v.EngineHealth >= 999f && v.BodyHealth >= 999f) { ResetDamage(s); continue; } // repaired
                    bool running = v.IsEngineRunning;
                    bool playerDrives = v.Handle == playerVehicle;
                    // Mechanical failures are for NPC cars only: the moment you drive one, it works.
                    if (playerDrives && !playerMechanical) { if (s.Stalled) Restart(s); ResetDamage(s); continue; }
                    float throttle = playerDrives ? Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, (int)GTA.Control.VehicleAccelerate) : 0.5f;

                    if (s.RadiatorLeak > 0f && s.Coolant > 0f)
                        s.Coolant = Math.Max(0f, s.Coolant - s.RadiatorLeak * dt * (running ? 1f : 0.35f));

                    float eh = v.EngineHealth, loss = 0f;
                    bool oilEmpty = false;
                    if (overheat) loss += CrashRules.OverheatDamagePerSecond(s.Coolant, running, throttle) * dt;
                    if (oilLeaks && s.OilLeak > 0f)
                    {
                        float vol = Math.Max(0.5f, v.OilVolume);
                        float lvl = Math.Max(0f, v.OilLevel - s.OilLeak * vol * dt);
                        v.OilLevel = lvl;
                        oilEmpty = lvl <= vol * 0.08f;
                        if (oilEmpty && running) loss += 10f * dt;
                    }
                    if (running && eh < 300f && eh > 120f) loss += 1.5f * dt; // cascading failure: a wrecked engine keeps dying
                    if (loss > 0f && eh > SeizeFloor)
                    {
                        float ne = Math.Max(SeizeFloor, eh - loss);
                        v.EngineHealth = ne;
                        if (ne <= SeizeFloor + 0.5f && running && (s.Coolant <= 0.01f || oilEmpty))
                        {
                            s.Seized = true;
                            Stall(s, now);
                            if (playerDrives && showReport) GTA.UI.Notification.PostTicker("~r~ENGINE SEIZED~w~ (" + (oilEmpty ? "out of oil" : "overheating") + ")", true, false);
                        }
                    }

                    // Mission / pursuit drivers do not sit forever with a stalled engine.
                    if (s.Stalled && !s.Seized && !playerDrives && s.NpcStage == 0 && now >= s.NextRestartAt && now - s.StalledAt > 3500)
                    {
                        s.NextRestartAt = now + 3500;
                        Ped d = v.Driver;
                        if (d != null && d.Exists() && !d.IsPlayer && Chance(CrashRules.RestartChance(v.EngineHealth, deadEngine))) Restart(s);
                    }

                    if (npcReactions) NpcUpdate(s, now);
                }
                catch (Exception ex) { LogThrottled("SLOW", "SLOW " + ex.Message); }
            }
        }

        private void ResetDamage(VehState s)
        {
            s.HasDamage = false;
            s.Coolant = 1f;
            s.RadiatorLeak = 0f;
            s.OilLeak = 0f;
            s.Seized = false;
            s.Stalled = false;
            s.NpcStage = 0;
            stalledHandles.Remove(s.Handle);
            if (Math.Abs(s.SteerBias) > 0f) { s.SteerBias = 0f; Function.Call(Hash.SET_VEHICLE_STEER_BIAS, s.Veh, 0f); }
        }

        // =====================================================================================
        // Player
        // =====================================================================================
        private void PlayerFrame(Ped player, int now)
        {
            Vehicle pv = player.CurrentVehicle;
            int handle = (pv != null && pv.Exists()) ? pv.Handle : 0;
            if (handle != playerVehicle)
            {
                if (playerVehicle != 0) ClearSteer(playerVehicle);
                playerVehicle = handle;
                PlayerCarVanilla(handle != 0 ? pv : null);
                if (handle != 0 && !CrashRules.IsTwoWheeler((int)pv.ClassType))
                {
                    playerBelted = autoBuckle;
                    if (autoBuckle && beltHints < 2)
                    {
                        beltHints++;
                        GTA.UI.Notification.PostTicker("Seat belt fastened (~b~" + KeyLabel(beltKey) + "~w~ to remove it)", false, false);
                    }
                }
            }
            if (fxActive && now >= fxStopAt) { Function.Call(Hash.ANIMPOSTFX_STOP, DazeFx); fxActive = false; }
            if (handle == 0) return;

            if (now < stunUntil)
            {
                DisableControl(GTA.Control.VehicleAccelerate);
                DisableControl(GTA.Control.VehicleBrake);
                DisableControl(GTA.Control.VehicleMoveLeftRight);
                DisableControl(GTA.Control.VehicleHandbrake);
            }

            VehState s;
            if (!states.TryGetValue(handle, out s)) return;
            Ped driver = pv.Driver;
            if (driver == null || driver.Handle != player.Handle) return;

            if (limpMode && playerMechanical && s.HasDamage)
            {
                float tf = CrashRules.TorqueFactor(pv.EngineHealth);
                if (s.Coolant < 0.2f) tf *= 0.85f;
                if (pv.EngineHealth < 300f && rng.NextDouble() < 0.06) tf *= 0.4f; // misfire stutter
                if (tf < 0.995f) pv.EngineTorqueMultiplier = tf; // must be refreshed every frame
            }
            if (steeringDamage && playerMechanical && Math.Abs(s.SteerBias) > 0.005f) Function.Call(Hash.SET_VEHICLE_STEER_BIAS, pv, s.SteerBias);

            if (s.Stalled)
            {
                if (pv.IsEngineRunning && now - s.StalledAt > 800 && !s.Seized)
                {
                    s.Stalled = false; // something else restarted it
                    stalledHandles.Remove(s.Handle);
                }
                else
                {
                    GTA.UI.Screen.ShowHelpTextThisFrame(s.Seized ? "Engine seized: repair needed." : "Engine stalled: hold ~INPUT_VEH_ACCELERATE~ to restart.");
                    if (pv.IsEngineRunning) Function.Call(Hash.SET_VEHICLE_ENGINE_ON, pv, false, true, true);
                    if (!s.Seized && now >= s.NextRestartAt && Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, (int)GTA.Control.VehicleAccelerate))
                    {
                        s.NextRestartAt = now + 1500;
                        if (Chance(CrashRules.RestartChance(pv.EngineHealth, deadEngine))) Restart(s);
                    }
                }
            }

            if (beltIndicator && !playerBelted && !CrashRules.IsTwoWheeler((int)pv.ClassType) && pv.Speed > 4f) DrawBeltWarning();
        }

        private void PlayerFeedback(VehState s, ImpactZone zone, float dvKmh, float sev, List<string> report, int now)
        {
            if (cameraShake)
                Function.Call(Hash.SHAKE_GAMEPLAY_CAM, sev > 0.6f ? "LARGE_EXPLOSION_SHAKE" : (sev > 0.25f ? "MEDIUM_EXPLOSION_SHAKE" : "SMALL_EXPLOSION_SHAKE"), CrashRules.Clamp(0.15f + sev * 1.3f, 0.15f, 1.5f));
            if (screenFx && dvKmh >= 30f)
            {
                int dur = (int)CrashRules.Lerp(1200f, 7000f, sev);
                Function.Call(Hash.ANIMPOSTFX_PLAY, DazeFx, dur, false);
                fxActive = true;
                fxStopAt = now + dur;
            }
            if (stun && dvKmh >= 45f) stunUntil = Math.Max(stunUntil, now + (int)CrashRules.Lerp(250f, stunMaxMs, sev));
            if (showReport && now - lastReportAt > 900)
            {
                lastReportAt = now;
                string text = "~r~CHOC " + (int)dvKmh + " km/h~w~ (" + CrashRules.ZoneLabel(zone) + ")~n~Moteur " + (int)CrashRules.Clamp(s.Veh.EngineHealth / 10f, 0f, 100f) + "%";
                if (report.Count > 0) text += " - " + string.Join(", ", report.Distinct().ToArray());
                if (!playerBelted && dvKmh >= 30f) text += "~n~~o~No seat belt!";
                GTA.UI.Notification.PostTicker(text, sev > 0.5f, false);
            }
        }

        private void DrawBeltWarning()
        {
            if (beltText == null)
                beltText = new GTA.UI.TextElement("SEATBELT", new PointF(262f, 690f), 0.42f, Color.FromArgb(235, 225, 45, 45), GTA.UI.Font.ChaletComprimeCologne, GTA.UI.Alignment.Left, true, true);
            beltText.Draw();
        }

        private void DrawDebug()
        {
            if (debugText == null)
                debugText = new GTA.UI.TextElement("", new PointF(12f, 12f), 0.32f, Color.White, GTA.UI.Font.ChaletLondon, GTA.UI.Alignment.Left, true, true);
            debugText.Caption = "RealCrashV | tracked " + stateList.Count + " | impacts " + crashes + " | last: " + lastCrashText
                + " | belt " + (playerBelted ? "yes" : "NO") + " | handling " + handling.Count;
            debugText.Draw();
        }

        private void ClearSteer(int handle)
        {
            VehState s;
            if (states.TryGetValue(handle, out s) && s.Veh != null && s.Veh.Exists() && Math.Abs(s.SteerBias) > 0f)
                Function.Call(Hash.SET_VEHICLE_STEER_BIAS, s.Veh, 0f);
        }

        // =====================================================================================
        // Input / lifecycle
        // =====================================================================================
        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (e.KeyData == beltKey)
                {
                    Vehicle pv = Game.Player.Character.CurrentVehicle;
                    if (pv == null || !pv.Exists() || CrashRules.IsTwoWheeler((int)pv.ClassType)) return;
                    playerBelted = !playerBelted;
                    Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "NAV_UP_DOWN", "HUD_FRONTEND_DEFAULT_SOUNDSET", true);
                    GTA.UI.Notification.PostTicker(playerBelted ? "Seat belt ~g~fastened" : "Seat belt ~r~unfastened", false, false);
                }
                else if (e.KeyData == toggleKey)
                {
                    enabled = !enabled;
                    if (!enabled) Cleanup(); else lastScanAt = 0;
                    GTA.UI.Notification.PostTicker("RealCrashV " + (enabled ? "~g~ACTIVE" : "~r~DISABLED"), false, false);
                    Log("TOGGLE enabled=" + enabled);
                }
            }
            catch (Exception ex) { LogThrottled("KEY", "KEY " + ex.Message); }
        }

        private void Cleanup()
        {
            RestoreHandling();
            if (fxActive) { Function.Call(Hash.ANIMPOSTFX_STOP, DazeFx); fxActive = false; }
            if (playerVehicle != 0) ClearSteer(playerVehicle);
            for (int i = 0; i < stateList.Count; i++)
            {
                VehState s = stateList[i];
                if (s.Veh != null && s.Veh.Exists() && s.Stalled && !s.Seized) Restart(s);
            }
            states.Clear();
            stateList.Clear();
            stalledHandles.Clear();
            pending.Clear();
            stunUntil = 0;
            playerVehicle = 0;
            ClearAftermath();
        }

        private void OnAborted(object sender, EventArgs e)
        {
            try { Cleanup(); } catch { }
            Log("UNLOADED crashes=" + crashes);
        }

        // =====================================================================================
        // Helpers
        // =====================================================================================
        private ModelInfo GetModel(Vehicle v)
        {
            int key = v.Model.Hash;
            ModelInfo m;
            if (models.TryGetValue(key, out m)) return m;
            m = new ModelInfo();
            Vector3 mn, mx;
            v.Model.GetDimensions(out mn, out mx);
            if (mx.Y - mn.Y < 0.5f || mx.X - mn.X < 0.3f) { mn = new Vector3(-0.9f, -2.2f, -0.6f); mx = new Vector3(0.9f, 2.2f, 0.9f); }
            m.Min = mn;
            m.Max = mx;
            m.Engine = new Vector3(0f, mx.Y * 0.6f, 0f);
            try
            {
                if (v.Bones.Contains("engine"))
                {
                    EntityBone b = v.Bones["engine"];
                    if (b.IsValid) m.Engine = v.GetPositionOffset(b.Position);
                }
            }
            catch { }
            m.EngineFront = m.Engine.Y >= 0f;
            string[] names = { "wheel_lf", "wheel_rf", "wheel_lm1", "wheel_rm1", "wheel_lr", "wheel_rr" }; // = SET_VEHICLE_TYRE_BURST indices 0..5
            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    if (!v.Bones.Contains(names[i])) continue;
                    EntityBone b = v.Bones[names[i]];
                    if (!b.IsValid) continue;
                    m.Tyres.Add(i);
                    m.TyrePos.Add(v.GetPositionOffset(b.Position));
                }
                catch { }
            }
            models[key] = m;
            return m;
        }

        private static Vector3 Clip(ModelInfo m, Vector3 p)
        {
            return new Vector3(CrashRules.Clamp(p.X, m.Min.X, m.Max.X), CrashRules.Clamp(p.Y, m.Min.Y, m.Max.Y), CrashRules.Clamp(p.Z, m.Min.Z, m.Max.Z));
        }

        private static void SetDamage(Vehicle v, Vector3 local, float damage, float radius)
        {
            Function.Call(Hash.SET_VEHICLE_DAMAGE, v, local.X, local.Y, local.Z, damage, radius, true);
        }

        private static void SmashWindow(Vehicle v, VehicleWindowIndex idx)
        {
            if (v.HasBulletProofGlass) return;
            if (Function.Call<bool>(Hash.IS_VEHICLE_WINDOW_INTACT, v, (int)idx)) Function.Call(Hash.SMASH_VEHICLE_WINDOW, v, (int)idx);
        }

        private static string TyreLabel(int tyre)
        {
            switch (tyre)
            {
                case 0: return "FL";
                case 1: return "FR";
                case 2: return "ML";
                case 3: return "MR";
                case 4: return "RL";
                default: return "RR";
            }
        }

        private static string KeyLabel(Keys k)
        {
            return k.ToString().Replace(", ", "+").Replace("Control", "Ctrl").Replace("Shift", "Maj");
        }

        private bool Chance(float p) { return p > 0f && rng.NextDouble() < p; }

        private static void DisableControl(GTA.Control c)
        {
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)c, true);
        }

        private void Schedule(int at, Action run)
        {
            Pending p = new Pending();
            p.At = at;
            p.Run = run;
            pending.Add(p);
        }

        private void RunPending(int now)
        {
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                if (pending[i].At > now) continue;
                Action run = pending[i].Run;
                pending.RemoveAt(i);
                try { run(); } catch (Exception ex) { LogThrottled("PENDING", "PENDING " + ex.Message); }
            }
        }

        private void Safe(string tag, Action a)
        {
            try { a(); } catch (Exception ex) { LogThrottled(tag, tag + " " + ex.Message); }
        }

        private void LogThrottled(string key, string text)
        {
            int now = Environment.TickCount, last;
            if (logThrottle.TryGetValue(key, out last) && now - last < 5000) return;
            logThrottle[key] = now;
            Log(text);
        }

        private static void Log(string text)
        {
            try
            {
                FileInfo fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 1500000) File.Copy(LogPath, LogPath + ".old", true);
                if (fi.Exists && fi.Length > 1500000) File.WriteAllText(LogPath, "");
                File.AppendAllText(LogPath, DateTime.Now.ToString("s") + " " + text + Environment.NewLine);
            }
            catch { }
        }
    }
}
