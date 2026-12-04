using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ProjectZ.Patches;
using RimWorld;
using Verse;

namespace ProjectZ.Dev
{
    // Mode animalarea (the wild animals a map wants, GroundFinders_Patch on WildAnimalSpawner.DesiredTotalAnimalWeight).
    // Run once per floor count with the same seed and map: -projectzfloors=1 (no floors), 2 and 4, -projectzseed=7. The
    // map as generated (GenStep_Animals filled its ecosystem), then the game's own WildAnimalSpawner on real seeded ticks
    // for AwDays days, the storyteller and random mental states off so only the spawner brings animals, the colonists taken
    // off the map after the first reading (no fights with predators). Read once after
    // generation and at the end of every day, from the game's own getters (WildAnimalSpawner's DesiredAnimalDensity,
    // DesiredTotalAnimalWeight, CurrentTotalAnimalWeight, AnimalEcosystemFull): nothing of the spawner is called to act.
    // The file names ProjectZ's swap only by strings (the class WildAnimalArea_Patch, its field "Swaps", "AreaCalls"; looked
    // up), so the same file builds into the build before the fix (base vs head on one harness).
    //   AW1 the desired weight is the game's own density over the GROUND's area (head: every run; base: only without floors)
    //   AW2 AnimalEcosystemFull agrees with current >= desired at every reading (no caller kept an unpatched copy)
    //   AW3 no wild pawn on an upper floor or void row
    //   AW4 (head) the swap applied once to the getter, and it ran while the spawner ticked (not inlined away)
    //   AW5 (with -projectzfailpatch=WildAnimalArea_Patch) the swap's miss undoes only its own class: GroundFinders_Patch
    //       stays applied (AW1 then fails with floors, as before the fix)
    // "AWV" lines carry every value read: a base and a head run without floors give the same text; a head run with floors
    // gives the desired weight of the run without floors.
    public static partial class TestRunner
    {
        // In-game days the spawner runs (each 60000 ticks).
        private const int AwDays = 10;

        private static readonly PropertyInfo awDesired = AccessTools.Property(typeof(WildAnimalSpawner), "DesiredTotalAnimalWeight");
        private static readonly PropertyInfo awDensity = AccessTools.Property(typeof(WildAnimalSpawner), "DesiredAnimalDensity");
        private static readonly PropertyInfo awCurrent = AccessTools.Property(typeof(WildAnimalSpawner), "CurrentTotalAnimalWeight");
        private static readonly FieldInfo awAreaCalls = AccessTools.Field(typeof(GroundFinders), "AreaCalls");

        // The swap's patch class, named as a string and looked up (absent in the build before the fix).
        private const string AwPatch = "WildAnimalArea_Patch";
        private static readonly FieldInfo awSwaps = AccessTools.TypeByName("ProjectZ.Patches." + AwPatch) is Type t ? AccessTools.Field(t, "Swaps") : null;

        private static int awDay, awBadFull, awAnnexWild, awCallsBefore;
        private static bool awForced;

        private static bool StepAnimalArea(Map map)
        {
            switch (stage)
            {
                case "aw_setup":
                {
                    DebugSettings.enableRandomMentalStates = false;
                    Find.Storyteller.storytellerComps.Clear();
                    Find.Storyteller.incidentQueue.Clear();
                    NoAmbushes(map);
                    int swaps = awSwaps == null ? 0 : (int)awSwaps.GetValue(null);
                    bool own = FailSoft.IsApplied(AwPatch), finders = FailSoft.IsApplied(nameof(GroundFinders_Patch));
                    int finderSwaps = GroundFinders_Patch.PerMethod.Values.Sum();
                    Info($"animalarea: map {map.Size}, area {map.Area}, ground {ProjectZ.GroundRect(map)} ({ProjectZ.GroundRect(map).Area} cells), floors {(ProjectZ.HasAnnex(map) ? ProjectZ.Annex(map).floors : 1)}, "
                        + $"tile {map.Tile} {map.Biome.defName}, seed {FixtureSeedBase}, {AwPatch} {(awSwaps == null ? "absent (base)" : $"applied {own}, swaps {swaps}")}; GroundFinders_Patch applied {finders}, swaps {finderSwaps} in {GroundFinders_Patch.PerMethod.Count} methods");
                    if (FailSoft.Forced(AwPatch))
                    {
                        // (-projectzfailpatch=WildAnimalArea_Patch: its anchor reported missing, as when another mod's transpiler or a game
                        // update took the map.Area read away; the ground finders must stay)
                        awForced = true;
                        Result("AW5 a miss on WildAnimalArea_Patch leaves the ground finders applied", !own && finders && finderSwaps > 0,
                            $"{AwPatch} applied {own}, failed {FailSoft.Failed.Contains(AwPatch)}; GroundFinders_Patch applied {finders}, swaps {finderSwaps}");
                    }
                    else if (awSwaps != null)
                    {
                        Result("AW4a the swap applied to WildAnimalSpawner.DesiredTotalAnimalWeight", own && swaps == 1, $"{AwPatch} applied {own}, swaps {swaps}");
                    }
                    awDay = 0;
                    awBadFull = 0;
                    awAnnexWild = 0;
                    AwRead(map, "generated");
                    // (the colonists leave the map for the world: no fights with predators that go differently with another
                    // map size; passed to the world, not destroyed, so the autosaves find no discarded references)
                    foreach (Pawn p in Colonists(map))
                    {
                        p.DeSpawn();
                        Find.WorldPawns.PassToWorld(p);
                    }
                    awCallsBefore = AwCalls();
                    StartTicks(GenDate.TicksPerDay, "aw_day");
                    return true;
                }
                case "aw_day":
                {
                    int calls = AwCalls() - awCallsBefore;
                    awDay++;
                    AwRead(map, "day " + awDay);
                    if (awDay == 1 && awAreaCalls != null && !awForced)
                    {
                        // (the spawner asks once per 1213 ticks while not full; only the swap's own counter counts it)
                        Result("AW4b the spawner's ticks ran the swapped area", calls > 0, $"GroundFinders.Area ran {calls} times during day 1's ticks");
                    }
                    if (awDay < AwDays)
                    {
                        awCallsBefore = AwCalls();
                        StartTicks(GenDate.TicksPerDay, "aw_day");
                        return true;
                    }
                    Result("AW2 AnimalEcosystemFull agrees with current >= desired at every reading", awBadFull == 0, $"{awBadFull} disagreements in {AwDays + 1} readings");
                    Result("AW3 no wild pawn on an upper floor or void row", awAnnexWild == 0, $"{awAnnexWild} wild pawn readings on annex cells");
                    Finish();
                    return true;
                }
            }
            return false;
        }

        private static int AwCalls() => awAreaCalls == null ? 0 : (int)awAreaCalls.GetValue(null);

        // One reading of the spawner's own values and the wild pawns (faction-less, as CurrentTotalAnimalWeight counts them).
        private static void AwRead(Map map, string when)
        {
            WildAnimalSpawner s = map.wildAnimalSpawner;
            float desired = (float)awDesired.GetValue(s);
            float density = (float)awDensity.GetValue(s);
            float current = (float)awCurrent.GetValue(s);
            bool full = s.AnimalEcosystemFull;
            int groundArea = ProjectZ.GroundRect(map).Area;
            // the game's own formula (WildAnimalSpawner.DesiredTotalAnimalWeight) over the ground's area
            float expected = density == 0f ? 0f : groundArea / (10000f / density);
            List<Pawn> wild = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == null).ToList();
            int annex = wild.Count(p => ProjectZ.IsAnnex(p.Position, map));
            awAnnexWild += annex;
            if (full != current >= desired)
            {
                awBadFull++;
            }
            string kinds = string.Join(",", wild.GroupBy(p => p.kindDef.defName).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + "x" + g.Count()));
            uint hash = StableHash(string.Join(";", wild.Select(p => p.kindDef.defName + p.Position).OrderBy(x => x, StringComparer.Ordinal)));
            string R(float f) => f.ToString("R", CultureInfo.InvariantCulture);
            Info($"AWV {when}: tick {Find.TickManager.TicksGame} desired {R(desired)} expected(ground) {R(expected)} density {R(density)} current {R(current)} full {full} "
                + $"wild {wild.Count} annex {annex} hash {hash:x8} kinds {kinds}; colonists {map.mapPawns.FreeColonistsSpawnedCount}");
            Result($"AW1 desired weight = the game's density over the ground's area ({when})", desired == expected, $"desired {R(desired)}, ground formula {R(expected)}, whole-map formula {R(density == 0f ? 0f : map.Area / (10000f / density))}");
        }
    }
}
