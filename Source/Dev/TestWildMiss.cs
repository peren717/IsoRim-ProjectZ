using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace ProjectZ.Dev
{
    // Mode wildmiss (run with -projectzfloors=3 -projectzseed=7; -projectzfloors=1: the ground case only): where a shot that
    // goes wild lands (vanilla ShootLine.ChangeDestToMissWild under ShootLine_MissWild_Patch). A cleared field (SouthField)
    // with a walled 7x7 house at its south end, a floor-2 slab over the house. A drafted colonist (shooting skill fixed)
    // fires a real AttackStatic order with an assault rifle at a ground cell north of the house, on seeded ticks, until
    // WmMisses shots have gone wild. Every wild miss of the shooter (the game's shoot line after the method: real source,
    // destination) and every impact of its projectiles are recorded by test patches; for a same-floor miss the test also
    // runs the game's own method unpatched (a Harmony reverse patch of the original) on the same line from the same random
    // state. Each case has its own fixture (the field cleared and the house rebuilt, the other colonists parked).
    //   ground (same floor; run first): the shooter on the ground just north of the house; a 4-cell wall east of the aimed
    //       line 2 rows short of the aimed cell, so misses behind it are clipped by the game's sight walk;
    //       WG1 the shooter went wild WmMisses times;
    //       WG2 every miss lands exactly where the unpatched game method sends it (same line, same random state).
    //   up (between floors): the shooter upstairs over the middle of the house (the house's walls 3 cells from the column
    //       under it on every side: the game's flat sight from there stops at them);
    //       WU1 the shooter went wild WmMisses times;
    //       WU2 every wild miss lands on the ground near the aimed cell (nearer it than the shooter's column), not in or
    //           next to the house;
    //       WU3 the house takes nothing: its walls undamaged, the slab intact (no slab damaged or broken), no impact in or
    //           next to the house on any floor.
    //   near (between floors, a wall close to the shooter): the shooter upstairs at the slab's north edge, the aimed ground
    //       cell 4 rows north of it, just outside the south wall of a roofed 11x6 shed 5 rows out (inside the game's no-
    //       intercept distance of a flight, so only the clip can stop a miss there); a minigun and shooting skill 0 (wide
    //       misses); for each miss the game's own scatter (its unpatched method from the same random state, from the source
    //       ProjectZ gives it, without the clip) is recorded too;
    //       WN1 the shooter went wild WmMisses times;
    //       WN2 every miss the scatter put inside the shed stops at the shed's wall (at least one), as the game's clip
    //           stops one on its own floor; none lands inside;
    //       WN3 no impact inside the shed.
    public static partial class TestRunner
    {
        private sealed class WmCase
        {
            public string name;
            public string tag;      // the checks' prefix
            public bool floors;     // needs floors (skipped without)
            public int skill;       // the shooter's shooting skill (a fixed share of wild misses)
            public string gun;
        }

        private static readonly WmCase[] wmCases =
        {
            new WmCase { name = "ground", tag = "WG", floors = false, skill = 4, gun = "Gun_AssaultRifle" },
            new WmCase { name = "up", tag = "WU", floors = true, skill = 4, gun = "Gun_AssaultRifle" },
            new WmCase { name = "near", tag = "WN", floors = true, skill = 0, gun = "Gun_Minigun" },
        };

        private const int WmFieldW = 15, WmFieldH = 40;
        private const int WmHouse = 7;             // the house's side (walls included)
        private const int WmHouseRows = 2;         // the house's south wall: rows north of the field's south edge
        private const int WmAimRows = 20;          // ground, up: the aimed cell, rows north of the house's north wall
        private const int WmSideWallBack = 2;      // ground: the side wall's row, rows short of the aimed cell
        private const int WmSideWallLength = 4;    // ground: its cells, east of the aimed line from the next column on
        private const int WmNearAimRows = 4;       // near: the aimed cell, rows north of the house's north wall
        private const int WmShedHalfWidth = 5, WmShedRows = 6;   // near: the shed (walls included), its south wall one row past the aim
        private const int WmMisses = 8;            // wild misses wanted per case
        private const int WmFireTicksMax = 6000;   // the most a case fires for
        private const int WmSettleTicks = 120;     // after the order ends: shots still in the air come down

        private static Harmony wmHarmony;
        private static Pawn wmShooter;
        private static CellRect wmField, wmHouseRect, wmShed;
        private static IntVec3 wmAim, wmFrom;
        private static int wmCase, wmFireTicks, wmWallHp, wmSlabDamaged, wmSlabBroken;
        private static bool wmFiring;
        private static readonly List<(IntVec3 source, IntVec3 dest)> wmMisses = new List<(IntVec3, IntVec3)>();
        private static readonly List<(IntVec3 dest, IntVec3 game)> wmParity = new List<(IntVec3, IntVec3)>();
        private static readonly List<(IntVec3 dest, IntVec3 scatter)> wmScatter = new List<(IntVec3, IntVec3)>();
        private static readonly List<(IntVec3 at, string hit)> wmImpacts = new List<(IntVec3, string)>();
        private static readonly List<Thing> wmWalls = new List<Thing>();
        private static readonly List<Thing> wmSideWall = new List<Thing>();

        // The line, random state and arguments a wild miss of the shooter started with (WmMissPrefix).
        private static bool wmPreSet;
        private static ShootLine wmPreLine;
        private static ulong wmPreRand;
        private static float wmPreAim;
        private static bool wmPreFly;
        private static Func<ulong> wmRandGet;
        private static Action<ulong> wmRandSet;

        private static bool WmFloors(Map map) => ProjectZ.Annex(map) != null;

        private static bool StepWildMiss(Map map)
        {
            switch (stage)
            {
                case "wm_setup":
                {
                    FQuiet(map, true);
                    wmShooter = Colonists(map).Where(p => !p.WorkTagIsDisabled(WorkTags.Violent)).OrderBy(p => p.thingIDNumber).FirstOrDefault();
                    if (wmShooter == null)
                    {
                        Result("wildmiss setup", false, "no colonist able to shoot");
                        Finish();
                        return true;
                    }
                    var miss = AccessTools.Method(typeof(ShootLine), nameof(ShootLine.ChangeDestToMissWild));
                    wmRandGet = AccessTools.MethodDelegate<Func<ulong>>(AccessTools.PropertyGetter(typeof(Rand), "StateCompressed"));
                    wmRandSet = AccessTools.MethodDelegate<Action<ulong>>(AccessTools.PropertySetter(typeof(Rand), "StateCompressed"));
                    Harmony.ReversePatch(miss, new HarmonyMethod(typeof(TestRunner), nameof(WmGameMissWild)) { reversePatchType = HarmonyReversePatchType.Original });
                    wmHarmony = wmHarmony ?? new Harmony("Peren.IsoRimProjectZ.test.wildmiss");
                    wmHarmony.Patch(miss, prefix: new HarmonyMethod(typeof(TestRunner), nameof(WmMissPrefix)) { priority = Priority.First },
                        postfix: new HarmonyMethod(typeof(TestRunner), nameof(WmMissPostfix)) { priority = Priority.Last });
                    wmHarmony.Patch(AccessTools.Method(typeof(Projectile), "Impact"), prefix: new HarmonyMethod(typeof(TestRunner), nameof(WmImpactPrefix)));
                    wmCase = 0;
                    string hashes = CopyWatches.Hashes();
                    Info($"wildmiss: shooter {wmShooter}, floors {WmFloors(map)}; copy watches registered {CopyWatches.Registered}/{CopyWatches.Count}: {hashes}");
                    string entry = hashes.Split(new[] { "; " }, StringSplitOptions.None).FirstOrDefault(h => h.StartsWith("ShootLine.ChangeDestToMissWild "));
                    Result("W0 the game's wild-miss clip that ProjectZ copies (its leaning room) is watched with its registered hash",
                        entry != null && !entry.Contains("(registered") && !entry.Contains("(not found)"), entry ?? "no entry: " + hashes);
                    stage = "wm_case";
                    return true;
                }
                case "wm_case":
                    while (wmCase < wmCases.Length && wmCases[wmCase].floors && !WmFloors(map))
                    {
                        wmCase++;   // (no floors: the ground case only)
                    }
                    if (wmCase >= wmCases.Length)
                    {
                        wmHarmony?.UnpatchAll(wmHarmony.Id);
                        Finish();
                        return true;
                    }
                    WmFixture(map, wmCases[wmCase]);
                    return true;
                case "wm_fire":
                {
                    WmCase c = wmCases[wmCase];
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;   // (only the seeded ticks below run)
                    Rand.PushState(FixtureSeed("wm_order_" + c.name));
                    Job j = JobMaker.MakeJob(JobDefOf.AttackStatic, new LocalTargetInfo(wmAim));
                    j.playerForced = true;
                    bool ok = wmShooter.jobs.TryTakeOrderedJob(j, JobTag.DraftedOrder);
                    Rand.PopState();
                    Info($"wildmiss {c.name}: {wmShooter} at {wmShooter.Position} (floor {ProjectZ.FloorOf(wmShooter.Position, map) + 1}) with {c.gun} -> {wmAim} (floor {ProjectZ.FloorOf(wmAim, map) + 1}): order {ok}");
                    wmFiring = true;
                    SeedTicks("wm_fire_" + c.name);
                    TickUntil(WmFireTicksMax, () => wmMisses.Count >= WmMisses, "wm_settle", 1);
                    return true;
                }
                case "wm_settle":
                    tickWatch = null;
                    wmFireTicks = ticksTotal - ticksLeft;
                    wmShooter.jobs.StopAll();
                    SeedTicks("wm_settle_" + wmCases[wmCase].name);
                    StartTicks(WmSettleTicks, "wm_check");
                    return true;
                case "wm_check":
                    wmFiring = false;
                    WmCheck(map, wmCases[wmCase]);
                    wmCase++;
                    stage = "wm_case";
                    return true;
            }
            return false;
        }

        // The case's own fixture: every colonist parked, the field cleared, the house (and its slab) built anew, the case's
        // extra walls, the shooter placed with the gun and skill; the setup's random picks under the case's fixed state.
        private static void WmFixture(Map map, WmCase c)
        {
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Rand.PushState(FixtureSeed("wm_setup_" + c.name));
            try
            {
                List<Pawn> cols = Colonists(map);
                for (int i = 0; i < cols.Count; i++)
                {
                    Teleport(cols[i], R2ParkCell(map, i));
                    Draft(cols[i], true);
                    cols[i].drafter.FireAtWill = false;
                }
                // (the last case's slab goes before the house under it, else it collapses onto the new one)
                WmClearAbove(map, wmField);
                wmField = SouthField(map, WmFieldW, WmFieldH, out _);
                if (wmField.Area == 0)
                {
                    Result("wildmiss field", false, "no field without indestructible things");
                    Finish();
                    return;
                }
                WmClearAbove(map, wmField);
                map.roofCollapseBuffer.Clear();   // (the last house's roof, left without walls: never falls on the new one)
                int cx = wmField.CenterCell.x;
                wmHouseRect = new CellRect(cx - WmHouse / 2, wmField.minZ + WmHouseRows, WmHouse, WmHouse);
                wmWalls.Clear();
                wmSideWall.Clear();
                wmShed = CellRect.Empty;
                foreach (IntVec3 g in wmHouseRect.EdgeCells)
                {
                    wmWalls.Add(Place(ThingDefOf.Wall, ThingDefOf.WoodLog, g, map));
                }
                if (WmFloors(map))
                {
                    foreach (IntVec3 g in wmHouseRect)
                    {
                        map.roofGrid.SetRoof(g, RoofDefOf.RoofConstructed);
                        map.terrainGrid.SetTerrain(ProjectZ.CellOnFloor(g, 1, map), PZDefOf.PZ_UpperFloor);
                    }
                }
                switch (c.name)
                {
                    case "ground":
                        wmAim = new IntVec3(cx, 0, wmHouseRect.maxZ + WmAimRows);
                        wmFrom = new IntVec3(cx, 0, wmHouseRect.maxZ + 2);
                        for (int i = 1; i <= WmSideWallLength; i++)
                        {
                            wmSideWall.Add(Place(ThingDefOf.Wall, ThingDefOf.WoodLog, new IntVec3(cx + i, 0, wmAim.z - WmSideWallBack), map));
                        }
                        break;
                    case "up":
                        wmAim = new IntVec3(cx, 0, wmHouseRect.maxZ + WmAimRows);
                        wmFrom = ProjectZ.CellOnFloor(wmHouseRect.CenterCell, 1, map);
                        break;
                    default:   // near
                        wmAim = new IntVec3(cx, 0, wmHouseRect.maxZ + WmNearAimRows);
                        wmFrom = ProjectZ.CellOnFloor(new IntVec3(cx, 0, wmHouseRect.maxZ), 1, map);
                        wmShed = new CellRect(cx - WmShedHalfWidth, wmAim.z + 1, 2 * WmShedHalfWidth + 1, WmShedRows);
                        foreach (IntVec3 g in wmShed.EdgeCells)
                        {
                            wmSideWall.Add(Place(ThingDefOf.Wall, ThingDefOf.WoodLog, g, map));
                        }
                        foreach (IntVec3 g in wmShed)
                        {
                            map.roofGrid.SetRoof(g, RoofDefOf.RoofConstructed);
                        }
                        break;
                }
                map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
                Teleport(wmShooter, wmFrom);
                wmShooter.equipment.DestroyAllEquipment();
                wmShooter.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(c.gun)));
                SkillRecord sk = wmShooter.skills?.GetSkill(SkillDefOf.Shooting);
                if (sk != null)
                {
                    sk.Level = c.skill;
                }
                Draft(wmShooter, true);
                wmShooter.drafter.FireAtWill = false;
                HealthUtility.HealNonPermanentInjuriesAndRestoreLegs(wmShooter);
                wmWallHp = wmWalls.Sum(w => w.HitPoints);
                wmSlabDamaged = SlabDamage.Damaged;
                wmSlabBroken = SlabDamage.Broken;
                wmMisses.Clear();
                wmParity.Clear();
                wmScatter.Clear();
                wmImpacts.Clear();
                wmPreSet = false;
                Info($"wildmiss {c.name}: field {wmField}, house {wmHouseRect}{(WmFloors(map) ? " with a slab on floor 2" : "")}, shooter at {wmFrom} (floor {ProjectZ.FloorOf(wmFrom, map) + 1}, skill {c.skill}), aimed cell {wmAim}; walls' hit points {wmWallHp}; extra walls {string.Join(" ", wmSideWall.Select(w => w.Position))}{(wmShed.Area > 0 ? $"; roofed shed {wmShed}" : "")}");
            }
            finally
            {
                Rand.PopState();
            }
            Wait(10, "wm_fire");
        }

        // The floor above a field (and its rim): open air, nothing on it. Nothing without floors or an empty field.
        private static void WmClearAbove(Map map, CellRect field)
        {
            if (field.Area == 0 || !WmFloors(map))
            {
                return;
            }
            foreach (IntVec3 g in field.ExpandedBy(1))
            {
                IntVec3 u = ProjectZ.CellOnFloor(g, 1, map);
                if (!u.IsValid || !u.InBounds(map))
                {
                    continue;
                }
                foreach (Thing t in u.GetThingList(map).ToList())
                {
                    if (!(t is Pawn) && !t.Destroyed)
                    {
                        t.Destroy();
                    }
                }
                map.terrainGrid.SetTerrain(u, PZDefOf.PZ_OpenAir);
            }
        }

        // The game's own ShootLine.ChangeDestToMissWild, unpatched (a Harmony reverse patch of the original, made at setup).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WmGameMissWild(ref ShootLine line, float aimOnChance, bool flyOverhead, Map map)
        {
            throw new NotImplementedException("reverse patch stub");
        }

        private static bool WmShooterLine(ShootLine l) => wmFiring && wmShooter != null && l.Source.AdjacentTo8WayOrInside(wmShooter.Position);

        // Before every patch: the shooter's line, the random state and the arguments the method starts with.
        public static void WmMissPrefix(ref ShootLine __instance, float aimOnChance, bool flyOverhead)
        {
            wmPreSet = WmShooterLine(__instance);
            if (wmPreSet)
            {
                wmPreLine = __instance;
                wmPreRand = wmRandGet();
                wmPreAim = aimOnChance;
                wmPreFly = flyOverhead;
            }
        }

        // After every patch: the shoot line after the wild miss (ProjectZ's postfix ran: the real source again), the
        // shooter's only (its cell or a cell it leans out to). The game's own method is run again from the same start (the
        // random state put back after): a same-floor line as it came; a line between floors from the source ProjectZ
        // gives it (Heights.OnFloorOf) with no clip (flyOverhead), its bare scatter.
        public static void WmMissPostfix(ref ShootLine __instance, Map map)
        {
            if (!WmShooterLine(__instance))
            {
                return;
            }
            wmMisses.Add((__instance.Source, __instance.Dest));
            if (wmPreSet && map != null)
            {
                bool cross = global::ProjectZ.Combat.Heights.CrossFloor(wmPreLine.Source, wmPreLine.Dest, map);
                ulong now = wmRandGet();
                ShootLine game = cross ? new ShootLine(global::ProjectZ.Combat.Heights.OnFloorOf(wmPreLine.Source, wmPreLine.Dest, map), wmPreLine.Dest) : wmPreLine;
                try
                {
                    wmRandSet(wmPreRand);
                    WmGameMissWild(ref game, wmPreAim, cross || wmPreFly, map);
                }
                finally
                {
                    wmRandSet(now);
                }
                (cross ? wmScatter : wmParity).Add((__instance.Dest, game.Dest));
            }
            wmPreSet = false;
        }

        public static void WmImpactPrefix(Projectile __instance, Thing hitThing)
        {
            if (wmFiring && wmShooter != null && __instance.Launcher == wmShooter)
            {
                wmImpacts.Add((__instance.Position, hitThing == null ? "ground" : hitThing.def.defName));
            }
        }

        private static string WmCell(IntVec3 c, Map map) => $"{c} (floor {ProjectZ.FloorOf(c, map) + 1})";

        private static void WmCheck(Map map, WmCase c)
        {
            string misses = string.Join("; ", wmMisses.Select(m => $"{m.source}->{m.dest}"));
            string impacts = string.Join("; ", wmImpacts.Select(m => $"{WmCell(m.at, map)} {m.hit}"));
            Info($"wildmiss {c.name}: wild misses (source->destination) {misses}");
            Info($"wildmiss {c.name}: impacts {impacts}");
            Result($"{c.tag}1 {c.name}: the shooter went wild {WmMisses} times", wmMisses.Count >= WmMisses, $"{wmMisses.Count} wild misses, {wmImpacts.Count} impacts within {wmFireTicks} ticks of the order");
            HashSet<IntVec3> extra = new HashSet<IntVec3>(wmSideWall.Select(w => w.Position));
            switch (c.name)
            {
                case "ground":
                {
                    List<string> diff = wmParity.Where(p => p.dest != p.game).Select(p => $"{p.dest} (the game's {p.game})").ToList();
                    int clipped = wmParity.Count(p => extra.Contains(p.dest));
                    Result("WG2 ground: every same-floor wild miss lands exactly where the game's own method sends it (unpatched, same line and random state)",
                        wmParity.Count == wmMisses.Count && wmMisses.Count > 0 && diff.Count == 0,
                        $"{wmParity.Count - diff.Count}/{wmMisses.Count} the same ({clipped} stopped at the side wall by the game's sight walk); different: {(diff.Count == 0 ? "none" : string.Join("; ", diff.Take(8)))}");
                    return;
                }
                case "up":
                {
                    CellRect near = wmHouseRect.ExpandedBy(1);
                    IntVec3 fromG = ProjectZ.GroundCellOf(wmFrom, map);
                    List<string> bad = new List<string>();
                    foreach ((IntVec3 s, IntVec3 d) in wmMisses)
                    {
                        IntVec3 g = ProjectZ.GroundCellOf(d, map);
                        bool ok = ProjectZ.FloorOf(d, map) == 0 && !near.Contains(g) && g.DistanceTo(wmAim) < g.DistanceTo(fromG);
                        if (!ok)
                        {
                            bad.Add($"{WmCell(d, map)}: {g.DistanceTo(wmAim):0.0} from the aimed cell, {g.DistanceTo(fromG):0.0} from the shooter's column");
                        }
                    }
                    Result("WU2 up: every wild miss from the floor above lands on the ground near the aimed cell, not in or next to the house under the shooter",
                        wmMisses.Count > 0 && bad.Count == 0, $"{wmMisses.Count - bad.Count}/{wmMisses.Count} ok; wrong: {(bad.Count == 0 ? "none" : string.Join("; ", bad.Take(8)))}");
                    int hp = wmWalls.Sum(w => w.Destroyed ? 0 : w.HitPoints);
                    List<string> nearHits = wmImpacts.Where(m => near.Contains(ProjectZ.GroundCellOf(m.at, map))).Select(m => $"{WmCell(m.at, map)} {m.hit}").ToList();
                    int slabs = wmHouseRect.Cells.Count(g => SlabDamage.SlabAt(ProjectZ.CellOnFloor(g, 1, map), map) != null);
                    Result("WU3 up: the shooter's own house takes nothing (walls undamaged, slab intact, no impact in or next to it)",
                        hp == wmWallHp && slabs == wmHouseRect.Area && SlabDamage.Damaged == wmSlabDamaged && SlabDamage.Broken == wmSlabBroken && nearHits.Count == 0,
                        $"walls' hit points {wmWallHp} -> {hp}; slab cells {slabs}/{wmHouseRect.Area}, slabs damaged {SlabDamage.Damaged - wmSlabDamaged}, broken {SlabDamage.Broken - wmSlabBroken}; impacts at the house {(nearHits.Count == 0 ? "none" : string.Join("; ", nearHits.Take(8)))}");
                    return;
                }
                default:   // near
                {
                    CellRect inside = wmShed.ContractedBy(1);
                    var behind = wmScatter.Where(m => inside.Contains(ProjectZ.GroundCellOf(m.scatter, map))).ToList();
                    List<string> wrong = behind.Where(m => !extra.Contains(m.dest)).Select(m => $"{WmCell(m.dest, map)} (scatter {m.scatter})").ToList();
                    List<string> into = wmMisses.Where(m => inside.Contains(ProjectZ.GroundCellOf(m.dest, map))).Select(m => WmCell(m.dest, map)).ToList();
                    Result("WN2 near: every wild miss the game's scatter put inside the roofed shed stops at the shed's wall (at least one); none lands inside",
                        wmScatter.Count == wmMisses.Count && behind.Count > 0 && wrong.Count == 0 && into.Count == 0,
                        $"scattered inside {behind.Count}/{wmMisses.Count}, stopped at the wall {behind.Count - wrong.Count}; not stopped: {(wrong.Count == 0 ? "none" : string.Join("; ", wrong.Take(8)))}; inside: {(into.Count == 0 ? "none" : string.Join("; ", into.Take(8)))}; scatter->destination {string.Join("; ", wmScatter.Select(m => $"{m.scatter}->{m.dest}"))}");
                    List<string> hits = wmImpacts.Where(m => inside.Contains(ProjectZ.GroundCellOf(m.at, map))).Select(m => $"{WmCell(m.at, map)} {m.hit}").ToList();
                    Result("WN3 near: no shot comes down inside the shed", hits.Count == 0, $"impacts inside: {(hits.Count == 0 ? "none" : string.Join("; ", hits.Take(8)))}");
                    return;
                }
            }
        }
    }
}
