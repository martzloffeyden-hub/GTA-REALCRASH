using System;

namespace RealCrashV
{
    // Pure crash math (no GTA reference) so every rule can be unit-tested outside the game.
    // Units: speeds in km/h, health in GTA points, local axes X=right, Y=forward, Z=up.
    public enum ImpactZone { Front, Rear, Left, Right, Roof, Under }

    public struct VelSample
    {
        public float X, Y, Z;
        public int T;
    }

    public static class CrashRules
    {
        public const float MsToKmh = 3.6f;

        public static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
        public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
        public static float Lerp(float a, float b, float t) { return a + (b - a) * Clamp(t, 0f, 1f); }

        // 0 below minDv, 1 at or above maxDv.
        public static float Severity(float dvKmh, float minDv, float maxDv)
        {
            if (maxDv <= minDv) return dvKmh >= minDv ? 1f : 0f;
            return Clamp((dvKmh - minDv) / (maxDv - minDv), 0f, 1f);
        }

        // Largest velocity change between the newest sample and older samples inside the window.
        // Returns the index of the pre-impact sample, or -1 when there is no usable history.
        public static int PeakDelta(VelSample[] ring, int count, int newest, int windowMs, out float dv)
        {
            dv = 0f;
            if (ring == null || count < 2) return -1;
            int len = ring.Length;
            VelSample now = ring[newest];
            int best = -1;
            for (int k = 1; k < count; k++)
            {
                int i = (newest - k + len) % len;
                VelSample s = ring[i];
                if (now.T - s.T > windowMs) break;
                float dx = now.X - s.X, dy = now.Y - s.Y, dz = now.Z - s.Z;
                float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d > dv) { dv = d; best = i; }
            }
            return best;
        }

        // Where on the body the hit landed. Direction = unit vector from the centre towards the contact.
        public static ImpactZone Zone(float cx, float cy, float cz)
        {
            if (cz > 0.6f) return ImpactZone.Roof;
            if (cz < -0.6f) return ImpactZone.Under;
            if (Math.Abs(cy) >= Math.Abs(cx)) return cy >= 0f ? ImpactZone.Front : ImpactZone.Rear;
            return cx >= 0f ? ImpactZone.Right : ImpactZone.Left;
        }

        // Projects a direction from the box centre onto the surface of the model bounding box.
        public static void ContactOnBox(float dx, float dy, float dz,
            float minX, float minY, float minZ, float maxX, float maxY, float maxZ,
            out float px, out float py, out float pz)
        {
            float cxm = (minX + maxX) * 0.5f, cym = (minY + maxY) * 0.5f, czm = (minZ + maxZ) * 0.5f;
            float hx = Math.Max(0.05f, (maxX - minX) * 0.5f), hy = Math.Max(0.05f, (maxY - minY) * 0.5f), hz = Math.Max(0.05f, (maxZ - minZ) * 0.5f);
            float len = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (len < 1e-4f) { px = cxm; py = maxY; pz = czm; return; }
            dx /= len; dy /= len; dz /= len;
            float t = float.MaxValue;
            if (Math.Abs(dx) > 1e-4f) t = Math.Min(t, hx / Math.Abs(dx));
            if (Math.Abs(dy) > 1e-4f) t = Math.Min(t, hy / Math.Abs(dy));
            if (Math.Abs(dz) > 1e-4f) t = Math.Min(t, hz / Math.Abs(dz));
            px = Clamp(cxm + dx * t, minX, maxX);
            py = Clamp(cym + dy * t, minY, maxY);
            pz = Clamp(czm + dz * t, minZ, maxZ);
        }

        // How much a body crumples for a given class (VehicleClass enum order). 0 = not simulated.
        public static float ClassCrumple(int vehicleClass)
        {
            switch (vehicleClass)
            {
                case 0: return 1.15f;  // Compacts
                case 1: return 1.0f;   // Sedans
                case 2: return 0.85f;  // SUVs
                case 3: return 1.05f;  // Coupes
                case 4: return 0.95f;  // Muscle
                case 5: return 1.0f;   // SportsClassics
                case 6: return 1.05f;  // Sports
                case 7: return 1.1f;   // Super
                case 8: return 0.6f;   // Motorcycles
                case 9: return 0.85f;  // OffRoad
                case 10: return 0.55f; // Industrial
                case 11: return 0.7f;  // Utility
                case 12: return 0.85f; // Vans
                case 17: return 0.75f; // Service
                case 18: return 0.9f;  // Emergency
                case 19: return 0.3f;  // Military
                case 20: return 0.6f;  // Commercial
                case 22: return 1.1f;  // OpenWheel
                default: return 0f;    // Cycles, Boats, Helicopters, Planes, Trains
            }
        }

        public static bool IsSimulatedClass(int vehicleClass) { return ClassCrumple(vehicleClass) > 0f; }

        public static bool IsTwoWheeler(int vehicleClass) { return vehicleClass == 8; }

        // Extra SET_VEHICLE_DAMAGE amount: energy-like growth above a 10 km/h dead zone.
        public static float DeformDamage(float dvKmh, float crumple, float boost)
        {
            float x = dvKmh - 10f;
            if (x <= 0f || boost <= 0f || crumple <= 0f) return 0f;
            return Clamp(7f * (float)Math.Pow(x, 1.35) * crumple * boost, 0f, 3200f);
        }

        public static float DeformRadius(float dvKmh)
        {
            return Clamp(0.45f + 0.012f * dvKmh, 0.5f, 1.8f);
        }

        // Proximity 0..1 of the contact to the engine block.
        public static float EngineProximity(float distance, float halfLength)
        {
            float reach = Math.Max(1.5f, halfLength) * 1.1f;
            return Clamp(1f - distance / reach, 0f, 1f);
        }

        public static float EngineDamage(float dvKmh, float proximity, float scale)
        {
            float x = dvKmh - 15f;
            if (x <= 0f || proximity <= 0f || scale <= 0f) return 0f;
            return Clamp(4f * (float)Math.Pow(x, 1.4) * proximity * scale, 0f, 2000f);
        }

        // New engine health after a crash. Never raises health; floor keeps the engine out of fire range.
        public static float EngineAfterCrash(float before, float extraDamage, float floor)
        {
            float target = before - Math.Max(0f, extraDamage);
            if (target < floor) target = Math.Min(before, floor);
            return target;
        }

        public static float StallChance(float severity, float proximity)
        {
            return Clamp(0.1f + 1.1f * severity, 0f, 0.95f) * Lerp(0.4f, 1f, proximity);
        }

        public static float RestartChance(float engineHealth, float deadThreshold)
        {
            if (engineHealth <= deadThreshold) return 0f;
            return Clamp(engineHealth / 700f, 0.15f, 0.95f);
        }

        // "Limp mode": torque drops with engine health like a real damaged engine.
        public static float TorqueFactor(float engineHealth)
        {
            if (engineHealth >= 700f) return 1f;
            return Lerp(0.3f, 1f, (engineHealth - 50f) / 650f);
        }

        // Coolant fraction 0..1; no damage until the level falls under 35 %.
        public static float OverheatDamagePerSecond(float coolant, bool running, float throttle)
        {
            if (!running || coolant > 0.35f) return 0f;
            return Lerp(4f, 18f, (0.35f - coolant) / 0.35f) * (0.5f + 0.5f * Clamp(throttle, 0f, 1f));
        }

        // Occupant injury in HP (GTA peds have ~200). Seat belt + airbag absorb about 55 %.
        public static float InjuryHp(float dvKmh, bool belted, float scale)
        {
            float x = dvKmh - 20f;
            if (x <= 0f || scale <= 0f) return 0f;
            float hp = 0.35f * (float)Math.Pow(x, 1.5) * scale;
            if (belted) hp *= 0.45f;
            return Clamp(hp, 0f, 400f);
        }

        public static float EjectChance(float dvKmh, float frontalness, float minDv)
        {
            if (dvKmh < minDv || frontalness < 0.55f) return 0f;
            return Clamp((dvKmh - minDv) / 40f, 0.15f, 0.9f) * Clamp(frontalness, 0f, 1f);
        }

        // Deterministic belt usage per ped so the answer never flips between two crashes.
        public static bool IsBelted(int pedHandle, int percent)
        {
            if (percent <= 0) return false;
            if (percent >= 100) return true;
            uint h = unchecked((uint)pedHandle * 2654435761u);
            return (h >> 16) % 100u < (uint)percent;
        }

        // Scaled handling multiplier; a boost never exceeds the cap unless the original already did.
        public static float BoostedMult(float original, float mult, float cap)
        {
            if (original <= 0f || mult <= 0f) return original;
            float v = original * mult;
            if (mult > 1f && v > cap) v = Math.Max(original, cap);
            return v;
        }

        // Handling memory sanity check: refuse to write when the read values do not look like multipliers.
        public static bool PlausibleMult(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v) && v >= 0f && v <= 20f;
        }

        // Rejects velocity jumps caused by teleports (position moved far more than the speed allows).
        public static bool IsTeleport(float movedMeters, float speedMs, float dtSeconds)
        {
            float expected = speedMs * Math.Max(dtSeconds, 0.001f);
            return movedMeters > expected * 2.5f + 6f;
        }

        // ================================================================== RealCrash 2: aftermath
        // Peak deceleration in g. A real crash pulse lasts ~100 ms and peaks near twice its mean.
        public static float PeakG(float dvKmh, int pulseMs)
        {
            float t = Math.Max(40, pulseMs) / 1000f;
            return 2f * (dvKmh / 3.6f) / t / 9.81f;
        }

        // Frontal airbags fire from ~23 km/h of delta-V, side curtains from ~18 km/h.
        public static bool AirbagDeploys(ImpactZone z, float dvKmh)
        {
            if (z == ImpactZone.Front) return dvKmh >= 23f;
            if (z == ImpactZone.Left || z == ImpactZone.Right) return dvKmh >= 18f;
            return false;
        }

        // Probability of each lasting injury for an occupant.
        public static float ConcussionChance(float dvKmh, bool belted, bool airbag, bool rollover)
        {
            float x = (dvKmh - (belted ? 45f : 25f)) / 50f;
            if (airbag) x -= .15f;
            if (rollover) x += belted ? .25f : .5f;
            return Clamp(x, 0f, .9f);
        }

        public static float WhiplashChance(ImpactZone z, float dvKmh)
        {
            return z == ImpactZone.Rear ? Clamp((dvKmh - 8f) / 25f, 0f, .85f) : Clamp((dvKmh - 30f) / 80f, 0f, .3f);
        }

        // Footwell intrusion breaks legs in hard frontal crashes.
        public static float LegFractureChance(ImpactZone z, float dvKmh)
        {
            return z == ImpactZone.Front ? Clamp((dvKmh - 50f) / 45f, 0f, .7f) : 0f;
        }

        // Door intrusion on your side breaks an arm.
        public static float ArmFractureChance(ImpactZone z, bool yourSide, float dvKmh)
        {
            return (z == ImpactZone.Left || z == ImpactZone.Right) && yourSide ? Clamp((dvKmh - 35f) / 45f, 0f, .7f) : 0f;
        }

        // Belt loading (or the wheel without a belt) cracks ribs.
        public static float RibFractureChance(float dvKmh, bool belted)
        {
            return Clamp((dvKmh - (belted ? 50f : 30f)) / 50f, 0f, .75f);
        }

        // Knocked out cold.
        public static float UnconsciousChance(float dvKmh, bool belted, bool airbag, bool rollover)
        {
            float x = (dvKmh - (belted ? 60f : 40f)) / 40f + (rollover ? .3f : 0f) - (airbag ? .1f : 0f);
            return Clamp(x, 0f, .85f);
        }

        // Real minutes before an injury fades on its own (a hospital heals at once).
        public static int HealMinutes(int injury)
        {
            switch (injury)
            {
                case 0: return 6;   // concussion
                case 1: return 4;   // whiplash
                case 2: return 12;  // broken leg
                case 3: return 10;  // broken arm
                default: return 8;  // broken ribs
            }
        }

        // Upside down or on its side.
        public static bool RolledOver(float rollDeg) { return Math.Abs(rollDeg) > 100f; }

        // Minor bump between two drivers: they get out and argue.
        public static bool FenderBender(float dvKmh) { return dvKmh >= 10f && dvKmh < 40f; }

        // Event data recorder line: speed 5 s, 2 s and 1 s before impact and when braking started.
        public static string EdrSummary(float kmh5, float kmh2, float kmh1, float brakeSecBefore, float dvKmh, float g, bool airbag)
        {
            string s = "Black box: " + (int)kmh5 + " km/h at -5 s, " + (int)kmh2 + " a -2 s, " + (int)kmh1 + " a -1 s";
            s += brakeSecBefore < 0f ? ", no braking" : ", braking at -" + brakeSecBefore.ToString("0.0") + " s";
            s += ". Impact " + (int)dvKmh + " km/h, peak " + (int)g + " g" + (airbag ? ", airbags deployed." : ".");
            return s;
        }

        public static string ZoneLabel(ImpactZone z)
        {
            switch (z)
            {
                case ImpactZone.Front: return "front";
                case ImpactZone.Rear: return "rear";
                case ImpactZone.Left: return "left side";
                case ImpactZone.Right: return "right side";
                case ImpactZone.Roof: return "roof";
                default: return "underside";
            }
        }
    }
}
