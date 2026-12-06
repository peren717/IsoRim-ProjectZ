using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ProjectZ.Combat;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ProjectZ.Dev
{
    // Mode huntloop (CE pack issue 5: a hunt with Combat Extended and the CE pack froze the game; run with
    // -projectzfloors=2 -projectzseed=7, alone or with CE and its pack). A colonist with a bolt-action rifle and only the
    // Hunting work type hunts an elk (no revenge chance) that waits on the ground north of it; the game's own work scan
    // gives the hunt job (WorkGiver_HunterHunt, CE's WorkGiver_HunterHuntCE), the hunt runs on seeded ticks (vanilla's
    // JobDriver_Hunt, or CE's). Each case on its own strip (cleared on every level), under its own seed:
    //   cross    the hunter on floor 2 at the north edge of a 5x5 tower (stairs up from the south), the elk on the ground
    //            30 cells north: inside the rifle's range and sight, inside vanilla's hunt range (0.95 x range), beyond
    //            CE's (GetOptimalHuntRange: about 16 cells for an elk)
    //   same     the same on the ground (no tower)
    //   margin   as cross with the elk 36 cells north: beyond vanilla's hunt range (0.95 x range) by plain 3D distance,
    //            inside it by the weapon rule with the height bonus (+1 shooting down from floor 2)
    //   beyond   as cross with the elk 37 cells north: beyond vanilla's hunt range even with the height bonus, inside the
    //            rifle's range with it
    //   near     as cross with the elk 10 cells north: inside every hunt range from where the hunter stands
    // Checked per case: no hunt loop (a watchdog on JobDriver.JumpToToil: the hunter's toil jumps nested more
    // than HnLoopDepth deep in one call = the loop that overflowed the stack; it records the stack and cuts the job, so
    // the run never hangs); the hunter shot at the elk; with CE, its first shot from within CE's hunt range (CE's own
    // GetOptimalHuntRange, asked); without CE, by the hunt range as ProjectZ reads a request's range from the target (the weapon
    // rule: Range3D.Reach, the height bonus while that combat part is on): where the hunter stands within it (cross,
    // same, margin, near with the bonus on), its first shot from there (no walking); else (beyond) after walking, from
    // within it (as on one floor). With CE's AI group
    // of the CE pack off (-cepackfault=scoperead, the pack's M4 fault: CE's hunt then measures its range across the map's
    // floor bands, about 120 cells, and refuses the stay
    // ProjectZ answers in near): the same checks, and in near ProjectZ's safety net (a stay asked again in one tick,
    // CastPositionFinder_Patch.StayRepeats) answered at least once. "HNV" lines carry the case's values (base vs head); "HNT" lines the time of each cast position search of
    // the hunter (TryFindCastPosition, whole: every mod's patches) and its parts: ProjectZ's prefix (its decision between
    // floors), CastSpots.OwnFloor, the game's EvaluateCell, Reachability.CanReach, Verb.CanHitTargetFrom (CE's
    // overrides and CE's shot line search, TryFindCEShootLineFromTo, when CE is loaded). Inclusive times: a part's time is
    // inside its caller's. -projectzhuntrepeat=N runs the case list N times (on new strips: the later runs without JIT);
    // -projectzhuntcases=same (or any of cross,same,margin,near,beyond; another name fails the setup) runs only those.
    // ProjectZ's internals are named only by strings and looked up, so the file builds into the build before the fix.
    public static partial class TestRunner
    {
        private sealed class HuntCase
        {
            public string name;
            public int cx;       // the strip's centre column
            public bool cross;   // the hunter on floor 2 (the tower's north edge), else on the ground
            public int d;        // the elk this many cells north of the hunter's column
        }

        private const int HnHalfWidth = 6;          // the strip: columns cx-6..cx+6
        private const int HnBack = 10;              // the strip starts this many rows south of the hunter's row
        private const int HnFront = 4;              // and ends this many rows north of the elk
        private const int HnTowerHalf = 2;          // the tower: 5x5, its north edge row the hunter's row
        private const int HnStairsBack = 7;         // the stairs' centre this many rows south of the hunter's row (exit next to the tower)
        private const int HnCrossD = 30;            // the elk's distance in the cross and same cases
        private const int HnMarginD = 36;           // in the margin case
        private const int HnNearD = 10;             // in the near case
        private const int HnBeyondD = 37;           // in the beyond case (the farthest)
        private const int HnMaxTicks = 3000;        // until the first shot
        private const int HnAfterShotTicks = 600;   // the hunt goes on after the first shot
        private const int HnLoopDepth = 40;         // nested toil jumps of the hunter in one call: the loop
        private const string HnGun = "Gun_BoltActionRifle";
        private const string HnPrey = "Elk";

        private static List<HuntCase> hnCases;
        private static int hnCase, hnZ, hnShots, hnFirstShotTick, hnLoops, hnMaxDepth, hnDepth, hnJumpTick, hnJumpsThisTick, hnMaxJumpsTick;
        private static int hnStartTick, hnCastTick, hnCastsThisTick, hnMaxCastsTick, hnCastCalls, hnErrors0;
        private static bool hnPatched, hnCe, hnPack;
        private static Pawn hnHunter, hnElk;
        private static IntVec3 hnStart, hnElkStart, hnFirstShotFrom, hnElkAtShot;
        private static float hnFirstShotDist, hnHuntRange = -1f;
        private static string hnLoopNote, hnFirstLoopStack;
        private static readonly List<string> hnPath = new List<string>();

        // ---- the cast position search timers (only inside the hunter's TryFindCastPosition)
        private sealed class HnTimer
        {
            public string name;
            public int n, depth;
            public long ticks;
        }

        private static readonly Dictionary<MethodBase, HnTimer> hnTimers = new Dictionary<MethodBase, HnTimer>();
        private static readonly List<HnTimer> hnTimerList = new List<HnTimer>();
        private static int hnInCast;         // inside the hunter's TryFindCastPosition
        private static bool hnInWorkGiver;   // inside WorkGiver_HunterHunt.HasJobOnThing
        private static long hnCastStart;
        private static readonly List<string> hnCastLines = new List<string>();

        private static bool StepHuntLoop(Map map)
        {
            switch (stage)
            {
                case "hn_setup":
                    FQuiet(map, true);
                    Seeded("huntloop_setup", () => SetupHuntLoop(map));
                    return true;
                case "hn_case":
                    if (hnCase >= hnCases.Count)
                    {
                        Finish();
                        return true;
                    }
                    Seeded("huntloop_" + hnCases[hnCase].name, () => HnStart(map, hnCases[hnCase]));
                    return true;
                case "hn_report":
                    tickWatch = null;
                    Seeded("huntloop_report_" + hnCases[hnCase].name, () => HnReport(map, hnCases[hnCase]));
                    hnCase++;
                    Wait(2, "hn_case");
                    return true;
            }
            return false;
        }

        private static void SetupHuntLoop(Map map)
        {
            AnnexMapComponent an = ProjectZ.Annex(map);
            List<Pawn> cols = Colonists(map).OrderBy(p => p.thingIDNumber).ToList();
            hnHunter = cols.FirstOrDefault(p => !p.WorkTagIsDisabled(WorkTags.Violent) && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hunting));
            if (an == null || an.MaxLevel < 1 || hnHunter == null || DefDatabase<ThingDef>.GetNamedSilentFail(HnGun) == null || DefDatabase<PawnKindDef>.GetNamedSilentFail(HnPrey) == null)
            {
                Result("huntloop setup", false, $"needs -projectzfloors=2 or more, a colonist who can hunt, {HnGun} and {HnPrey}: top level {an?.MaxLevel}, hunter {hnHunter}");
                Finish();
                return;
            }
            hnCe = ModsConfig.IsActive("CETeam.CombatExtended");
            hnPack = AccessTools.TypeByName("IsoRimCEPackZ.Ai") != null;
            HnPatch();
            int repeat = GenCommandLine.TryGetCommandLineArg("projectzhuntrepeat", out string rs) && int.TryParse(rs, out int rn) ? Math.Max(1, rn) : 1;
            // (-projectzhuntcases=a,b: only those kinds, e.g. same for a base vs head comparison from the same start)
            string[] all = { "cross", "same", "margin", "near", "beyond" };
            string[] kinds = GenCommandLine.TryGetCommandLineArg("projectzhuntcases", out string ks) ? ks.Split(',') : all;
            if (kinds.Length == 0 || kinds.Any(k => !all.Contains(k)))
            {
                Result("huntloop setup", false, $"-projectzhuntcases={ks}: unknown case (known: {string.Join(",", all)})");
                Finish();
                return;
            }
            Type ai = AccessTools.TypeByName("IsoRimCEPackZ.Ai");
            hnPackAi = ai != null && AccessTools.Field(ai, "On")?.GetValue(null) is bool on && on;
            int n = kinds.Length * repeat;
            int w = map.Size.x;
            hnCases = new List<HuntCase>();
            for (int r = 0; r < repeat; r++)
            {
                foreach (string kind in kinds)
                {
                    int i = hnCases.Count;
                    hnCases.Add(new HuntCase
                    {
                        name = kind + (r == 0 ? "" : "_" + (r + 1)),
                        cx = w * (i + 2) / (n + 2),
                        cross = kind != "same",
                        d = kind == "margin" ? HnMarginD : kind == "near" ? HnNearD : kind == "beyond" ? HnBeyondD : HnCrossD,
                    });
                }
            }
            hnZ = an.groundZ / 2 - (HnBeyondD + HnFront - HnBack) / 2;
            foreach (Pawn p in cols)
            {
                p.workSettings?.EnableAndInitializeIfNotAlreadyInitialized();
                foreach (WorkTypeDef wt in DefDatabase<WorkTypeDef>.AllDefs)
                {
                    if (!p.WorkTypeIsDisabled(wt))
                    {
                        p.workSettings.SetPriority(wt, p == hnHunter && wt == WorkTypeDefOf.Hunting ? 1 : 0);
                    }
                }
                if (p != hnHunter)
                {
                    Draft(p, true);
                    p.jobs?.StopAll();
                    Teleport(p, new IntVec3(map.Size.x / 20 + cols.IndexOf(p), 0, hnZ - HnBack - 6));
                }
            }
            hnHunter.equipment.DestroyAllEquipment();
            hnHunter.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(HnGun)));
            map.weatherManager.TransitionTo(WeatherDefOf.Clear);
            Verb v = hnHunter.equipment.PrimaryEq.PrimaryVerb;
            Info($"huntloop: map {map.Size}, groundZ {an.groundZ}, top level {an.MaxLevel}, storey {Range3D.Storey:0.00}; CE active {hnCe}, CE pack Z part loaded {hnPack} (its AI group on {hnPackAi}); ProjectZ safety net {(hnStayRepeats == null ? "absent" : "present")}; "
                + $"ProjectZ target picking {Api.CombatPartOn(CombatPart.TargetPicking)}, range height bonus {Api.CombatPartOn(CombatPart.RangeHeightBonus)}; hunter {hnHunter} (shooting {hnHunter.skills?.GetSkill(SkillDefOf.Shooting)?.Level}), "
                + $"{HnGun} range {v.verbProps.range:0.0} (effective {v.EffectiveRange:0.0}), verb {v.GetType().Name}; hunter row {hnZ}; cases {string.Join(" ", hnCases.Select(c => c.name + "@" + c.cx))}; seed {FixtureSeedBase}");
            hnCase = 0;
            Wait(10, "hn_case");
        }

        // A case's strip cleared on every level (ground soil, upper levels open air, no roofs, no fog); for a cross case a
        // 5x5 tower (its ground roofed, a slab on floor 2) with the hunter's cell on its north edge, and stairs up to it
        // from the south.
        private static Building_Stairs HnFixture(Map map, HuntCase c)
        {
            AnnexMapComponent an = ProjectZ.Annex(map);
            foreach (IntVec3 g in CellRect.FromLimits(c.cx - HnHalfWidth, hnZ - HnBack, c.cx + HnHalfWidth, hnZ + c.d + HnFront))
            {
                for (int k = 0; k <= an.MaxLevel; k++)
                {
                    IntVec3 u = ProjectZ.CellOnFloor(g, k, map);
                    if (!u.IsValid || !u.InBounds(map))
                    {
                        continue;
                    }
                    foreach (Thing t in u.GetThingList(map).ToList())
                    {
                        if (!(t is Pawn) && t.def.destroyable)
                        {
                            t.Destroy();
                        }
                    }
                    if (k == 0)
                    {
                        TerrainDef td = g.GetTerrain(map);
                        if (td.IsWater || td.passability == Traversability.Impassable)
                        {
                            map.terrainGrid.SetTerrain(g, TerrainDefOf.Soil);
                        }
                    }
                    else
                    {
                        map.terrainGrid.SetTerrain(u, PZDefOf.PZ_OpenAir);
                    }
                    map.roofGrid.SetRoof(u, null);
                    map.fogGrid.Unfog(u);
                }
            }
            if (!c.cross)
            {
                return null;
            }
            foreach (IntVec3 g in CellRect.FromLimits(c.cx - HnTowerHalf, hnZ - 2 * HnTowerHalf, c.cx + HnTowerHalf, hnZ))
            {
                map.roofGrid.SetRoof(g, RoofDefOf.RoofConstructed);
                map.terrainGrid.SetTerrain(ProjectZ.CellOnFloor(g, 1, map), PZDefOf.PZ_UpperFloor);
            }
            Building_Stairs s = Place(PZDefOf.PZ_Stairs, ThingDefOf.WoodLog, new IntVec3(c.cx, 0, hnZ - HnStairsBack), map, Rot4.North) as Building_Stairs;
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
            return s;
        }

        private static void HnStart(Map map, HuntCase c)
        {
            FQuiet(map, false);
            Building_Stairs s = HnFixture(map, c);
            if (c.cross)
            {
                IntVec3 top = s?.TopCell ?? IntVec3.Invalid;
                TerrainDef landing = top.IsValid ? top.GetTerrain(map) : null;
                Result($"huntloop {c.name}: fixture, stairs up to the tower laid their landing", s != null && landing != null && landing != PZDefOf.PZ_OpenAir,
                    $"stairs {s?.Position}, landing {top} {landing?.defName ?? "-"}");
            }
            hnStart = c.cross ? ProjectZ.CellOnFloor(new IntVec3(c.cx, 0, hnZ), 1, map) : new IntVec3(c.cx, 0, hnZ);
            Draft(hnHunter, false);
            Teleport(hnHunter, hnStart);
            HnKeep();
            hnElk = PawnGenerator.GeneratePawn(new PawnGenerationRequest(DefDatabase<PawnKindDef>.GetNamed(HnPrey), null, forceGenerateNewPawn: true));
            GenSpawn.Spawn(hnElk, new IntVec3(c.cx, 0, hnZ + c.d), map);
            hnElkStart = hnElk.Position;
            if (hnElk.needs?.food != null)
            {
                hnElk.needs.food.CurLevel = hnElk.needs.food.MaxLevel;
            }
            // (the elk stays where it is until something happens to it: shot, it flees)
            Job wait = JobMaker.MakeJob(JobDefOf.Wait);
            wait.expiryInterval = HnMaxTicks + HnAfterShotTicks;
            hnElk.jobs.StartJob(wait, JobCondition.InterruptForced);
            map.designationManager.AddDesignation(new Designation(hnElk, DesignationDefOf.Hunt));
            hnShots = 0;
            hnFirstShotTick = -1;
            hnFirstShotFrom = hnElkAtShot = IntVec3.Invalid;
            hnFirstShotDist = -1f;
            hnHuntRange = -1f;
            hnLoops = hnMaxDepth = hnDepth = 0;
            hnMaxJumpsTick = hnMaxCastsTick = hnJumpsThisTick = hnCastsThisTick = hnCastCalls = 0;
            hnJumpTick = hnCastTick = -1;
            hnLoopNote = hnFirstLoopStack = null;
            hnPath.Clear();
            hnCastLines.Clear();
            hnErrors0 = errors;
            hnRepeats0 = HnStayRepeats();
            Verb v = hnHunter.equipment.PrimaryEq.PrimaryVerb;
            Info($"---- {c.name}: hunter {hnHunter} at {hnStart} (floor {ProjectZ.FloorOf(hnStart, map) + 1}), elk {hnElk} at {hnElk.Position}; 3D distance {Range3D.Distance(hnStart, hnElk.Position, map):0.00}; "
                + $"the hunter can hit it from where it stands {v.CanHitTargetFrom(hnStart, hnElk)}");
            hnStartTick = Find.TickManager.TicksGame;
            SeedTicks("huntloop_ticks_" + c.name);
            TickUntil(HnMaxTicks + HnAfterShotTicks, () => HnWatch(map), "hn_report", 1);
        }

        private static void HnKeep()
        {
            if (hnHunter.needs?.food != null) hnHunter.needs.food.CurLevel = hnHunter.needs.food.MaxLevel;
            if (hnHunter.needs?.rest != null) hnHunter.needs.rest.CurLevel = 1f;
            if (hnHunter.needs?.joy != null) hnHunter.needs.joy.CurLevel = 1f;
        }

        private static bool HnWatch(Map map)
        {
            HnKeep();
            int now = Find.TickManager.TicksGame;
            if (hnPath.Count == 0 || !hnPath[hnPath.Count - 1].StartsWith(hnHunter.Position.ToString()))
            {
                if (hnPath.Count < 80)
                {
                    hnPath.Add(hnHunter.Position + "@" + now);
                }
            }
            if (hnLoops > 0)
            {
                return true;
            }
            if (hnFirstShotTick < 0)
            {
                return now - hnStartTick >= HnMaxTicks;
            }
            return now - hnFirstShotTick >= HnAfterShotTicks;
        }

        private static void HnReport(Map map, HuntCase c)
        {
            int errs = errors - hnErrors0;
            int repeats = HnStayRepeats() - hnRepeats0;
            string R(float f) => f.ToString("0.00", CultureInfo.InvariantCulture);
            string elk = hnElk.Dead ? "dead" : hnElk.Downed ? "downed" : $"standing ({hnElk.health.summaryHealth.SummaryHealthPercent:0.00} health)";
            Info($"HNV {c.name}: CE {hnCe} pack {hnPack}; start {hnStart}; casts {hnCastCalls}, most in one tick {hnMaxCastsTick}; toil jumps most in one tick {hnMaxJumpsTick}, deepest nesting {hnMaxDepth}; loops cut {hnLoops}; "
                + $"shots {hnShots}, first at tick {(hnFirstShotTick < 0 ? "-" : (hnFirstShotTick - hnStartTick).ToString())} from {hnFirstShotFrom} (floor {(hnFirstShotFrom.IsValid ? ProjectZ.FloorOf(hnFirstShotFrom, map) + 1 : 0)}) "
                + $"at 3D distance {R(hnFirstShotDist)} (elk at {hnElkAtShot}), hunt range {R(hnHuntRange)}; elk {elk}; hunter at {hnHunter.Position} job {hnHunter.CurJobDef?.defName ?? "none"}; stays asked again (safety net) {repeats}; errors {errs}");
            Info($"HNP {c.name}: path {string.Join(" ", hnPath)}");
            foreach (string l in hnCastLines.Take(12))
            {
                Info(l);
            }
            if (hnCastLines.Count > 12)
            {
                Info($"HNT {c.name}: ... {hnCastLines.Count - 12} more cast searches");
            }
            if (hnLoopNote != null)
            {
                Info($"HNLOOP {c.name}: {hnLoopNote}");
                Info($"HNSTACK {c.name}: {hnFirstLoopStack}");
            }
            map.designationManager.RemoveAllDesignationsOn(hnElk);
            Draft(hnHunter, true);
            hnHunter.jobs?.StopAll();
            Result($"huntloop {c.name}: no hunt loop (the hunter's toil jumps never nested {HnLoopDepth} deep)", hnLoops == 0,
                $"loops cut {hnLoops}, deepest nesting {hnMaxDepth}, most toil jumps in one tick {hnMaxJumpsTick}, most cast searches in one tick {hnMaxCastsTick}{(hnLoopNote != null ? "; " + hnLoopNote : "")}");
            Result($"huntloop {c.name}: the hunter shot at the elk", hnShots > 0, $"shots {hnShots}; elk {elk}; hunter at {hnHunter.Position}");
            if (hnCe)
            {
                Result($"huntloop {c.name}: CE: the first shot from within CE's hunt range", hnFirstShotTick >= 0 && hnHuntRange > 0f && hnFirstShotDist <= hnHuntRange,
                    $"from {hnFirstShotFrom} at 3D distance {R(hnFirstShotDist)}, CE's hunt range {R(hnHuntRange)}; start {hnStart}");
            }
            else
            {
                // vanilla's hunt range by the weapon rule (Range3D.Reach: plus the height bonus shooting down while it is on)
                float reachStart = hnHuntRange < 0f ? -1f : Range3D.Reach(hnHuntRange, ProjectZ.FloorOf(hnStart, map), ProjectZ.FloorOf(hnElkStart, map));
                float dStart = Range3D.Distance(hnStart, hnElkStart, map);
                string why = $"start {hnStart} at 3D distance {R(dStart)}, vanilla's hunt range {R(hnHuntRange)} ({R(reachStart)} by the weapon rule from there); first shot from {hnFirstShotFrom} at 3D distance {R(hnFirstShotDist)}";
                if (dStart <= reachStart)
                {
                    Result($"huntloop {c.name}: in vanilla's hunt range by the weapon rule already: the first shot from where it stood", hnFirstShotTick >= 0 && hnFirstShotFrom == hnStart, why);
                }
                else
                {
                    float reachShot = hnFirstShotTick < 0 ? -1f : Range3D.Reach(hnHuntRange, ProjectZ.FloorOf(hnFirstShotFrom, map), ProjectZ.FloorOf(hnElkAtShot, map));
                    Result($"huntloop {c.name}: beyond vanilla's hunt range by the weapon rule: the first shot from within it, after walking (as on one floor)",
                        hnFirstShotTick >= 0 && hnFirstShotFrom != hnStart && hnFirstShotDist <= reachShot, why + $" (hunt range by the weapon rule there {R(reachShot)})");
                }
            }
            if (hnCe && hnPack && !hnPackAi && c.cross && c.d < HnCrossD)
            {
                Result($"huntloop {c.name}: CE's hunt without the pack's 3D scope: ProjectZ's safety net answered a stay asked again", repeats > 0, $"stays asked again {repeats}; safety net {(hnStayRepeats == null ? "absent" : "present")}");
            }
            Result($"huntloop {c.name}: no error logged", errs == 0, $"{errs} errors");
        }

        // ---- probes (test only, this mode)

        private static void HnPatch()
        {
            if (hnPatched)
            {
                return;
            }
            hnPatched = true;
            Harmony h = new Harmony("Peren.IsoRimProjectZ.test.huntloop");
            h.Patch(AccessTools.Method(typeof(JobDriver), nameof(JobDriver.JumpToToil)),
                prefix: new HarmonyMethod(typeof(TestRunner), nameof(HnJump_Prefix)), finalizer: new HarmonyMethod(typeof(TestRunner), nameof(HnJump_Finalizer)));
            h.Patch(AccessTools.Method(typeof(Verb), "TryCastNextBurstShot"), prefix: new HarmonyMethod(typeof(TestRunner), nameof(HnShot_Prefix)));
            // the whole search: first in and last out of every mod's patches
            h.Patch(AccessTools.Method(typeof(CastPositionFinder), nameof(CastPositionFinder.TryFindCastPosition)),
                prefix: new HarmonyMethod(typeof(TestRunner), nameof(HnCast_Prefix)) { priority = 10000 },
                postfix: new HarmonyMethod(typeof(TestRunner), nameof(HnCast_Postfix)) { priority = -10000 },
                finalizer: new HarmonyMethod(typeof(TestRunner), nameof(HnCast_Finalizer)));
            h.Patch(AccessTools.Method(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.HasJobOnThing)),
                prefix: new HarmonyMethod(typeof(TestRunner), nameof(HnWg_Prefix)), finalizer: new HarmonyMethod(typeof(TestRunner), nameof(HnWg_Finalizer)));
            // the parts (looked up by name: ProjectZ's internals and CE's methods)
            Type cepf = AccessTools.TypeByName("ProjectZ.Combat.CastPositionFinder_Patch");
            Type ce = AccessTools.TypeByName("CombatExtended.Verb_LaunchProjectileCE"), ceShoot = AccessTools.TypeByName("CombatExtended.Verb_ShootCE");
            var parts = new List<(string, MethodBase)>
            {
                ("pzprefix", cepf == null ? null : AccessTools.Method(cepf, "Prefix")),
                ("spot", AccessTools.Method("ProjectZ.Combat.CastSpots:Spot")),         // (the fix's: staying or the own-floor search)
                ("ownfloor", AccessTools.Method("ProjectZ.Combat.CastSpots:OwnFloor")),
                ("ownsearch", AccessTools.Method("ProjectZ.Combat.CastSpots:Find")),     // (the own-floor search itself, both builds)
                ("evalcell", AccessTools.Method(typeof(CastPositionFinder), "EvaluateCell")),
                ("reach", AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReach), new[] { typeof(IntVec3), typeof(LocalTargetInfo), typeof(PathEndMode), typeof(TraverseParms) })),
                ("canhit", AccessTools.Method(typeof(Verb), nameof(Verb.CanHitTargetFrom), new[] { typeof(IntVec3), typeof(LocalTargetInfo) })),
            };
            if (ce != null)
            {
                foreach (MethodInfo m in ce.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(m => m.Name == "CanHitTargetFrom"))
                {
                    parts.Add(("canhit", m));
                }
                if (ceShoot != null)
                {
                    foreach (MethodInfo m in ceShoot.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(m => m.Name == "CanHitTargetFrom"))
                    {
                        parts.Add(("canhit", m));
                    }
                }
                foreach (MethodInfo m in ce.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(m => m.Name == "TryFindCEShootLineFromTo"))
                {
                    parts.Add(("cesight", m));
                }
            }
            foreach ((string name, MethodBase m) in parts)
            {
                if (m == null)
                {
                    Info($"huntloop timers: no method for {name}");
                    continue;
                }
                HnTimer t = hnTimerList.FirstOrDefault(x => x.name == name);
                if (t == null)
                {
                    t = new HnTimer { name = name };
                    hnTimerList.Add(t);
                }
                hnTimers[m] = t;
                h.Patch(m, prefix: new HarmonyMethod(typeof(TestRunner), nameof(HnT_Prefix)) { priority = 10000 }, postfix: new HarmonyMethod(typeof(TestRunner), nameof(HnT_Postfix)) { priority = -10000 });
            }
            Info($"huntloop timers: {string.Join(", ", hnTimers.Select(kv => kv.Value.name + "=" + kv.Key.DeclaringType?.Name + "." + kv.Key.Name))}");
        }

        // (JobDriver.JumpToToil) the hunter's toil jumps: per tick, and nested (the loop). Past HnLoopDepth: the stack
        // recorded, the job cut (it can't overflow the stack), the case ends.
        public static bool HnJump_Prefix(JobDriver __instance, out bool __state)
        {
            __state = false;
            if (hnHunter == null || __instance.pawn != hnHunter)
            {
                return true;
            }
            int now = Find.TickManager.TicksGame;
            if (now != hnJumpTick)
            {
                hnJumpTick = now;
                hnJumpsThisTick = 0;
            }
            hnJumpsThisTick++;
            hnMaxJumpsTick = Mathf.Max(hnMaxJumpsTick, hnJumpsThisTick);
            if (hnDepth >= HnLoopDepth)
            {
                if (hnLoops++ == 0)
                {
                    StackTrace st = new StackTrace(1, false);
                    hnLoopNote = $"tick {now}: toil jumps nested {hnDepth} deep in one call ({st.FrameCount} stack frames), {hnJumpsThisTick} jumps and {hnCastsThisTick} cast searches this tick; job {__instance.job?.def?.defName} driver {__instance.GetType().FullName}, toil {__instance.CurToilString}; hunter at {hnHunter.Position}, the last cast search answered {hnLastDest}";
                    hnFirstLoopStack = string.Join(" < ", st.GetFrames().Take(24).Select(f => f.GetMethod() == null ? "?" : f.GetMethod().DeclaringType?.Name + "." + f.GetMethod().Name));
                }
                __instance.EndJobWith(JobCondition.Incompletable);
                return false;
            }
            hnDepth++;
            hnMaxDepth = Mathf.Max(hnMaxDepth, hnDepth);
            __state = true;
            return true;
        }

        public static Exception HnJump_Finalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                hnDepth--;
            }
            return __exception;
        }

        // (Verb.TryCastNextBurstShot) the hunter's shots at the elk
        public static void HnShot_Prefix(Verb __instance)
        {
            if (hnHunter == null || __instance.caster != hnHunter || __instance.CurrentTarget.Thing != hnElk || hnElk == null)
            {
                return;
            }
            hnShots++;
            if (hnFirstShotTick < 0)
            {
                hnFirstShotTick = Find.TickManager.TicksGame;
                hnFirstShotFrom = hnHunter.Position;
                hnElkAtShot = hnElk.Position;
                hnFirstShotDist = Range3D.Distance(hnFirstShotFrom, hnElkAtShot, hnHunter.Map);
                hnHuntRange = HnHuntRange();
            }
        }

        // The hunt's range from the target, asked from its owner: CE's JobDriver_Hunt.GetOptimalHuntRange, or vanilla's
        // hunt (Toils_Combat.GotoCastPosition with JobDriver_Hunt.MaxRangeFactor of the verb's range).
        private static float HnHuntRange()
        {
            MethodInfo ce = AccessTools.Method("CombatExtended.JobDriver_Hunt:GetOptimalHuntRange");
            if (ce != null && hnHunter.CurJobDef == JobDefOf.Hunt)
            {
                return (float)ce.Invoke(null, new object[] { hnHunter, hnElk });
            }
            Verb v = hnHunter.CurJob?.verbToUse ?? hnHunter.equipment.PrimaryEq.PrimaryVerb;
            return v.verbProps.range * JobDriver_Hunt.MaxRangeFactor;
        }

        private static IntVec3 hnLastDest = IntVec3.Invalid;

        // ProjectZ's safety net counter (looked up: absent in builds before it)
        private static readonly FieldInfo hnStayRepeats = AccessTools.Field(AccessTools.TypeByName("ProjectZ.Combat.CastPositionFinder_Patch"), "StayRepeats");
        private static bool hnPackAi;
        private static int hnRepeats0;

        private static int HnStayRepeats() => hnStayRepeats == null ? 0 : (int)hnStayRepeats.GetValue(null);

        public static void HnWg_Prefix() => hnInWorkGiver = true;

        public static Exception HnWg_Finalizer(Exception __exception)
        {
            hnInWorkGiver = false;
            return __exception;
        }

        public static void HnCast_Prefix(CastPositionRequest newReq, out bool __state)
        {
            __state = hnHunter != null && newReq.caster == hnHunter && hnInCast == 0 && hnCases != null && hnCase < hnCases.Count;
            if (!__state)
            {
                return;
            }
            int now = Find.TickManager.TicksGame;
            if (now != hnCastTick)
            {
                hnCastTick = now;
                hnCastsThisTick = 0;
            }
            hnCastsThisTick++;
            hnMaxCastsTick = Mathf.Max(hnMaxCastsTick, hnCastsThisTick);
            hnCastCalls++;
            foreach (HnTimer t in hnTimerList)
            {
                t.n = 0;
                t.ticks = 0;
                t.depth = 0;
            }
            hnInCast = 1;
            hnCastStart = Stopwatch.GetTimestamp();
        }

        public static void HnCast_Postfix(CastPositionRequest newReq, IntVec3 dest, bool __result, bool __state)
        {
            if (!__state)
            {
                return;
            }
            long el = Stopwatch.GetTimestamp() - hnCastStart;
            hnInCast = 0;
            hnLastDest = __result ? dest : IntVec3.Invalid;
            if (hnCastLines.Count < 200 && hnCastsThisTick <= 3)
            {
                Map map = newReq.caster.Map;
                string Ms(long t) => (t * 1000.0 / Stopwatch.Frequency).ToString("0.000", CultureInfo.InvariantCulture);
                hnCastLines.Add($"HNT {hnCases[hnCase].name} #{hnCastCalls} tick {Find.TickManager.TicksGame - hnStartTick} {(hnInWorkGiver ? "workgiver" : "job")}: {Ms(el)} ms; maxRangeFromTarget {newReq.maxRangeFromTarget:0.00}; "
                    + $"answer {__result} {(__result ? dest.ToString() + (dest == newReq.caster.Position ? " (stay)" : "") + $" floor {ProjectZ.FloorOf(dest, map) + 1}, 3D {Range3D.Distance(dest, newReq.target.Position, map):0.00}" : "")}; "
                    + string.Join(", ", hnTimerList.Select(t => $"{t.name} {t.n}x {Ms(t.ticks)}")));
            }
        }

        // (a throw inside the search: the counting goes on for the next one)
        public static Exception HnCast_Finalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                hnInCast = 0;
            }
            return __exception;
        }

        public static void HnT_Prefix(MethodBase __originalMethod, out long __state)
        {
            __state = -1;
            if (hnInCast == 0 || !hnTimers.TryGetValue(__originalMethod, out HnTimer t))
            {
                return;
            }
            __state = t.depth++ == 0 ? Stopwatch.GetTimestamp() : -2;
        }

        public static void HnT_Postfix(MethodBase __originalMethod, long __state)
        {
            if (__state == -1 || !hnTimers.TryGetValue(__originalMethod, out HnTimer t))
            {
                return;
            }
            t.depth--;
            if (__state >= 0)
            {
                t.n++;
                t.ticks += Stopwatch.GetTimestamp() - __state;
            }
        }
    }
}
