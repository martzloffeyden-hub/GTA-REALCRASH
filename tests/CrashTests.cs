using System;
using RealCrashV;

// Offline checks of the crash rules (no GTA needed). Exit code 0 = all passed.
public static class CrashTests
{
    private static int failed, passed;

    private static void Check(bool ok, string name)
    {
        if (ok) { passed++; return; }
        failed++;
        Console.WriteLine("FAIL " + name);
    }

    private static bool Near(float a, float b, float eps) { return Math.Abs(a - b) <= eps; }

    public static int Main()
    {
        // Severity
        Check(CrashRules.Severity(5f, 12f, 85f) == 0f, "severity below threshold");
        Check(CrashRules.Severity(85f, 12f, 85f) == 1f, "severity at max");
        Check(Near(CrashRules.Severity(48.5f, 12f, 85f), 0.5f, 0.001f), "severity midpoint");

        // Impact zones (contact direction)
        Check(CrashRules.Zone(0f, 1f, 0f) == ImpactZone.Front, "zone front");
        Check(CrashRules.Zone(0f, -1f, 0f) == ImpactZone.Rear, "zone rear");
        Check(CrashRules.Zone(-1f, 0.2f, 0f) == ImpactZone.Left, "zone left");
        Check(CrashRules.Zone(1f, -0.3f, 0f) == ImpactZone.Right, "zone right");
        Check(CrashRules.Zone(0.1f, 0.1f, 0.9f) == ImpactZone.Roof, "zone roof");
        Check(CrashRules.Zone(0f, 0.2f, -0.9f) == ImpactZone.Under, "zone under");

        // Contact projection on a 2 x 4.6 x 1.5 box
        float px, py, pz;
        CrashRules.ContactOnBox(0f, 1f, 0f, -1f, -2.3f, -0.5f, 1f, 2.3f, 1f, out px, out py, out pz);
        Check(Near(px, 0f, 0.001f) && Near(py, 2.3f, 0.001f), "front contact on bumper");
        CrashRules.ContactOnBox(-1f, 0f, 0f, -1f, -2.3f, -0.5f, 1f, 2.3f, 1f, out px, out py, out pz);
        Check(Near(px, -1f, 0.001f) && Near(py, 0f, 0.001f), "left contact on door");
        CrashRules.ContactOnBox(1f, 1f, 0f, -1f, -2.3f, -0.5f, 1f, 2.3f, 1f, out px, out py, out pz);
        Check(px <= 1f && py <= 2.3f && Near(px, 1f, 0.001f), "corner contact stays on box");
        CrashRules.ContactOnBox(0f, 0f, 0f, -1f, -2.3f, -0.5f, 1f, 2.3f, 1f, out px, out py, out pz);
        Check(Near(py, 2.3f, 0.001f), "zero direction falls back to front");

        // Deformation grows with energy and is capped
        Check(CrashRules.DeformDamage(9f, 1f, 1f) == 0f, "no deformation under 10 km/h");
        float d30 = CrashRules.DeformDamage(30f, 1f, 1f), d60 = CrashRules.DeformDamage(60f, 1f, 1f);
        Check(d60 > d30 * 2.5f, "deformation superlinear");
        Check(CrashRules.DeformDamage(300f, 1.15f, 3f) <= 3200f, "deformation capped");
        Check(CrashRules.DeformDamage(60f, 0f, 1f) == 0f, "unsimulated class does not deform");
        Check(CrashRules.DeformRadius(200f) <= 1.8f && CrashRules.DeformRadius(0f) >= 0.5f, "radius clamped");

        // Engine
        Check(CrashRules.EngineDamage(14f, 1f, 1f) == 0f, "no engine damage under 15 km/h");
        Check(CrashRules.EngineDamage(60f, 1f, 1f) > CrashRules.EngineDamage(60f, 0.3f, 1f), "proximity matters");
        Check(CrashRules.EngineAfterCrash(1000f, 300f, 30f) == 700f, "engine health subtracts");
        Check(CrashRules.EngineAfterCrash(1000f, 5000f, 30f) == 30f, "engine floor");
        Check(CrashRules.EngineAfterCrash(10f, 50f, 30f) == 10f, "engine never raised by floor");
        Check(CrashRules.EngineProximity(0f, 2.3f) == 1f && CrashRules.EngineProximity(10f, 2.3f) == 0f, "proximity range");
        Check(CrashRules.TorqueFactor(1000f) == 1f && Near(CrashRules.TorqueFactor(50f), 0.3f, 0.001f), "torque factor range");
        Check(CrashRules.TorqueFactor(400f) < 1f && CrashRules.TorqueFactor(400f) > 0.3f, "torque factor mid");
        Check(CrashRules.RestartChance(90f, 100f) == 0f, "dead engine never restarts");
        Check(CrashRules.RestartChance(1000f, 100f) <= 0.95f && CrashRules.RestartChance(150f, 100f) >= 0.15f, "restart chance clamp");
        Check(CrashRules.StallChance(1f, 1f) <= 0.95f && CrashRules.StallChance(0f, 0f) > 0f, "stall chance range");

        // Overheating
        Check(CrashRules.OverheatDamagePerSecond(0.5f, true, 1f) == 0f, "no overheat with coolant");
        Check(CrashRules.OverheatDamagePerSecond(0f, false, 1f) == 0f, "no overheat engine off");
        Check(CrashRules.OverheatDamagePerSecond(0f, true, 1f) > CrashRules.OverheatDamagePerSecond(0.3f, true, 1f), "overheat grows as coolant drops");

        // Occupants
        Check(CrashRules.InjuryHp(19f, false, 1f) == 0f, "no injury under 20 km/h");
        Check(CrashRules.InjuryHp(60f, true, 1f) < CrashRules.InjuryHp(60f, false, 1f) * 0.5f, "seat belt protects");
        Check(CrashRules.InjuryHp(500f, false, 4f) <= 400f, "injury capped");
        Check(CrashRules.EjectChance(45f, 1f, 50f) == 0f, "no ejection under threshold");
        Check(CrashRules.EjectChance(80f, 0.3f, 50f) == 0f, "no ejection on side impact");
        Check(CrashRules.EjectChance(200f, 1f, 50f) <= 0.9f && CrashRules.EjectChance(55f, 1f, 50f) >= 0.15f, "ejection clamp");
        int belted = 0;
        for (int h = 1000; h < 11000; h++) if (CrashRules.IsBelted(h * 7, 80)) belted++;
        Check(belted > 7400 && belted < 8600, "npc belt rate close to 80% (" + belted + ")");
        Check(CrashRules.IsBelted(12345, 80) == CrashRules.IsBelted(12345, 80), "belt deterministic");
        Check(!CrashRules.IsBelted(5, 0) && CrashRules.IsBelted(5, 100), "belt extremes");

        // Handling multipliers
        Check(Near(CrashRules.BoostedMult(0.8f, 1.6f, 2.2f), 1.28f, 0.001f), "boost multiplies");
        Check(CrashRules.BoostedMult(1.8f, 1.6f, 2.2f) == 2.2f, "boost capped");
        Check(CrashRules.BoostedMult(3f, 1.6f, 2.2f) == 3f, "boost never lowers original");
        Check(CrashRules.BoostedMult(0f, 1.6f, 2.2f) == 0f, "disabled deformation stays disabled");
        Check(CrashRules.PlausibleMult(0.7f) && !CrashRules.PlausibleMult(float.NaN) && !CrashRules.PlausibleMult(-1f) && !CrashRules.PlausibleMult(1e9f), "plausibility filter");

        // Classes
        Check(!CrashRules.IsSimulatedClass(13) && !CrashRules.IsSimulatedClass(14) && !CrashRules.IsSimulatedClass(15) && !CrashRules.IsSimulatedClass(16) && !CrashRules.IsSimulatedClass(21), "bikes/boats/air/trains excluded");
        Check(CrashRules.IsSimulatedClass(0) && CrashRules.IsSimulatedClass(8) && CrashRules.IsSimulatedClass(20), "cars, motorbikes, trucks simulated");
        Check(CrashRules.ClassCrumple(19) < CrashRules.ClassCrumple(0), "military stiffer than compacts");

        // Teleport filter
        Check(CrashRules.IsTeleport(50f, 20f, 0.016f), "teleport detected");
        Check(!CrashRules.IsTeleport(0.4f, 25f, 0.016f), "normal motion accepted");

        // Peak delta-V on a ring buffer: 25 m/s -> 5 m/s wall impact = 72 km/h
        VelSample[] ring = new VelSample[8];
        int head = -1, count = 0;
        float[] speeds = { 25f, 25f, 24.9f, 12f, 5f };
        for (int i = 0; i < speeds.Length; i++)
        {
            head = (head + 1) % ring.Length;
            ring[head].Y = speeds[i];
            ring[head].T = i * 16;
            if (count < ring.Length) count++;
        }
        float dv;
        int pre = CrashRules.PeakDelta(ring, count, head, 130, out dv);
        Check(pre >= 0 && Near(dv * CrashRules.MsToKmh, 72f, 0.5f), "peak delta-V 72 km/h (" + dv * CrashRules.MsToKmh + ")");
        pre = CrashRules.PeakDelta(ring, count, head, 20, out dv);
        Check(Near(dv, 7f, 0.01f), "window limits history");
        pre = CrashRules.PeakDelta(ring, 1, head, 130, out dv);
        Check(pre == -1 && dv == 0f, "no history no impact");

        // Gentle braking (0.9 g) must never look like a crash at the default 12 km/h threshold.
        VelSample[] brake = new VelSample[8];
        head = -1; count = 0;
        for (int i = 0; i < 8; i++)
        {
            head = (head + 1) % brake.Length;
            brake[head].Y = 30f - 0.9f * 9.81f * (i * 0.016f);
            brake[head].T = i * 16;
            if (count < brake.Length) count++;
        }
        CrashRules.PeakDelta(brake, count, head, 130, out dv);
        Check(dv * CrashRules.MsToKmh < 12f, "hard braking below crash threshold (" + dv * CrashRules.MsToKmh + ")");

        // ---- RealCrash 2: aftermath
        float g50 = CrashRules.PeakG(50f, 100);
        Check(g50 > 20f && g50 < 40f, "50 km/h delta-V ~28 g peak (" + g50 + ")");
        Check(CrashRules.AirbagDeploys(ImpactZone.Front, 30f) && !CrashRules.AirbagDeploys(ImpactZone.Front, 15f), "frontal airbag threshold");
        Check(CrashRules.AirbagDeploys(ImpactZone.Left, 20f) && !CrashRules.AirbagDeploys(ImpactZone.Rear, 60f), "side curtain yes, rear no");
        Check(CrashRules.ConcussionChance(60f, false, false, false) > CrashRules.ConcussionChance(60f, true, true, false), "belt and airbag protect the head");
        Check(CrashRules.ConcussionChance(40f, true, false, true) > CrashRules.ConcussionChance(40f, true, false, false), "rollover hits the head");
        Check(CrashRules.WhiplashChance(ImpactZone.Rear, 20f) > .3f && CrashRules.WhiplashChance(ImpactZone.Front, 20f) == 0f, "whiplash from rear impacts");
        Check(CrashRules.LegFractureChance(ImpactZone.Front, 80f) > .4f && CrashRules.LegFractureChance(ImpactZone.Rear, 80f) == 0f, "legs break in frontal intrusion");
        Check(CrashRules.ArmFractureChance(ImpactZone.Left, true, 70f) > .5f && CrashRules.ArmFractureChance(ImpactZone.Left, false, 70f) == 0f, "arm breaks on your side only");
        Check(CrashRules.RibFractureChance(45f, false) > CrashRules.RibFractureChance(45f, true), "no belt, the wheel breaks ribs");
        Check(CrashRules.UnconsciousChance(30f, true, true, false) == 0f && CrashRules.UnconsciousChance(80f, false, false, true) > .6f, "knockout needs a big hit");
        Check(CrashRules.HealMinutes(2) > CrashRules.HealMinutes(1), "a broken leg takes longer than whiplash");
        Check(CrashRules.RolledOver(170f) && CrashRules.RolledOver(-120f) && !CrashRules.RolledOver(40f), "rollover detection");
        Check(CrashRules.FenderBender(20f) && !CrashRules.FenderBender(60f), "fender bender range");
        string edrLine = CrashRules.EdrSummary(92f, 88f, 80f, .6f, 54f, 31f, true);
        Check(edrLine.Contains("92 km/h") && edrLine.Contains("airbags") && edrLine.Contains("31 g"), "black box line: " + edrLine);
        Check(CrashRules.EdrSummary(50f, 50f, 50f, -1f, 20f, 10f, false).Contains("no braking"), "black box without braking");

        Console.WriteLine("passed=" + passed + " failed=" + failed);
        return failed == 0 ? 0 : 1;
    }
}
