using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ProjectZ.Patches;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace ProjectZ.Dev
{
    // Headless harness test (harness 2, `run.sh <tag> - projectz pz=...`). Inert unless the game is started with
    // -quicktest -projectztest. Output: <savedatafolder>/renders/<tag>/ (log.txt, results.txt, *.png, done.txt).
    //   -projectztag=<tag>
    //   -projectzmode=main|plain|gen|raids|m1b|m1c   main: full M1a check; plain: make a no-annex save "pz_plain"
    //                                   (component removed, like a save from before the addon); gen: generation + finders
    //                                   only; raids: the M1a raid battery with a reason for each failure; m1b: stairs,
    //                                   upper floor, hauling, sleeping, a raid upstairs, save mid-climb, 3D shots (TestM1b)
    //                                   m1c: roofs under upper floors, heat between floors, shooting between floors
    //                                   (sight, hit chances, cover, real fighting, projectile shots), save/reload (TestM1c)
    //                                   m1c2: playtest findings (roofs, stacked walls, map edge, move order, facing, range
    //                                   ring, mortar under a floor) with screenshots (TestM1c2)
    //                                   stairs: the stairs batch (1x3 stairs, stairwell, rebuild from either floor, jumping
    //                                   down, slab height rule, wall-height lock, ornate door) with screenshots (TestStairs)
    //                                   floorui: building floor 2 through the UI pointer and designators, refusal messages,
    //                                   no-designator fall-through, language shots (TestFloorUI)
    //                                   save: load a player save (-projectzsave=<name>), describe its stairs and colonists,
    //                                   tick it (-projectzsaveticks=N) until everything planned upstairs is built (TestSave)
    //                                   aimfloor (alias flamediag): flame spews, sprays, burners, beams and the foam turret
    //                                   between floors (AimFloor), -projectzfloors=3 -projectzseed=7 (TestFlame)
    //                                   aimedge: burner streams cast at the map's edges, on one floor and between floors
    //                                   (AimFloor), -projectzfloors=2 -projectzseed=7 (TestAimEdge)
    //                                   warmupaim: a warm-up's aim line, charge and target motes between floors (hellsphere
    //                                   cannon, fleshmelter bolt, beam repeater: real orders and a Diabolus on its own), one
    //                                   floor to the bit, -projectzfloors=3 -projectzseed=7; -projectzfloors=1: the map
    //                                   without floors (TestWarmupAim)
    //                                   stairsreentry: stairs killed by a real IED's blast with something on their landing
    //                                   (issue 7), alone or with CE and its pack, -projectzfloors=3 -projectzseed=7 (TestStairsReentry)
    //                                   huntloop: a hunt from an upper floor's edge at an animal on the ground and on one floor, real
    //                                   work scan and hunt job (CE pack issue 5: the hunt-start loop), alone or with CE and its pack,
    //                                   -projectzfloors=2 -projectzseed=7 (TestHuntLoop)
    //                                   routerfix: the router's failure handling (a forced failure: answered, memo,
    //                                   one message a minute with the pawn, job and mods; Dev/TestRouterFix.cs)
    //                                   deckkin: gravship decks without Substructure's tag but with its affordance (slab, stairs
    //                                   and ship deck refusals, the ship set, a deck falling); -projectzfloors=2 -projectzseed=7,
    //                                   Odyssey, optional -projectzdeckkin=<TerrainDef,...> (Dev/TestDeckKin.cs)
    //                                   router2: the two-level stair-end router (oracle on seeded layouts, bridge, turn-around,
    //                                   wasted work, fixtures; TestRouter2), -projectzfloors=3 -projectzseed=7; routerperf: router
    //                                   timings on a 9-floor 250-wide scene, -projectzfloors=9 -projectzmapsize=250 -projectzseed=7 (TestRouterPerf)
    //                                   ladders: siege ladders, stage 1 (the generic vertical link, climbing, falls, the place-ladder
    //                                   job, claim, countdown, deconstruct, hauling, the last way down, shots, save mid-climb;
    //                                   TestLadders; with the column kept open, the climber first at the end, no melee over 2+
    //                                   floors: TestLadders2; the climbing pose: TestLadderPose), -projectzfloors=5 -projectzseed=7;
    //                                   ladderpose: only the climbing-pose checks and their screenshot strips (TestLadderPose)
    //                                   animalladders: animals never climb a ladder of any kind, stairs only (follow master,
    //                                   sent up, manhunters, stranded, carried, mechanoid; TestAnimalLadders), -projectzfloors=3
    //                                   raidladders: siege ladders, stage 2: raiders use ladders where the game's last resort
    //                                   finds no way (real raids against bases on floors, a moat, exits, kidnap, mechanoids,
    //                                   animals and shamblers excluded; TestRaidLadders), -projectzfloors=5 -projectzseed=7
    //                                   -projectzmapsize=120 (-projectznoraidladders: the feature off; -projectzraidonly=<ids>;
    //                                   -projectzraidref=<tag>: compare RA's end state; -projectzraidtiming: every plan made twice,
    //                                   timed; -projectzposeshots: each
    //                                   climb shot also from two camera turns; the mountain-top case "mt" with
    //                                   -projectztallmountains -projectzfloors=4 -projectzmapsize=250 -projectzraidonly=mt)
    //                                   elevator: the player elevator (rides and timings, route choice, several riders, hauling,
    //                                   a tame animal, visitors, raiders and prisoners kept out, power cut and the emergency
    //                                   ladder, carrying, the shaft kept open and its safety net, a blocked stop, shots, save
    //                                   mid-ride, gone mid-ride, real raids; TestElevator), -projectzfloors=5 -projectzseed=7
    //                                   elevtop: the elevator's top floor setting (lowered, raised, refused, power cut, a blueprint
    //                                   under a 4-floor building, save/load and an old save; TestElevTop), -projectzfloors=5 -projectzseed=7
    //                                   slabhole: a slab taken up under a slab (Q6 (b)): the hole, the floor above stays and is walked
    //                                   on, the unsupported case collapses (TestSlabHole), -projectzfloors=3 -projectzseed=7
    //                                   slabforce: a forced (right-click) order skips the peel order and K2, automatic work keeps
    //                                   them, the physical rules stand (TestSlabForce), -projectzfloors=3 -projectzseed=7
    //                                   floorstall: the alert for a marked floor that waits on a cell no colonist can work on
    //                                   (allowed area; busy or asleep colonists; nothing marked; a ship deck; its cost; TestFloorStall),
    //                                   -projectzfloors=3 -projectzseed=7
    //                                   atrium: a roof removed under a covered column is the invisible stairwell roof (indoors, no
    //                                   rain), back to the sky when the cover goes; build roof, save/load, a cave (TestAtrium),
    //                                   -projectzfloors=3 -projectzseed=7
    //                                   stairs4: the 1x4 stairs (ramp + solid end) in all four rotations, placement, built from a
    //                                   blueprint, shots (TestStairs4), -projectzfloors=3 -projectzseed=7
    //                                   stairapi: Api 8, TryGetFloorFor and TryGetStairGeometry: planned, refused, a colonist
    //                                   building stairs (TestStairApi), -projectzfloors=3 -projectzseed=7; -projectzfloors=1:
    //                                   the map-without-floors checks only
    //                                   oldstairs: a 1x3 save loaded with the 1x4 stairs (-projectzoldmake with the 1x3 build to
    //                                   write it; -projectzsave=pz_oldstairs to load it; TestOldStairs), -projectzfloors=3 -projectzseed=7
    //                                   dist3d: 3D distance for the game's "nearest" choices (food, storage, work, same-level
    //                                   control, sappers, raider targets, performance; TestDist3D), -projectzfloors=3 -projectzseed=7
    //                                   billradius: a bill's ingredient radius in 3D (fetching upstairs and down, Unlimited
    //                                   on level 4, outfit stands, one-floor parity, timing, ring shots; TestBillRadius),
    //                                   -projectzfloors=5 -projectzmapsize=250 -projectzseed=7 (-projectzfloors=1: no floors)
    //                                   mechrange: the mechanitor's command range drawn between floors in the 3D view (the
    //                                   drawn cells against CanCommandTo, real go-here orders, flat view unchanged; the reach
    //                                   taken from the game, its cost; shots; -projectzmechrange=N: a stand-in mod changing the range;
    //                                   TestMechRange), -projectzfloors=3 -projectzmapsize=120 -projectzseed=7
    //                                   gamerange: every range through GameRange and the copied constants (the game's ring, the
    //                                   flight def, hookups, the sapper filter, parity with vanilla; TestGameRange),
    //                                   -projectzfloors=3 -projectzmapsize=120 -projectzseed=7
    //                                   parts: the combat part switch (Api 6; -projectztestkeep[=A,B], -projectztestrelease=A,B;
    //                                   run with and without Combat Extended); api6: the Api 6 3D space queries on a two-floor
    //                                   fixture, -projectzfloors=3 -projectzseed=N (TestApi6)
    //                                   scope3d: Api 10, the 3D scope (every swapped primitive in and out of a scope against
    //                                   ProjectZ's own 3D answers and the game's, nesting, threads, cost), the layout getters and
    //                                   the trial (Verb_CanHitCell_Patch on the game's own method) on the api6 fixture,
    //                                   -projectzfloors=3 -projectzseed=N (TestScope3D)
    //                                   failsoft: the patch state after -projectzfailpatch=<names> made those patches fail
    //                                   (FailSoft; any other mode runs with that switch too; TestFailSoft)
    //                                   deadend: two stairs, the nearer one up onto a one-cell floor; a bed upstairs
    //                                   is built over the other one (TestDeadEnd; -projectzgreedyroute shows the old router)
    //                                   staircolour: stairs of wood, steel and granite next to walls of the same stuff, day and
    //                                   night, floor 1 and 2 views, roofs on and off (TestStairColour)
    //                                   slabremove: taking up upper floors (peel order, carpet, blockers), stairs in an
    //                                   open field, a slab collapsing; run with -projectzfloors=3 (TestSlabRemove)
    //                                   bugs4: ground sun/moon shadows while floor 2 is viewed (-projectznoshadowfix: the
    //                                   old open-air shadow mask), floors laid on a stairs landing by colonists, stairs
    //                                   with a carpeted landing deconstructed (TestBugs4)
    //                                   slabstuff: slabs of any stuff (defs, dropdown, colonists building wood, steel,
    //                                   granite and marble slabs, a carpet on them, a stone slab taken up, steel stairs' landing,
    //                                   a collapse) with shots; slabold: a save from before it (-projectzsave=<name>) (TestSlabStuff)
    //                                   qol1: ground-only buildings, the floor scroll, the floor HUD (dots, clicks, UI scale
    //                                   1 and 1.5, Alt + drag, reset, hide); run with -projectzfloors=3 (TestQoL1)
    //                                   drops: drop pods and skyfallers with upper floors (finders, centre drops into a
    //                                   thin-roofed floor-2 room, never under a slab, a scattered raid onto a platform and
    //                                   its retreat); run with -projectzmapsize=120 (TestDrops)
    //                                   thick: thick rock roofs (no slab over, no stairs under them, the roof guard, stairs at
    //                                   a mountain edge, infestations) (TestThick)
    //                                   space: the orbital relay map of the gravship start (Odyssey): stairs, landing, upper
    //                                   floors, walking up, taking a slab up, vacuum under the floors (TestSpace)
    //                                   power: power across floors (conduit risers over 3 floors, a battery that must
    //                                   not join, hidden conduits under walls, hookups at the band edge, a colonist
    //                                   deconstructing and rebuilding the riser's ground conduit, save/reload) with
    //                                   power-overlay shots; run with -projectzfloors=3 (TestPower)
    //                                   powerfloors: lamps hooking up to a conduit on the floor above or below (own floor
    //                                   first, +-1 floor, the nearer; both directions; a colonist removing and rebuilding
    //                                   the conduit; the reconnect gizmo; save/reload; shots), -projectzfloors=3
    //                                   -projectzseed=7; powerfloors1: the same on a map without floors (TestPowerFloors)
    //                                   range: weapon range across floors (3D distance + 1 per floor down): shotguns vs
    //                                   floors 13, 2 and 5, a sniper on floor 5, a turret on floor 2, a raider walking in,
    //                                   a mortar, and the range preview shots; run with -projectzfloors=13 (TestRange)
    //                                   worldfloors: floors fixed per game (Create World page row, a second settled map,
    //                                   setting changed mid-game, save/reload, old-save migrations); run mode plain
    //                                   first; no -projectzfloors (TestWorldFloors)
    //                                   talltower: sun shadows of a 3-storey tower built by colonists (3x the one-storey
    //                                   block), the joints between storeys, hidden floors, walls taken down; run with
    //                                   -projectzfloors=3 (TestTallTower; tools: tallshadow.ps1)
    //                                   peek: the peek key (ProjectZ) fades the upper floors through IsoRim API 7, pointer
    //                                   unchanged, IsoRim lists no key; run with -projectzfloors=3 (TestPeek)
    //                                   bulletpitch: projectiles between floors drawn pitched along their 3D flight
    //                                   (bullets down, up and on one floor, arrow, grenade, rocket, launcher, mortar shell),
    //                                   frozen mid-flight at yaw 45 and 225; run with -projectzfloors=3 (TestBulletPitch)
    //                                   directmiss: a direct rocket from a floor-2 slab missing over open air lands on the
    //                                   ground below, the shooter's slab intact (real AttackStatic, seeded ticks);
    //                                   -projectzfloors=3 -projectzseed=7 (TestDirectMiss)
    //                                   wildmiss: where wild misses land; a shooter on a floor-2 slab over a walled house
    //                                   misses near its aimed ground cell, never into the house under it; the same-floor
    //                                   control lists its misses for base vs head (real AttackStatic, seeded ticks);
    //                                   -projectzfloors=3 -projectzseed=7, or -projectzfloors=1 (control only) (TestWildMiss)
    //                                   los3d: line of sight between floors (Los3D): the game's walk, same-floor parity on a
    //                                   random layout, sealed rooms and doors, the plan's sheet cases and the user's case
    //                                   as real ordered shots, facing at normal speed, AI, turrets, smoke, the "no line of
    //                                   sight" preview and refusal, per-call and fight timings, shots frozen mid-flight;
    //                                   run with -projectzfloors=3 -projectzseed=N (TestLos3D); in a tall-mountain world
    //                                   (-projectztallmountains -projectzfloors=4 -projectzmapsize=250) only its mountain
    //                                   checks (natural rock tops, ridges, a dug tunnel) on a mountainous tile
    //                                   finalsay: ProjectZ has the final say between floors (FinalSay): a test-only hostile mod
    //                                   (Priority.First prefixes that skip the original, early postfixes) lying on sight, hit,
    //                                   range, interception, reach and paths; results between floors stay ProjectZ's, on one
    //                                   floor the hostile value shows; real orders, AI fire, a walk up stairs; CanHitCell timed
    //                                   lobbed: vanilla mortars between floors (all three gates), then a test-only lobbed-shot rule
    //                                   (Api.RegisterLobbedShot) on the recurve bow; both run with -projectzfloors=3 -projectzseed=N
    //                                   (TestFinalSay)
    //                                   skydrop: IsoRim's 3D drop pods over upper floors (DropThingsNear onto a floor-2 slab
    //                                   and onto the ground, filmed falling with floor 2 viewed and hidden); -projectzfloors=2 (TestSkyDrop)
    //                                   shuttles: shuttles and transport pods on a floor-2 slab (landing checks, a permit shuttle,
    //                                   a landing pad, boarding and take-off, pods built and launched, the Odyssey passenger
    //                                   shuttle), filmed; -projectzfloors=2 (TestShuttles; -projectznoshuttlefix: without the
    //                                   shuttle landing rule)
    //                                   jump: jumps between floors (jump pack and longjump: targeting refusals, ground
    //                                   to floor 2 and back, across a gap, a plain jump-down for comparison, a paramedic
    //                                   mech's own rescue jump), flights filmed; -projectzfloors=2 (TestJump)
    //                                   gravland: gravships land only on the ground (a real launch from the ground, the landing
    //                                   designator refusing a floor-2 slab, a void row, the ground edge and under a slab, then
    //                                   a landing on the ground with a colonist aboard), filmed; -projectzfloors=2, Odyssey (TestGravLand)
    //                                   explode: explosions across floors (a grenade thrown on a slab edge, a shell on a slab
    //                                   edge, a doomsday rocket near the ground's north edge; probes of every cell hit, fire
    //                                   and filth); -projectzfloors=2 (TestExplode; -projectznoexplfix: the game's flat explosions)
    //                                   strikes: slab damage and strikes from the sky (grenades on wood and stone slabs, a
    //                                   damaged slab refusing a carpet and taken up, an orbital bombardment and a power beam
    //                                   burning down a 3-storey pavilion, lightning on a slab, mortar misses near the ground's
    //                                   north edge); -projectzfloors=3 (TestStrikes)
    //                                   shipdeck: the ship upper deck (multi-level gravships P1: refusals, colonists building
    //                                   decks on floors 2 and 3, ship parts and a carpet on them, removal top-down, support,
    //                                   save/reload, the launch allowed with decks (P4), a real launch without them); -projectzfloors=3,
    //                                   Odyssey (TestShipDeck)
    //                                   void, voidfire, voidsave, voidload, voidperf, crush: the void barrier and slabs broken
    //                                   by heavy hits crushing what is below (TestVoid; -projectznovoidrule: without the rule)
    //                                   shipset: the 3D ship set (multi-level gravships P2: ground + decks counted, the limit
    //                                   cutting the top floor first, the 3D footprint sphere, an extender built on a deck,
    //                                   thrusters on decks, the engine installed on a deck, the launch allowed since P4);
    //                                   -projectzfloors=3, Odyssey (TestShipSet; -projectznoshipset: the flat P1 set)
    //                                   shipdump: the old-ship identity dump (3D hull, issue 5): the shipset fixture flown to a
    //                                   neighbouring tile; its set in fill order, cut sets, Gravship keys and landed cells go
    //                                   to shipdump.txt; -projectzfloors=3 (-projectzshipdumpengineup: the engine on a floor-2
    //                                   deck). The switch -projectzshipdump writes the same for the flights of shipfly and
    //                                   shipstairs -projectzshipstack (TestShipHullDump)
    //                                   shipfloors: a gravship taller than its destination's floors, one case per run,
    //                                   -projectzsq=t1 (the destination on the world map), n2, n1, k2 (a new map planned
    //                                   with fewer floors), x2 (an existing map: Abort landing), g (no plan, tall mountains)
    //                                   (TestShipFloors); -projectzfloors=3
    //                                   shiphull: the 3D connected hull (issue 5): one check per run, -projectzhull=h1 ... h11
    //                                   (placement and building of an overhang, overhang flight, hollow hull, bridge and the
    //                                   limit cut, hole under a roof, disconnection by removal, tall hall and engine on an
    //                                   overhang, the orbit vacuum table); -projectzfloors=3 (h7: 4), Odyssey (TestShipHull)
    //                                   shiprange: the footprint range preview (multi-level gravships P3: cross-section rings
    //                                   on the ground and the viewed floor, the sphere shell of the selected or placed engine
    //                                   or extender, the facility ring cut on other floors; shots); -projectzfloors=3, Odyssey (TestShipRange)
    //                                   othermods: ProjectZ next to other mods' patches (the other mod's defs from the command line:
    //                                   -projectzsubscaffold, -projectzengine, -projectzturret, -projectzturretlink, -projectzselfturn);
    //                                   -projectzfloors=3, Odyssey (TestOtherMods)
    //                                   shipfly: a 3-storey gravship flies (multi-level gravships P4: launched for real with
    //                                   colonists, a sleeper, items, a lamp on a riser and rooms upstairs, saved and reloaded
    //                                   in flight, landed turned on a new map and back home with the grav anchor; landing
    //                                   refusals for the column); -projectzfloors=4, Odyssey (TestShipFly)
    //                                   shipstairs: the ship stairs (multi-level gravships P5: placement refusals, colonists
    //                                   building two on a 3-storey ship with their stairwell decks taken up, the square icon
    //                                   in the copy gizmo, walking and hauling over them, the ship flown and landed turned
    //                                   with them working); -projectzfloors=4, Odyssey (TestShipStairs)
    //                                   (-projectzshipfresh: a fresh ship, the landing deck; -projectzshiproof: stairs in
    //                                   roofed rooms, the roof over a ship stairwell, TestShipRoof; -projectzshipstack:
    //                                   ship stairs stacked over the opening of the ones below, TestShipStack)
    //                                   debris: IsoRim's collapse debris (a slab collapse and a roof drop filmed with the pieces
    //                                   stepped, frame time with and without them, a colonist deconstructing a slab's column);
    //                                   -projectzfloors=2 (TestDebris)
    //                                   debrisstale: the debris of a slab falling while its floor is hidden (no stale mesh
    //                                   index in IsoRim); -projectzfloors=2 (TestDebrisStale)
    //                                   minimap: Dubs Mint Minimap compat (ground-only texture, aspect, upstairs marker, dirty
    //                                   refresh, drag to the camera); -projectzfloors=3, the minimap mod loaded, or not
    //                                   (compat off), or -projectzmintbreak=<member> (a missing target: off) (TestMinimap)
    //                                   smartcon: Smarter Construction compat (enclose check across floors, 3D frame order,
    //                                   the stuck rule on stairs; a control with the compat off); -projectzfloors=2 (or 1: ground
    //                                   checks only), the mod loaded, or not, or -projectzsmartconbreak=<member> (TestSmartCon)
    //                                   tallmtn: tall mountains (phase 1): the fill's checks, real flows on the generated
    //                                   mountains (stairs onto a top, building and mining up there, collapse, jump-down,
    //                                   jump pack, sight, explosions, mortar, drops, Anomaly structures, tall things,
    //                                   infestations), performance and shots; -projectztallmountains, -projectzfloors=4
    //                                   -projectzmapsize=250 (-projectzhilliness=Impassable, -projectzmtnstep=X,
    //                                   -projectztmnoflows: only the fill, performance and shots) (TestTallMtn*)
    //                                   thickrock: thick-roof columns keep rock above the ground: the rule's recount, numbers,
    //                                   shots, real mining (a tunnel keeps its roof, lone ore and edge rock open, a level-1
    //                                   tunnel, Mine above and below; 2 storeys: shells, orbital strikes, skyfallers; 3+: emergency
    //                                   ladders over the edge rock); -projectzfloors=2/3/5, as tallmtn (TestThickRock*)
    //                                   rocktop: rock-top floors (every natural rock gets a floor above): the fill's checks,
    //                                   save + load, then per check a reload of pz_rocktop: a tunnel under a plateau, a hall
    //                                   under a lip (its floor falls), stairs onto a lip top, a wall, a bed and a wood floor
    //                                   up there, the drop finders, a jump pack off a lip top and back; the same arguments
    //                                   as tallmtn (TestRockTop)
    //                                   minebody: a colonist mining natural rock in a tall mountain (ground floor at a
    //                                   face and inside, a level-1 top, a low rock on flat ground) is drawn in every frame
    //                                   (filmed, the magenta clothes counted); the same arguments as rocktop (TestMineBody)
    //                                   xray: IsoRim's x-ray of the floor below with the Mine tool upstairs (a tunnel dug by
    //                                   the real job, level 1 viewed); the same arguments as rocktop (TestXray)
    //                                   minetint: IsoRim's marks on rock marked for mining on level 1 of a tall mountain
    //                                   (tint, outline, the mark on the top, fogged rock); the same arguments as rocktop (TestMineTint)
    //                                   mineup: tall mountains phase 3 (vanilla Mine on rock above and Remove roof under a bare
    //                                   top open shafts; vertical fog; stairs in shafts; cave-in at the bottom; real jobs); the
    //                                   same arguments as rocktop (TestMineUp; -projectznoreachfog: no fog rule)
    //                                   minedown: mine down (rock mined from the level above, the group and side rules), stairs
    //                                   built from above on rock, the one-floor landing rule, the two-way x-ray; the same
    //                                   arguments as rocktop (TestMineDown)
    //                                   stepaside: pawns on a top that opens step aside, items fall, no free neighbour: a fall;
    //                                   the same arguments as minedown (TestStepAside)
    //                                   mineabove2: Mine above with real jobs (one cell, a drag, rock also reachable on level 1,
    //                                   rock also marked with vanilla Mine): U opens, stairs fit; with -projectzsave=<copy of a
    //                                   player's save> its shafts and any U left closed; the same arguments as minedown (TestMineAbove2)
    //                                   holefog: fog round holes (ReachFog): with -projectzsave=<copy of a player's save> its
    //                                   holes loaded without and with the rule (U0-U1, shots); without, a fixed-seed tall-mountain map
    //                                   (F0 upper-level fog after generation and load, F1-F3 real digs into hidden caves); the same
    //                                   arguments as rocktop (TestHoleFog, TestHoleFogFix; -projectznoreachfog: without the rule)
    //                                   reachfog: THE fog rule (ReachFog: every place the player's pawns can reach is revealed,
    //                                   and below every edge they can stand at, down the cascade):
    //                                   R1-R7, E2-E4 real flows on a fixed-seed tall-mountain map; with -projectzsave=<copy of a
    //                                   player's save> the load-time pass (newly revealed cells, all reached or seen); the same
    //                                   arguments as rocktop (TestReachFog)
    //                                   shownlv: the floor HUD and floor keys offer only the levels in use plus one
    //                                   (fresh world, colonists building level 1, a floor on level 2, the viewed level
    //                                   kept); -projectzfloors=13 (TestShownLevels)
    //                                   hudslot: the floor HUD in its slot of the controls column, or right above the main
    //                                   buttons when nothing runs the play settings there (a UI mod's own column), with
    //                                   letters and alerts over it; -projectzfloors=3 -projectzhudexpect=slot|fallback|none
    //                                   [-projectzhudclicks=x,y;x,y] (TestHudSlot)
    //                                   finders: the game's whole-map finders on a 3-floor map (expanding search round a
    //                                   centre, exits, edges, caravans, large structures) and real flows (visitors and
    //                                   thrumbos leaving, an edge raid, a pit gate); -projectzfloors=3 -projectzmapsize=120
    //                                   (-projectzfindersoff: the finders as vanilla) (TestFinders)
    //                                   radial, radialn1, radialperf: radius effects stay on their centre's floor (compat G3a,
    //                                   BandRadial: the list, leak checks at the band edge, N1/N2 fingerprints, costs);
    //                                   -projectzfloors=3 -projectzmapsize=101 / -projectzfloors=1 (-projectznoradialclip:
    //                                   nothing patched; -projectzradialref=<tag>: compare fingerprints) (TestRadial)
    //                                   gravity, gravityn1, gravityperf: gravity at the spawn entry points (compat G2: falls,
    //                                   roofs, refusals, filth, slab removal, N1/N2 fingerprints, costs); -projectzfloors=3
    //                                   -projectzmapsize=101 -projectzsave=pz_radial3 / -projectzfloors=1 -projectzsave=pz_radial1
    //                                   (-projectznogravity: no hook acts; -projectzgravityref=<tag>: compare fingerprints) (TestGravity)
    //                                   locustjump: locusts jump to a fight on another floor (JumpAcross: up, cooldown,
    //                                   roofed, stairs, same floor, down, manhunter, buttons; TestLocustJump), -projectzfloors=3
    //                                   -projectzseed=7; -projectzfloors=1: the map without floors (-projectznojumpacross: off)
    //                                   flyjump: flying animals fly between floors (FloorFlight: detection, up, back,
    //                                   roofed room, stairs, ladder, opt-in, flee, strand; FloorUnstrand: calm,
    //                                   food, tamed area, pen, no ping-pong; TestFlyJump), -projectzfloors=3
    //                                   -projectzseed=7 (-projectznoflight: off)
    //                                   shrinkgrid: grids made while a map is shrunk for generation (a VGE gravship start's
    //                                   pipe nets); one case per launch: -projectzsgcase=gen|t1|t2|t5, optional
    //                                   -projectzscenario=<ScenarioDef> -projectzgravship=<StartingGravshipDef> (TestShrinkGrid)
    //                                   animalarea: the wild animals a map wants and gets (the game's spawner on real ticks for
    //                                   10 days) are those of the ground; one launch per floor count, -projectzfloors=1, 2, 4
    //                                   -projectzseed=7 (-projectzfailpatch=WildAnimalArea_Patch: its miss leaves the ground
    //                                   finders applied) (TestAnimalArea)
    //   -projectzfloors=N  floors of the world created in this run (overrides the setting, the page's default)
    //   (mode beamaim: a long seeded fight of beam-graser users on one floor and between floors, the beam's aim read on
    //   the render workers; -projectzfloors=3 -projectzseed=7; TestBeamAim)
    //   -projectzdays=D     in-game days to fast-forward in main mode (default 2)
    //   -projectzmapsize=N  quick-test ground size (default 150)
    //   -isorimseed=N       (IsoRim, Api 72) the run's one seed: the same world, tile and colonists every run, and the
    //                       fixture seed below; a harness always passes it
    //   -projectzseed=N     optional: another fixture seed (every stage, run of ticks and check draws from FixtureSeed of
    //                       its name and this; default the -isorimseed N, else DefaultSeed)
    // Tests drive the real game: incidents through their workers, then real ticks (TickManager.DoSingleTick).
    public static partial class TestRunner
    {
        public static bool Active;
        public static int FloorsOverride;
        // -projectztallmountains: worlds created in this run have tall mountains (the Create World page's default).
        public static bool TallMountainsOverride;

        // Modes run on a mountainous tile (MtnTile); los3d too in a tall-mountain world (its mountain checks).
        private static bool MtnTileMode => mode == "mtn" || mode == "tallmtn" || mode == "rocktop" || mode == "tallfog" || mode == "minebody" || mode == "xray" || mode == "minetint" || mode == "mineup" || mode == "outcroptop" || mode == "thickrock" || mode == "minedown" || mode == "stepaside" || mode == "mineabove2" || mode == "holefog" || mode == "reachfog" || mode == "mtnslab" || (mode == "los3d" || mode == "raidladders") && TallMountainsOverride || mode == "shrinkgrid" && GxCase == "t5";
        // Test only (-projectznoexitfix): the stair-link test without the traveller's own check, to show the old freeze.
        public static bool NoExitFix;
        // -projectzoldroute: the stair router as before branch stairroute (no reachability check first, no memory of
        // regions searched, no region-graph fallback), to show what the fixtures catch.
        public static bool OldRoute;
        // Test only (-projectzmintbreak=<member>): that Dubs Mint Minimap member counts as missing (Compat/MintMinimap).
        public static string MintBreak;

        private static string mode = "main";
        private static string tag = "projectz";
        private static string outDir;
        private static string logPath;
        private static float days = 2f;
        private static readonly List<string> results = new List<string>();
        private static int fails;
        private static int errors;
        private static int warnings;

        // state machine (static: survives the save/load in the middle of the main test)
        internal static string stage = "start";
        internal static int waitFrames;
        private static int ticksLeft;
        private static int ticksTotal;
        private static string pendingShot;
        private static int pendingSince;
        private static string pendingLoad;
        private static Game loadFrom;
        private static readonly Stopwatch clock = new Stopwatch();
        // the last LoadGame: from the call to the first update of the loaded game (mode mtn's load time)
        private static readonly Stopwatch loadClock = new Stopwatch();
        internal static double LastLoadSeconds;

        public static void Init()
        {
            Active = GenCommandLine.CommandLineArgPassed("quicktest") && GenCommandLine.CommandLineArgPassed("projectztest");
            if (!Active)
            {
                return;
            }
            if (GenCommandLine.TryGetCommandLineArg("projectzmode", out string m))
            {
                mode = m;
            }
            // The bare-top rule (BareTop, 2026-10-23) opens every top over a mined rock; these modes' fixtures and checks predate it
            // (tunnels and halls under bare tops kept roofed: Remove roof holes, mine up under a lid, the lip collapse, landings):
            // they run with the rule off (-projectzbaretops keeps it on). Mode outcroptop checks the rule.
            BareTop.Off = (mode == "tallmtn" || mode == "rocktop" || mode == "mineup" || mode == "minedown" || mode == "mineabove2")
                && !GenCommandLine.CommandLineArgPassed("projectzbaretops");
            // These modes' fixtures need a bare top right over thick-roof rock, which a new map no longer has: they run on the heights
            // and roofs of a map from before the rule (Mountains.ThickMin, RockRoof.Off; the vertical mining itself is the same).
            // Mode thickrock runs Mine above and below on the real heights and roofs.
            bool oldMountains = mode == "mineup" || mode == "minedown" || mode == "stepaside" || mode == "mineabove2" || mode == "holefog";
            Mountains.ThickMin = oldMountains ? 1 : 2;
            RockRoof.Off = oldMountains;
            if (GenCommandLine.TryGetCommandLineArg("projectztag", out string t))
            {
                tag = t;
            }
            if (GenCommandLine.TryGetCommandLineArg("projectzfloors", out string f) && int.TryParse(f, out int fl))
            {
                FloorsOverride = Mathf.Clamp(fl, 1, ProjectZSettings.MaxFloors);
            }
            if (GenCommandLine.TryGetCommandLineArg("projectzdays", out string d) && float.TryParse(d, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float dd))
            {
                days = dd;
            }
            FloorJump.Disabled = GenCommandLine.CommandLineArgPassed("projectznojumpfix");
            TallMountainsOverride = GenCommandLine.CommandLineArgPassed("projectztallmountains");
            if (GenCommandLine.TryGetCommandLineArg("projectzmtnstep", out string mst) && float.TryParse(mst, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float mstv))
            {
                Mountains.Step = mstv;
            }
            NoExitFix = GenCommandLine.CommandLineArgPassed("projectznoexitfix");
            TerrainShadowMask_OpenAir_Patch.Disabled = GenCommandLine.CommandLineArgPassed("projectznoshadowfix");
            GreedyRoute = GenCommandLine.CommandLineArgPassed("projectzgreedyroute");
            OldRoute = GenCommandLine.CommandLineArgPassed("projectzoldroute");
            DropRules.ShuttleFixOff = GenCommandLine.CommandLineArgPassed("projectznoshuttlefix");
            Combat.Explosions3D.Off = GenCommandLine.CommandLineArgPassed("projectznoexplfix");
            Patches.Facilities3D.Off = GenCommandLine.CommandLineArgPassed("projectznofacilityfix");
            VoidRule.Off = GenCommandLine.CommandLineArgPassed("projectznovoidrule");
            Gravity.Off = GenCommandLine.CommandLineArgPassed("projectznogravity");
            ReachFog.Off = GenCommandLine.CommandLineArgPassed("projectznoreachfog");
            Patches.Dist3D.Off = GenCommandLine.CommandLineArgPassed("projectznodist3d");
            ShipSet.Off = GenCommandLine.CommandLineArgPassed("projectznoshipset");
            JumpAcross.Off = GenCommandLine.CommandLineArgPassed("projectznojumpacross");
            SlabDrag.Off = GenCommandLine.CommandLineArgPassed("projectznoslabdrag");
            FloorFlight.Off = GenCommandLine.CommandLineArgPassed("projectznoflight");
            OpenAirSkip.Off = GenCommandLine.CommandLineArgPassed("projectznoairskip");
            Patches.BillRadius3D.Off = GenCommandLine.CommandLineArgPassed("projectznobillradius");
            Api6Init();   // test-only combat part declarations (TestApi6)
            if (GenCommandLine.TryGetCommandLineArg("projectzmintbreak", out string mb))
            {
                MintBreak = mb;
            }
            if (GenCommandLine.TryGetCommandLineArg("projectzsmartconbreak", out string scb))
            {
                SmartConBreak = scb;
            }
            if (mode == "plain")
            {
                FloorsOverride = 1;
            }
            outDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "renders", tag);
            Directory.CreateDirectory(outDir);
            foreach (string name in new[] { "log.txt", "results.txt", "done.txt" })
            {
                string p = Path.Combine(outDir, name);
                if (File.Exists(p))
                {
                    File.Delete(p);
                }
            }
            logPath = Path.Combine(outDir, "log.txt");
            Harmony h = new Harmony("Peren.IsoRimProjectZ.test");
            foreach (string lm in new[] { "Message", "Warning", "Error" })
            {
                MethodInfo mi = AccessTools.Method(typeof(Log), lm, new[] { typeof(string) });
                if (mi != null)
                {
                    h.Patch(mi, postfix: new HarmonyMethod(typeof(TestRunner), nameof(LogPostfix)));
                }
            }
            h.Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.SetupForQuickTestPlay)), postfix: new HarmonyMethod(typeof(TestRunner), nameof(SetupPostfix)));
            // (the world, tile and colonists, and every frame, tick and load: IsoRim's central seed, -isorimseed, Api 72 part 51;
            // FixtureSeed below)
            RandProbeInit(h);
            h.Patch(AccessTools.Method(typeof(TickManager), nameof(TickManager.TickManagerUpdate)), prefix: new HarmonyMethod(typeof(TestRunner), nameof(TickGatePrefix)));
            if (mode == "shrinkgrid")
            {
                GxInit(h);
            }
            if (mode == "holefog" || mode == "tallfog")
            {
                ReachFog.CeilingRecorder = new HashSet<IntVec3>();   // (the ceilings the reach rule reveals from generation on: HfFogStats, tallfog's G1)
            }
            if (mode == "worldfloors")
            {
                FloorsOverride = 0;
                h.Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.SetupForQuickTestPlay)), prefix: new HarmonyMethod(typeof(TestRunner), nameof(WorldFloorsSetupPrefix)));
            }
            // Driven from the game loop without a GameComponent (nothing test-only goes into saves).
            h.Patch(AccessTools.Method(typeof(Game), nameof(Game.UpdatePlay)), postfix: new HarmonyMethod(typeof(TestRunner), nameof(Update)));
            h.Patch(AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI)), postfix: new HarmonyMethod(typeof(TestRunner), nameof(OnGUI)));
            h.Patch(AccessTools.Method(typeof(GenExplosion), nameof(GenExplosion.DoExplosion)), prefix: new HarmonyMethod(typeof(TestExplosionWatch), nameof(TestExplosionWatch.Prefix)));
            DrawLog.Patch(h);
            if (mode == "finders")
            {
                h.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap)), prefix: new HarmonyMethod(typeof(TestRunner), nameof(FdExitPrefix)));
            }
            if (mode == "airskip")
            {
                OaInit(h);
            }
            if (mode == "checks4")
            {
                K4Patch(h);
            }
            if (mode == "checks4b")
            {
                K4bPatch(h);
            }
            if (mode == "othermods")
            {
                OtherModsInit(h);
            }
            if (mode == "range")
            {
                h.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.PreApplyDamage)), prefix: new HarmonyMethod(typeof(TestRunner), nameof(GuardPrefix)));
            }
            if (mode.StartsWith("radial"))
            {
                PatchRadialProbe(h);
            }
            if (mode == "bulletpitch")
            {
                PatchBulletPitch(h);
            }
            if (mode == "explode")
            {
                PatchExplodeProbe(h);
            }
            if (mode.StartsWith("firefloors"))
            {
                FfPatch(h);
            }
            if (mode == "slabarmor")
            {
                PatchStrikesProbe(h);
            }
            if (mode == "thickrock")
            {
                PatchStrikesProbe(h);
            }
            if (mode == "strikes")
            {
                PatchStrikesProbe(h);
                PatchExplodeProbe(h);
            }
            if (mode.StartsWith("void") || mode == "crush")
            {
                PatchVoidProbe(h);
            }
            if (mode == "slabdrag")
            {
                PatchDragTimer(h);
            }
            if (mode == "floorui" || mode == "slabdrag" || mode == "slabremove" || mode == "bugs4" || mode == "slabstuff" || mode == "qol1" || mode == "thick" || mode == "space" || mode == "power" || mode == "powerfloors" || mode == "m228" || mode == "riser" || mode == "shiprange" || mode == "mtn" || mode == "stairs4" || mode == "hudslot" || mode == "shiphull")
            {
                PatchMouse(h);
            }
            if (mode == "hudslot")
            {
                PatchHudSlot(h);
            }
            h.Patch(AccessTools.Method(typeof(Frame), nameof(Frame.FailConstruction)), prefix: new HarmonyMethod(typeof(TestRunner), nameof(BotchPrefix)));
            if (GenCommandLine.CommandLineArgPassed("cap17hide"))
            {
                try
                {
                    Traverse.Create(Waylith.EngineApplication.Instance).Property("Window").Property("Visible").SetValue(false);
                }
                catch (Exception e)
                {
                    Out("hide failed: " + e.Message);
                }
            }
            Out($"test active: mode {mode}, floors {FloorsOverride}, days {days}, out {outDir}");
            Out("mods: " + string.Join(", ", ModsConfig.ActiveModsInLoadOrder.Where(m => !m.Official).Select(m => m.PackageIdPlayerFacing)));
        }

        // Construction botches (each loses part of the frame's materials): the m1b "upper floor built" flake.
        internal static int botches;
        internal static int botchedMaterials;

        private static void BotchPrefix(Frame __instance)
        {
            botches++;
            botchedMaterials += __instance.resourceContainer?.TotalStackCount ?? 0;
        }

        private static void LogPostfix(string text, MethodBase __originalMethod)
        {
            string kind = __originalMethod.Name.ToUpperInvariant();
            if (kind == "ERROR")
            {
                errors++;
                DsSawError(text);
                SeSawError(text);
                if (errors == 300 && stage != "done")
                {
                    Append("[PZTest] 300 errors: giving up");
                    Result("error flood", false, "300 errors logged; see log.txt");
                    Finish();
                }
            }
            else if (kind == "WARNING")
            {
                warnings++;
            }
            Append(kind + ": " + text);
        }

        private static void SetupPostfix()
        {
            Find.GameInitData.mapSize = GenCommandLine.TryGetCommandLineArg("projectzmapsize", out string ms) && int.TryParse(ms, out int n) ? n : 150;
            try
            {
                foreach (SurfaceTile tile in Find.WorldGrid.Tiles.InRandomOrder())
                {
                    // -projectzriver: a tile with a river and a road, so the river genSteps and the river flow map run
                    bool wantRiver = GenCommandLine.CommandLineArgPassed("projectzriver");
                    if (wantRiver && (tile.Rivers.NullOrEmpty() || tile.Roads.NullOrEmpty()))
                    {
                        continue;
                    }
                    // mode mtn: a mountainous tile (MtnTile picks one if no temperate forest has it)
                    if (MtnTileMode)
                    {
                        continue;
                    }
                    // -projectzmutator=<TileMutatorDef>: a tile with that mutator (e.g. MixedBiome)
                    if (GenCommandLine.TryGetCommandLineArg("projectzmutator", out string mut) && !tile.Mutators.Any(m => m.defName == mut))
                    {
                        continue;
                    }
                    if (tile.PrimaryBiome == BiomeDefOf.TemperateForest && (wantRiver || tile.hilliness == Hilliness.SmallHills) && TileFinder.IsValidTileForNewSettlement(tile.tile))
                    {
                        Find.GameInitData.startingTile = tile.tile;
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Out("tile pick failed: " + e.Message);
            }
            if (MtnTileMode)
            {
                MtnTile();
            }
        }

        // ------------------------------------------------------------------ seeds: one source
        // The quick test's world, tile and colonists (and this postfix's tile pick) come from IsoRim's central seed: a harness
        // starts the game with -isorimseed=N (IsoRim Api 72), which seeds SetupForQuickTestPlay and the new game, and pauses it
        // before its first tick. Without it they are random. Everything the runner decides after that draws from fixture
        // seeds: FixtureSeed(name) mixes the run's fixture seed with the fixture's name. The fixture seed is -projectzseed=N
        // (an optional override), else the harness seed, else DefaultSeed.

        // The fixture seed of a run without -projectzseed and -isorimseed (the regress seed, tools\regress\config.js).
        internal const int DefaultSeed = 7;

        // The stride between the random states of successive ticks (or frames) of one seeded run.
        internal const int SeedStride = 7919;

        // Seeded ticks before a mode's first stage (stage start). A harness quick test is paused before its first tick
        // (IsoRim, -isorimseed), and some of vanilla's state is only right once the game has ticked: a pawn's drawn position
        // (PawnTweener.PreDrawPosCalculation resets after a teleport only when lastDrawTick < TicksGame - 1, never at tick 0),
        // so a shot right after the setup left from where the shooter stood before. One tick: nothing moves yet (more
        // let the colonists wander and reveal fog before the as-generated checks).
        private const int StartTicksCount = 1;
        private static string startNext;

        // The next number the random state would give, read without moving it on (drawn inside a push and pop).
        private static int RandPeek()
        {
            Rand.PushState();
            try
            {
                return Rand.Int;
            }
            finally
            {
                Rand.PopState();
            }
        }

        // (-projectzseeddebug, per tick and frame) the pawns' places, the things and the next thing id, and the random state.
        private static string SeedDebugState(Map map) => $"pawns {StableHash(string.Join(";", map.mapPawns.AllPawnsSpawned.Select(p => p.ThingID + p.Position).OrderBy(s => s, StringComparer.Ordinal))):x8} things {map.listerThings.AllThings.Count} nextId {Traverse.Create(Find.UniqueIDsManager).Field("nextThingID").GetValue()} rand {RandPeek():x8}";

        // Test only (-projectzseeddebug): a line per stage in log.txt with a hash of the pawns' places, to find where two runs part.
        private static readonly bool SeedDebug = GenCommandLine.CommandLineArgPassed("projectzseeddebug");

        internal static int? SeedArg => GenCommandLine.TryGetCommandLineArg("projectzseed", out string s) && int.TryParse(s, out int n) ? n : (int?)null;

        private static int? fixtureSeedBase;

        // The run's fixture seed (read once the game runs: the harness seed is IsoRim's).
        internal static int FixtureSeedBase => fixtureSeedBase ??= Math.Max(0, SeedArg ?? IsoRimBridge.HarnessSeed ?? DefaultSeed);

        // A fixture's random state: the run's fixture seed and the fixture's name.
        internal static int FixtureSeed(string fixture) => (int)(StableHash(fixture) ^ (uint)FixtureSeedBase);

        // FNV-1a: a string hash that is the same in every process (string.GetHashCode is not).
        private static uint StableHash(string s)
        {
            uint h = 2166136261u;
            foreach (char c in s)
            {
                h ^= c;
                h *= 16777619u;
            }
            return h;
        }

        // Every stage's code runs under its own random state (Step): this mode and stage's fixture seed, and how often the
        // stage has run (a stage that waits on a condition runs once a frame). The ticks a stage starts are seeded tick by
        // tick (StartTicks, DoTicks). The rest is IsoRim's with -isorimseed (Api 72, part 51: QuickTestSeed): each frame
        // under a state for the tick it starts at, each game tick under a state for its tick unless the runner pushed its
        // own, each load under a state for its number, the fish shadows kept out, and a fixed number of game ticks per frame
        // (the speed's multiplier) while the game runs. What the runner keeps: no game ticks while it waits on real time
        // or steps its own ticks (TickGatePrefix).
        private static string seededStage;
        private static int seededStageRuns, tickRuns;

        // The game's own ticks while the runner waits on real time (a screenshot file, a load and its long event, seconds
        // passing: WaitRealTime) or steps its own ticks (StartTicks): none. A test unpauses the game (TimeSpeed.Normal) for
        // per-frame updates such as the facing; IsoRim gives each running frame the speed's ticks, so the number of running
        // frames must not depend on real time, and the runner's own ticks stay its own. The game's tick loop
        // (TickManager.TickManagerUpdate) is skipped in such a frame, decided at the frame's start from what the last step
        // left. (Pausing the game instead, part 51's advice, leaked: a load's finishing sets the speed again while the
        // runner still waits, and TickManager.Paused is also true while a window or a long event forces a pause, which ends
        // at a moment of real time: pz_stairs F2/F4 differed between runs.) A stop-gap until IsoRim has a generic hold of the
        // harness ticks for a runner (asked of the user 2026-11-12; nothing claimed): then this goes. Test only (-projectztest).
        private static bool HoldsGameTicks => ticksLeft > 0 || pendingShot != null || pendingLoad != null || loadFrom != null || realTimeNext != null || LongEventHandler.ShouldWaitForEvent;

        private static AccessTools.FieldRef<TickManager, int> ticksThisFrameRefBound;
        private static AccessTools.FieldRef<TickManager, int> ticksThisFrameRef => ticksThisFrameRefBound ??= AccessTools.FieldRefAccess<TickManager, int>("ticksThisFrame");   // (bound on first use: nothing for players)

        private static bool TickGatePrefix(TickManager __instance)
        {
            if (!Active || stage == "done" || Current.ProgramState != ProgramState.Playing || !HoldsGameTicks)
            {
                return true;
            }
            ticksThisFrameRef(__instance) = 0;   // (as the loop itself does first: no ticks this frame)
            return false;
        }

        // A wait on real time (seconds passing, e.g. a log interval or a UI delay), no game ticks meanwhile (TickGatePrefix).
        private static float realTimeUntil;
        private static string realTimeNext;

        internal static void WaitRealTime(float seconds, string next)
        {
            realTimeUntil = Time.realtimeSinceStartup + seconds;
            realTimeNext = next;
            stage = "realtime_wait";
        }

        // ------------------------------------------------------------------ test options
        // An IsoRim option or a ProjectZ setting a test changes: the value before the first change is kept and put back at
        // Finish (or by RestoreOption). In memory only.
        private static readonly Dictionary<string, Action> optionRestores = new Dictionary<string, Action>();

        // An IsoRim option by the name it is saved under (IsoRimBridge.SetOption); nothing without IsoRim.
        internal static void SetIsoRimOption(string field, object value)
        {
            object old = IsoRimBridge.SetOption(field, value);
            string key = "isorim:" + field;
            if (old == null && IsoRimBridge.Present)
            {
                Result("test option " + field, false, "IsoRim has no option of that name");
                return;
            }
            if (old != null && !optionRestores.ContainsKey(key))
            {
                optionRestores[key] = () => IsoRimBridge.SetOption(field, old);
            }
        }

        // A ProjectZ setting by its field name (ProjectZSettings).
        internal static void SetProjectZSetting(string field, object value)
        {
            FieldInfo f = AccessTools.Field(typeof(ProjectZSettings), field);
            if (f == null || ProjectZMod.Settings == null)
            {
                Result("test setting " + field, false, "no such ProjectZ setting");
                return;
            }
            string key = "projectz:" + field;
            if (!optionRestores.ContainsKey(key))
            {
                object old = f.GetValue(ProjectZMod.Settings);
                optionRestores[key] = () => f.SetValue(ProjectZMod.Settings, old);
            }
            f.SetValue(ProjectZMod.Settings, value);
        }

        // Put an IsoRim option back now (the value before the test first changed it).
        internal static void RestoreIsoRimOption(string field) => RestoreOption("isorim:" + field);

        internal static void RestoreProjectZSetting(string field) => RestoreOption("projectz:" + field);

        private static void RestoreOption(string key)
        {
            if (optionRestores.TryGetValue(key, out Action restore))
            {
                optionRestores.Remove(key);
                try
                {
                    restore();
                }
                catch (Exception e)
                {
                    Out($"putting back test option {key} failed: {e.Message}");
                }
            }
        }

        private static void RestoreOptions()
        {
            foreach (string key in optionRestores.Keys.ToList())
            {
                RestoreOption(key);
            }
        }

        // IsoRim's mining x-ray as the x-ray tests and shots expect it: on, with its crosshair (IsoRim's options mineXray and
        // mineCrosshair, off by default since IsoRim 84a9e8d). Put back at Finish.
        internal static void XrayOn()
        {
            SetIsoRimOption("mineXray", true);
            SetIsoRimOption("mineCrosshair", true);
        }

        // The player's x-ray options back right after the shots and checks that need them.
        internal static void XrayOff()
        {
            RestoreIsoRimOption("mineXray");
            RestoreIsoRimOption("mineCrosshair");
        }

        public static void Out(string s)
        {
            Append("[PZTest] " + s);
        }

        private static void Append(string s)
        {
            try
            {
                File.AppendAllText(logPath ?? Path.Combine(GenFilePaths.SaveDataFolderPath, "projectz_test.log"), DateTime.Now.ToString("HH:mm:ss ") + s + "\n");
            }
            catch (Exception)
            {
            }
        }

        private static void Result(string name, bool ok, string detail)
        {
            string line = (ok ? "PASS " : "FAIL ") + name + ": " + detail;
            if (!ok)
            {
                fails++;
            }
            results.Add(line);
            Out(line);
        }

        private static void Info(string line)
        {
            results.Add("INFO " + line);
            Out(line);
        }

        // ------------------------------------------------------------------ driver

        public static void Update()
        {
            if (SeedDebug && Active && stage != "done" && Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null)
            {
                Out($"FRAMEDEBUG {Find.TickManager.TicksGame} {(Find.TickManager.Paused ? "paused" : "running")} {stage} {SeedDebugState(Find.CurrentMap)}");
            }
            if (!Active || stage == "done" || pendingLoad != null || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null || LongEventHandler.ShouldWaitForEvent)
            {
                return;
            }
            if (loadFrom != null)
            {
                if (ReferenceEquals(Current.Game, loadFrom))
                {
                    return;
                }
                loadFrom = null;
                LastLoadSeconds = loadClock.Elapsed.TotalSeconds;
                waitFrames = 60;
                ticksAfterLoad = Find.TickManager.TicksGame;
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                Out($"new game after load: map {Find.CurrentMap} size {Find.CurrentMap.Size}");
            }
            CxGhostFrame();
            try
            {
                Step(Find.CurrentMap);
            }
            catch (Exception e)
            {
                Result("exception", false, e.ToString());
                Finish();
            }
        }

        public static void OnGUI()
        {
            if (Active)
            {
                LosGui();
                HsGui();
            }
            if (Active && guiAction != null && Event.current.type == EventType.Repaint)
            {
                Action act = guiAction;
                guiAction = null;
                Rand.PushState(FixtureSeed(mode + "_gui_" + stage));
                try
                {
                    act();
                }
                finally
                {
                    Rand.PopState();
                }
            }
            if (!Active || pendingLoad == null || Event.current.type != EventType.Repaint)
            {
                return;
            }
            string name = pendingLoad;
            loadFrom = Current.Game;
            pendingLoad = null;
            loadClock.Restart();
            Out("loading " + name);
            GameDataSaveLoader.LoadGame(name);
        }

        private static void Wait(int frames, string next)
        {
            waitFrames = frames;
            stage = next;
        }

        private static void Step(Map map)
        {
            if (pendingShot != null)
            {
                if (!File.Exists(pendingShot) || new FileInfo(pendingShot).Length == 0)
                {
                    if (Time.frameCount - pendingSince > 600)
                    {
                        Result("screenshot", false, "never written: " + pendingShot);
                        pendingShot = null;
                    }
                    return;
                }
                Info("screenshot " + pendingShot + " " + new FileInfo(pendingShot).Length + " bytes");
                pendingShot = null;
            }
            if (waitFrames > 0)
            {
                waitFrames--;
                return;
            }
            if (realTimeNext != null)
            {
                if (Time.realtimeSinceStartup < realTimeUntil)
                {
                    return;
                }
                stage = realTimeNext;
                realTimeNext = null;
            }
            if (ticksLeft > 0)
            {
                DoTicks(map);
                return;
            }
            if (stage != seededStage)
            {
                seededStage = stage;
                seededStageRuns = 0;
                if (SeedDebug)
                {
                    // (-projectzseeddebug: where two runs part, stage by stage)
                    Out($"SEEDDEBUG {stage} tick {Find.TickManager.TicksGame} pawns {StableHash(string.Join(";", map.mapPawns.AllPawnsSpawned.Select(p => p.ThingID + p.Position).OrderBy(s => s, StringComparer.Ordinal))):x8} things {map.listerThings.AllThings.Count(t => t.def.category != ThingCategory.Mote)} rand {RandPeek():x8}");
                }
            }
            Rand.PushState(FixtureSeed(mode + "_stage_" + stage) + seededStageRuns++ * SeedStride);
            try
            {
                StepStage(map);
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void StepStage(Map map)
        {
            if (stage.StartsWith("b_"))
            {
                StepM1b(map);
                return;
            }
            if (stage.StartsWith("c_"))
            {
                StepM1c(map);
                return;
            }
            if (stage.StartsWith("d_"))
            {
                StepM1c2(map);
                return;
            }
            if (stage.StartsWith("w_") || stage.StartsWith("x_") || stage.StartsWith("r_"))
            {
                StepStairwell(map);
                return;
            }
            if (stage.StartsWith("u_"))
            {
                StepFloorUI(map);
                return;
            }
            if (stage.StartsWith("s_"))
            {
                StepStairs(map);
                return;
            }
            if (stage.StartsWith("l_"))
            {
                StepLight(map);
                return;
            }
            if (stage.StartsWith("ps_"))
            {
                StepPathSave(map);
                return;
            }
            if (stage.StartsWith("v_"))
            {
                StepSave(map);
                return;
            }
            if (stage.StartsWith("r2_"))
            {
                StepRouter2(map);
                return;
            }
            if (stage.StartsWith("rx_"))
            {
                StepRouterFix(map);
                return;
            }
            if (stage.StartsWith("dk_"))
            {
                StepDeckKin(map);
                return;
            }
            if (stage.StartsWith("rl_"))
            {
                StepRaidLadders(map);
                return;
            }
            if (stage.StartsWith("ap_"))
            {
                StepAimPie(map);
                return;
            }
            if (stage.StartsWith("bm_"))
            {
                StepBeamAim(map);
                return;
            }
            if (stage.StartsWith("al_"))
            {
                StepAnimalLadders(map);
                return;
            }
            if (stage.StartsWith("ld_"))
            {
                StepLadders(map);
                return;
            }
            if (stage.StartsWith("hl_"))
            {
                StepSlabHole(map);
                return;
            }
            if (stage.StartsWith("dg_"))
            {
                StepSlabDrag(map);
                return;
            }
            if (stage.StartsWith("fo_"))
            {
                StepSlabForce(map);
                return;
            }
            if (stage.StartsWith("ft_"))
            {
                StepFloorStall(map);
                return;
            }
            if (stage.StartsWith("at_"))
            {
                StepAtrium(map);
                return;
            }
            if (stage.StartsWith("et_"))
            {
                StepElevTop(map);
                return;
            }
            if (stage.StartsWith("el_"))
            {
                StepElevator(map);
                return;
            }
            if (stage.StartsWith("cx_"))
            {
                StepCustomLadders(map);
                return;
            }
            if (stage.StartsWith("sg_"))
            {
                StepStairApi(map);
                return;
            }
            if (stage.StartsWith("fp_"))
            {
                StepFloorPlan(map);
                return;
            }
            if (stage.StartsWith("lm_"))
            {
                StepLiftModels(map);
                return;
            }
            if (stage.StartsWith("os_"))
            {
                StepOldStairs(map);
                return;
            }
            if (stage.StartsWith("s4_"))
            {
                StepStairs4(map);
                return;
            }
            if (stage.StartsWith("mr_"))
            {
                StepMechRange(map);
                return;
            }
            if (stage.StartsWith("gr_"))
            {
                StepGameRange(map);
                return;
            }
            if (stage.StartsWith("br_"))
            {
                StepBillRadius(map);
                return;
            }
            if (stage.StartsWith("d3_"))
            {
                StepDist3D(map);
                return;
            }
            if (stage.StartsWith("sc_"))
            {
                StepSmartCon(map);
                return;
            }
            if (stage.StartsWith("z3_"))
            {
                StepScope3D(map);
                return;
            }
            if (stage.StartsWith("p6_"))
            {
                StepApi6(map);
                return;
            }
            if (stage.StartsWith("rp_"))
            {
                StepRouterPerf(map);
                return;
            }
            if (stage.StartsWith("k_"))
            {
                StepDeadEnd(map);
                return;
            }
            if (stage.StartsWith("z_"))
            {
                StepSlabRemove(map);
                return;
            }
            if (stage.StartsWith("q_"))
            {
                StepStairColour(map);
                return;
            }
            if (stage.StartsWith("sw_"))
            {
                StepSlabReplace(map);
                return;
            }
            if (stage.StartsWith("p_"))
            {
                StepSlabStuff(map);
                return;
            }
            if (stage.StartsWith("t_"))
            {
                StepThick(map);
                return;
            }
            if (stage.StartsWith("a_"))
            {
                // (each stage's own code under a fixed random state: the same finder samples, raids and pods every run)
                // and its ticks seeded tick by tick
                Rand.PushState(FixtureSeed("drops_" + stage));
                SeedTicks("drops_ticks_" + stage);
                try
                {
                    StepDrops(map);
                }
                finally
                {
                    Rand.PopState();
                    nextTickSeed = null;
                }
                return;
            }
            if (stage.StartsWith("o_"))
            {
                StepQoL1(map);
                return;
            }
            if (stage.StartsWith("hs_"))
            {
                StepHudSlot(map);
                return;
            }
            if (stage.StartsWith("y_"))
            {
                StepBugs4(map);
                return;
            }
            if (stage.StartsWith("wh_"))
            {
                StepWallHeight(map);
                return;
            }
            if (stage.StartsWith("sy_"))
            {
                StepStoreyHeight(map);
                return;
            }
            if (stage.StartsWith("wa_"))
            {
                StepWarmupAim(map);
                return;
            }
            if (stage.StartsWith("aw_"))
            {
                StepAnimalArea(map);
                return;
            }
            if (stage.StartsWith("e_"))
            {
                StepSpace(map);
                return;
            }
            if (stage.StartsWith("n_"))
            {
                StepPower(map);
                return;
            }
            if (stage.StartsWith("pf_"))
            {
                StepPowerFloors(map);
                return;
            }
            if (stage.StartsWith("m228_"))
            {
                StepM228(map);
                return;
            }
            if (stage.StartsWith("j_"))
            {
                StepRiser(map);
                return;
            }
            if (stage.StartsWith("sh_"))
            {
                StepShuttles(map);
                return;
            }
            if (stage.StartsWith("gl_"))
            {
                StepGravLand(map);
                return;
            }
            if (stage.StartsWith("sd_"))
            {
                StepShipDeck(map);
                return;
            }
            if (stage.StartsWith("ss_"))
            {
                StepShipSet(map);
                return;
            }
            if (stage.StartsWith("sr_"))
            {
                StepShipRange(map);
                return;
            }
            if (stage.StartsWith("om_"))
            {
                StepOtherMods(map);
                return;
            }
            if (stage.StartsWith("sf_"))
            {
                StepShipFly(map);
                return;
            }
            if (stage.StartsWith("sp_"))
            {
                StepShipStairs(map);
                return;
            }
            if (stage.StartsWith("ya_"))
            {
                StepShipRoofAtrium(map);
                return;
            }
            if (stage.StartsWith("hd_"))
            {
                StepShipDump(map);
                return;
            }
            if (stage.StartsWith("hu_"))
            {
                StepShipHull(map);
                return;
            }
            if (stage.StartsWith("sq_"))
            {
                StepShipFloors(map);
                return;
            }
            if (stage.StartsWith("xd_"))
            {
                // (reprodrops: each stage under a fixed random state; fires and ticks seeded per run inside)
                Rand.PushState(FixtureSeed("reprodrops_" + stage));
                try
                {
                    if (!StepReproDropsScene(map))
                    {
                        StepReproDrops(map);
                    }
                }
                finally
                {
                    Rand.PopState();
                }
                return;
            }
            if (stage.StartsWith("sk_"))
            {
                StepSkyDrop(map);
                return;
            }
            if (stage.StartsWith("ds_"))
            {
                StepDebrisStale(map);
                return;
            }
            if (stage.StartsWith("db_"))
            {
                StepDebris(map);
                return;
            }
            if (stage.StartsWith("sx_"))
            {
                StepStrikes(map);
                return;
            }
            if (stage.StartsWith("fw_"))
            {
                StepFireFloors(map);
                return;
            }
            if (stage.StartsWith("ar_"))
            {
                StepSlabArmor(map);
                return;
            }
            if (stage.StartsWith("ex_"))
            {
                StepExplode(map);
                return;
            }
            if (stage.StartsWith("fa_"))
            {
                StepFacility(map);
                return;
            }
            if (stage.StartsWith("vo_") || stage.StartsWith("vf_") || stage.StartsWith("vs_") || stage.StartsWith("vl_") || stage.StartsWith("vp_") || stage.StartsWith("cr_"))
            {
                StepVoid(map);
                return;
            }
            if (stage.StartsWith("jp_"))
            {
                StepJump(map);
                return;
            }
            if (stage.StartsWith("jd_"))
            {
                StepJumpDiag(map);
                return;
            }
            if (stage.StartsWith("lj_"))
            {
                StepLocustJump(map);
                return;
            }
            if (stage.StartsWith("fj_"))
            {
                StepFlyJump(map);
                return;
            }
            if (stage.StartsWith("dm_"))
            {
                StepDirectMiss(map);
                return;
            }
            if (stage.StartsWith("wm_"))
            {
                StepWildMiss(map);
                return;
            }
            if (stage.StartsWith("i_"))
            {
                StepBulletPitch(map);
                return;
            }
            if (stage.StartsWith("fz_"))
            {
                StepFlame(map);
                return;
            }
            if (stage.StartsWith("ae_"))
            {
                StepAimEdge(map);
                return;
            }
            if (stage.StartsWith("se_"))
            {
                StepStairsReentry(map);
                return;
            }
            if (stage.StartsWith("hn_"))
            {
                StepHuntLoop(map);
                return;
            }
            if (stage.StartsWith("g_"))
            {
                StepRange(map);
                return;
            }
            if (stage.StartsWith("m_"))
            {
                StepLean(map);
                return;
            }
            if (stage.StartsWith("f_"))
            {
                StepWorldFloors(map);
                return;
            }
            if (stage.StartsWith("pk_"))
            {
                StepPeek(map);
                return;
            }
            if (stage.StartsWith("h_"))
            {
                StepTallTower(map);
                return;
            }
            if (stage.StartsWith("mm_"))
            {
                StepMinimap(map);
                return;
            }
            if (stage.StartsWith("lv_"))
            {
                StepShownLv(map);
                return;
            }
            if (stage.StartsWith("tm_"))
            {
                StepTallMtn(map);
                return;
            }
            if (stage.StartsWith("rd_"))
            {
                StepRadial(map);
                return;
            }
            if (stage.StartsWith("gv_"))
            {
                StepGravity(map);
                return;
            }
            if (stage.StartsWith("fd_"))
            {
                StepFinders(map);
                return;
            }
            if (stage.StartsWith("rt_"))
            {
                StepRockTop(map);
                return;
            }
            if (stage.StartsWith("mb_"))
            {
                StepMineBody(map);
                return;
            }
            if (stage.StartsWith("mk_"))
            {
                StepMineTint(map);
                return;
            }
            if (stage.StartsWith("rf_"))
            {
                StepReachFog(map);
                return;
            }
            if (stage.StartsWith("hf_"))
            {
                StepHoleFog(map);
                return;
            }
            if (stage.StartsWith("tk_"))
            {
                StepThickRock(map);
                return;
            }
            if (stage.StartsWith("ot_"))
            {
                StepOutcropTop(map);
                return;
            }
            if (stage.StartsWith("md_"))
            {
                StepMineDown(map);
                return;
            }
            if (stage.StartsWith("sa_"))
            {
                StepStepAside(map);
                return;
            }
            if (stage.StartsWith("ma_"))
            {
                StepMineAbove2(map);
                return;
            }
            if (stage.StartsWith("mu_"))
            {
                StepMineUp(map);
                return;
            }
            if (stage.StartsWith("ms_"))
            {
                StepMtnSlab(map);
                return;
            }
            if (stage.StartsWith("xr_"))
            {
                StepXray(map);
                return;
            }
            if (stage.StartsWith("fg_"))
            {
                // (each stage's code under a fixed random state, its ticks seeded tick by tick: the same flows every run)
                Rand.PushState(FixtureSeed("tallfog_" + stage));
                SeedTicks("tallfog_ticks_" + stage);
                try
                {
                    StepTallFog(map);
                }
                finally
                {
                    Rand.PopState();
                    nextTickSeed = null;
                }
                return;
            }
            if (stage.StartsWith("mt_"))
            {
                StepMtn(map);
                return;
            }
            if (stage.StartsWith("k4_"))
            {
                StepChecks4(map);
                return;
            }
            if (stage.StartsWith("k4b_"))
            {
                StepChecks4b(map);
                return;
            }
            if (stage.StartsWith("oa_"))
            {
                StepAirSkip(map);
                return;
            }
            if (stage.StartsWith("gx_"))
            {
                StepShrinkGrid(map);
                return;
            }
            if (stage.StartsWith("hz_"))
            {
                StepHiddenShadow(map);
                return;
            }
            switch (stage)
            {
                case "start":
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                    if (!IsoRimBridge.HarnessSeed.HasValue)
                    {
                        Log.Warning("[ProjectZ test] no harness seed (-isorimseed=N, IsoRim Api 72): the world, its frames and ticks are not fixed, two runs may differ");
                    }
                    Info($"seeds: harness seed {(IsoRimBridge.HarnessSeed.HasValue ? IsoRimBridge.HarnessSeed + " (-isorimseed: world, tile and colonists fixed)" : "none, world random")}; "
                        + $"fixture seed {FixtureSeedBase} ({(SeedArg.HasValue ? "-projectzseed" : IsoRimBridge.HarnessSeed.HasValue ? "the harness seed" : "DefaultSeed")})");
                    // (the game has not ticked yet: IsoRim pauses a harness quick test before its first tick; a seeded tick
                    // first, as a game a player plays has always ticked: StartTicksCount)
                    startNext = mode == "plain" ? "plain_save" : mode == "save" ? "v_load" : mode == "pathsave" ? "ps_load" : mode == "voidload" ? "vl_load" : mode == "slabold" ? "p_oldload" : mode == "worldfloors" ? "f_start" : mode == "tallmtn" ? "tm_setup" : mode == "rocktop" ? "rt_setup" : mode == "tallfog" ? "fg_setup" : mode == "minebody" ? "mb_setup" : mode == "xray" ? "xr_setup" : mode == "minetint" ? "mk_setup" : mode == "mineup" ? "mu_setup" : mode == "outcroptop" ? "ot_setup" : mode == "thickrock" ? (GenCommandLine.CommandLineArgPassed("projectztkold") ? "tk_old_load" : "tk_setup") : mode == "minedown" ? "md_setup" : mode == "stepaside" ? "sa_setup" : mode == "mineabove2" ? "ma_setup" : mode == "holefog" ? "hf_setup" : mode == "reachfog" ? "rf_setup" : mode == "mtnslab" ? "ms_setup" : mode.StartsWith("radial") ? "rd_start" : mode.StartsWith("gravity") ? "gv_start" : mode == "shrinkgrid" ? "gx_start" : "gencheck";
                    StartTicks(StartTicksCount, "start_wait");
                    break;
                case "start_wait":
                    Wait(30, startNext);
                    break;

                // ---- plain: a save made "before the addon": no annex, no AnnexMapComponent node
                case "plain_save":
                {
                    AnnexMapComponent comp = map.GetComponent<AnnexMapComponent>();
                    Result("plain map has no annex", !ProjectZ.HasAnnex(map) && comp != null && comp.floors <= 1, $"size {map.Size}");
                    map.components.Remove(comp);
                    // and no per-game floors either (WorldFloorsComponent): migrated to 1 when loaded
                    Find.World.components.Remove(WorldFloors.Comp);
                    ProjectZ.Invalidate();
                    StartTicks(600, "plain_save2");
                    break;
                }
                case "plain_save2":
                    GameDataSaveLoader.SaveGame("pz_plain");
                    Result("saved pz_plain", File.Exists(GenFilePaths.FilePathForSavedGame("pz_plain")), GenFilePaths.FilePathForSavedGame("pz_plain"));
                    Finish();
                    break;

                // ---- main / gen
                case "gencheck":
                    if (!((mode == "locustjump" || mode == "powerfloors1" || mode == "stairapi" || mode == "floorplan" || mode == "smartcon" || mode == "warmupaim" || mode == "animalarea" || mode == "wildmiss") && FloorsOverride == 1))   // (locustjump, powerfloors1, stairapi, floorplan, smartcon, warmupaim, animalarea, wildmiss without floors: no annex to check)
                    {
                        GenCheck(map, "after generation");
                        FogLidCheck("after generation");
                        FinderStats(map);
                    }
                    if (mode == "m1b")
                    {
                        stage = "b_setup";
                    }
                    else if (mode == "m1c")
                    {
                        stage = "c_setup";
                    }
                    else if (mode == "m1c2")
                    {
                        stage = "d_setup";
                    }
                    else if (mode == "stairs" || mode == "floorui" || mode == "minimap")
                    {
                        stage = "s_setup";
                    }
                    else if (mode == "router2")
                    {
                        stage = "r2_setup";
                    }
                    else if (mode == "deckkin")
                    {
                        stage = "dk_setup";
                    }
                    else if (mode == "routerfix")
                    {
                        stage = "rx_setup";
                    }
                    else if (mode == "raidladders")
                    {
                        stage = "rl_setup";
                    }
                    else if (mode == "aimpie")
                    {
                        stage = "ap_setup";
                    }
                    else if (mode == "beamaim")
                    {
                        stage = "bm_setup";
                    }
                    else if (mode == "animalladders")
                    {
                        stage = "al_setup";
                    }
                    else if (mode == "ladders" || mode == "ladderpose")
                    {
                        stage = "ld_setup";
                    }
                    else if (mode == "atrium")
                    {
                        stage = "at_setup";
                    }
                    else if (mode == "slabhole")
                    {
                        stage = "hl_setup";
                    }
                    else if (mode == "slabdrag")
                    {
                        stage = "dg_setup";
                    }
                    else if (mode == "slabforce")
                    {
                        stage = "fo_setup";
                    }
                    else if (mode == "floorstall")
                    {
                        stage = "ft_setup";
                    }
                    else if (mode == "elevtop")
                    {
                        stage = "et_setup";
                    }
                    else if (mode == "elevator")
                    {
                        stage = "el_setup";
                    }
                    else if (mode == "customladders")
                    {
                        stage = "cx_setup";
                    }
                    else if (mode == "stairapi")
                    {
                        stage = "sg_setup";
                    }
                    else if (mode == "floorplan")
                    {
                        stage = "fp_setup";
                    }
                    else if (mode == "liftmodels")
                    {
                        stage = "lm_setup";
                    }
                    else if (mode == "oldstairs")
                    {
                        stage = "os_setup";
                    }
                    else if (mode == "stairs4")
                    {
                        stage = "s4_setup";
                    }
                    else if (mode == "mechrange")
                    {
                        stage = "mr_setup";
                    }
                    else if (mode == "gamerange")
                    {
                        stage = "gr_setup";
                    }
                    else if (mode == "billradius")
                    {
                        stage = "br_setup";
                    }
                    else if (mode == "dist3d")
                    {
                        stage = "d3_setup";
                    }
                    else if (mode == "smartcon")
                    {
                        stage = "sc_setup";
                    }
                    else if (mode == "parts")
                    {
                        stage = "p6_parts";
                    }
                    else if (mode == "api6")
                    {
                        stage = "p6_setup";
                    }
                    else if (mode == "scope3d")
                    {
                        stage = "z3_setup";
                    }
                    else if (mode == "failsoft")
                    {
                        StepFailSoftChecks();
                        Finish();
                    }
                    else if (mode == "routerperf")
                    {
                        stage = "rp_setup";
                    }
                    else if (mode == "deadend")
                    {
                        stage = "k_setup";
                    }
                    else if (mode == "slabremove")
                    {
                        stage = "z_setup";
                    }
                    else if (mode == "wallheight")
                    {
                        stage = "wh_setup";
                    }
                    else if (mode == "storeyheight")
                    {
                        stage = "sy_setup";
                    }
                    else if (mode == "warmupaim")
                    {
                        stage = "wa_setup";
                    }
                    else if (mode == "animalarea")
                    {
                        stage = "aw_setup";
                    }
                    else if (mode == "staircolour")
                    {
                        stage = "q_setup";
                    }
                    else if (mode == "slabreplace")
                    {
                        stage = "sw_setup";
                    }
                    else if (mode == "slabstuff")
                    {
                        stage = "p_setup";
                    }
                    else if (mode == "thick")
                    {
                        stage = "t_setup";
                    }
                    else if (mode == "drops")
                    {
                        stage = "a_setup";
                    }
                    else if (mode == "finders")
                    {
                        stage = "fd_setup";
                    }
                    else if (mode == "checks4")
                    {
                        stage = "k4_setup";
                    }
                    else if (mode == "checks4b")
                    {
                        stage = "k4b_setup";
                    }
                    else if (mode == "qol1")
                    {
                        stage = "o_setup";
                    }
                    else if (mode == "shownlv")
                    {
                        stage = "lv_setup";
                    }
                    else if (mode == "hudslot")
                    {
                        stage = "hs_setup";
                    }
                    else if (mode == "bugs4")
                    {
                        stage = "y_setup";
                    }
                    else if (mode == "peek")
                    {
                        stage = "pk_setup";
                    }
                    else if (mode == "talltower")
                    {
                        stage = "h_setup";
                    }
                    else if (mode == "airskip")
                    {
                        stage = "oa_setup";
                    }
                    else if (mode == "hiddenshadow")
                    {
                        stage = "hz_setup";
                    }
                    else if (mode == "space")
                    {
                        stage = "e_setup";
                    }
                    else if (mode == "power")
                    {
                        stage = "n_setup";
                    }
                    else if (mode == "powerfloors" || mode == "powerfloors1")
                    {
                        stage = "pf_setup";
                    }
                    else if (mode == "m228")
                    {
                        stage = "m228_setup";
                    }
                    else if (mode == "riser")
                    {
                        stage = "j_setup";
                    }
                    else if (mode == "gravland")
                    {
                        stage = "gl_setup";
                    }
                    else if (mode == "shipdeck")
                    {
                        stage = "sd_setup";
                    }
                    else if (mode == "shipset")
                    {
                        stage = "ss_setup";
                    }
                    else if (mode == "shiprange")
                    {
                        stage = "sr_setup";
                    }
                    else if (mode == "othermods")
                    {
                        stage = "om_setup";
                    }
                    else if (mode == "shipfly")
                    {
                        stage = "sf_setup";
                    }
                    else if (mode == "shipstairs")
                    {
                        stage = "sp_setup";
                    }
                    else if (mode == "shiproofatrium")
                    {
                        stage = "ya_setup";
                    }
                    else if (mode == "shipdump")
                    {
                        stage = "hd_setup";
                    }
                    else if (mode == "shiphull")
                    {
                        stage = "hu_setup";
                    }
                    else if (mode == "shipfloors")
                    {
                        stage = "sq_setup";
                    }
                    else if (mode == "reprodrops")
                    {
                        stage = "xd_setup";
                    }
                    else if (mode == "skydrop")
                    {
                        stage = "sk_setup";
                    }
                    else if (mode == "debris")
                    {
                        stage = "db_setup";
                    }
                    else if (mode == "debrisstale")
                    {
                        stage = "ds_setup";
                    }
                    else if (mode == "shuttles")
                    {
                        stage = "sh_setup";
                    }
                    else if (mode == "jump")
                    {
                        stage = "jp_setup";
                    }
                    else if (mode == "jumpdiag")
                    {
                        stage = "jd_setup";
                    }
                    else if (mode == "locustjump")
                    {
                        stage = "lj_setup";
                    }
                    else if (mode == "flyjump")
                    {
                        stage = "fj_setup";
                    }
                    else if (mode == "explode")
                    {
                        stage = "ex_setup";
                    }
                    else if (mode == "strikes")
                    {
                        stage = "sx_setup";
                    }
                    else if (mode == "firefloors" || mode == "firefloors1")
                    {
                        stage = "fw_setup";
                    }
                    else if (mode == "slabarmor")
                    {
                        stage = "ar_setup";
                    }
                    else if (mode == "facility")
                    {
                        stage = "fa_setup";
                    }
                    else if (mode == "void" || mode == "voidfire" || mode == "voidsave" || mode == "voidperf" || mode == "crush")
                    {
                        stage = mode == "void" ? "vo_setup" : mode == "voidfire" ? "vf_setup" : mode == "voidsave" ? "vs_setup" : mode == "voidperf" ? "vp_setup" : "cr_setup";
                    }
                    else if (mode == "directmiss")
                    {
                        stage = "dm_setup";
                    }
                    else if (mode == "wildmiss")
                    {
                        stage = "wm_setup";
                    }
                    else if (mode == "bulletpitch")
                    {
                        stage = "i_setup";
                    }
                    else if (mode == "flamediag" || mode == "aimfloor")
                    {
                        stage = "fz_setup";
                    }
                    else if (mode == "aimedge")
                    {
                        stage = "ae_setup";
                    }
                    else if (mode == "stairsreentry")
                    {
                        stage = "se_setup";
                    }
                    else if (mode == "huntloop")
                    {
                        stage = "hn_setup";
                    }
                    else if (mode == "range")
                    {
                        stage = "g_setup";
                    }
                    else if (mode == "los3d" || mode == "finalsay" || mode == "lobbed")
                    {
                        stage = "m_setup";
                    }
                    else if (mode == "light")
                    {
                        stage = "l_setup";
                    }
                    else if (mode == "mtn")
                    {
                        stage = "mt_setup";
                    }
                    else if (mode == "raids")
                    {
                        FireIncidents(map, raidsOnly: true);
                        Finish();
                    }
                    else if (mode == "gen")
                    {
                        // D3: temporary maps get the annex too.
                        // D3: temporary maps get the annex too. Generate an enemy settlement's map (its own genSteps).
                        Settlement s = Find.WorldObjects.Settlements.Where(x => x.Faction != null && !x.Faction.IsPlayer && !x.HasMap && x.Tile.Layer == map.Tile.Layer).OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(x.Tile, map.Tile)).FirstOrDefault();
                        if (s == null)
                        {
                            Result("temporary map", false, "no settlement found");
                        }
                        else
                        {
                            Map temp = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, null);
                            Info($"temporary map: {s.Label} ({s.Faction?.Name}), generator {temp.generatorDef?.defName}, size {temp.Size}");
                            GenCheck(temp, "temporary map");
                            FinderStats(temp);
                        }
                        StartTicks(2500, "shot");
                    }
                    else
                    {
                        stage = "incidents";
                    }
                    break;
                case "incidents":
                    AnnexWatch.Reset();
                    FireIncidents(map);
                    StartTicks(2500, "incidents_check");
                    break;
                case "incidents_check":
                    WatchCheck(map, "incidents (+2500 ticks)");
                    StartTicks(Mathf.RoundToInt(days * GenDate.TicksPerDay), "ff_check");
                    clock.Restart();
                    break;
                case "ff_check":
                    Info($"fast-forward {days} days: {ticksTotal} ticks in {clock.Elapsed.TotalSeconds:0.0}s");
                    WatchCheck(map, $"fast-forward {days} days");
                    GenCheck(map, $"after {days} days");
                    stage = "camera";
                    break;
                case "camera":
                    Find.CameraDriver.SetRootPosAndSize(new Vector3(map.Size.x / 2f, 0f, map.Size.z - 3f), 20f);
                    Wait(5, "camera_check");
                    break;
                case "camera_check":
                {
                    Vector3 pos = Traverse.Create(Find.CameraDriver).Field("rootPos").GetValue<Vector3>();
                    int gz = ProjectZ.GroundZ(map);
                    Result("camera clamp", !ProjectZ.HasAnnex(map) || pos.z <= gz - 2f + 0.01f, $"asked z {map.Size.z - 3}, camera z {pos.z:0.0}, ground rows {gz}");
                    stage = "shot";
                    break;
                }
                case "shot":
                {
                    CameraDriver_Update_Patch.AllowAnnexView = true;
                    Find.UIRoot.screenshotMode.Active = true;
                    Find.CameraDriver.config.sizeRange.max = 400f;
                    float size = Mathf.Max(map.Size.z / 2f + 4f, map.Size.x / 2f / Mathf.Max(0.5f, (float)UI.screenWidth / UI.screenHeight) + 4f);
                    Find.CameraDriver.SetRootPosAndSize(new Vector3(map.Size.x / 2f, 0f, map.Size.z / 2f), size);
                    Wait(20, "shot_take");
                    break;
                }
                case "shot_take":
                    Capture(mode == "gen" ? "gen_overview" : "m1a_overview");
                    stage = "shot_done";
                    break;
                case "shot_done":
                    CameraDriver_Update_Patch.AllowAnnexView = false;
                    Find.UIRoot.screenshotMode.Active = false;
                    if (mode == "gen")
                    {
                        WatchCheck(map, "2500 ticks");
                        Finish();
                    }
                    else
                    {
                        stage = "save";
                    }
                    break;
                case "save":
                    savedTicks = Find.TickManager.TicksGame;
                    GameDataSaveLoader.SaveGame("pz_annex");
                    Result("saved pz_annex", File.Exists(GenFilePaths.FilePathForSavedGame("pz_annex")), "");
                    stage = "load_annex";
                    pendingLoad = "pz_annex";
                    break;
                case "load_annex":
                    Info("reloaded pz_annex");
                    Result("reload: same game", Math.Abs(ticksAfterLoad - savedTicks) <= 10, $"ticks on load {ticksAfterLoad} vs saved {savedTicks}");
                    GenCheck(map, "after reload");
                    AnnexWatch.Reset();
                    StartTicks(2500, "load_annex2");
                    break;
                case "load_annex2":
                    WatchCheck(map, "reloaded save +2500 ticks");
                    if (File.Exists(GenFilePaths.FilePathForSavedGame("pz_plain")))
                    {
                        stage = "load_plain";
                        pendingLoad = "pz_plain";
                    }
                    else
                    {
                        Result("plain save present", false, "run mode plain first");
                        Finish();
                    }
                    break;
                case "load_plain":
                    PlainCheck(map);
                    Info($"plain save loaded at game tick {Find.TickManager.TicksGame}");
                    AnnexWatch.Reset();
                    StartTicks(2500, "load_plain2");
                    break;
                case "load_plain2":
                    Info($"plain save +2500 ticks: {AnnexWatch.Spawns} spawns, game tick now {Find.TickManager.TicksGame}, pawns {map.mapPawns.AllPawnsSpawnedCount}");
                    Result("plain save still has no annex", !ProjectZ.HasAnnex(map), $"size {map.Size}");
                    Finish();
                    break;
            }
        }

        private static int savedTicks;
        private static int ticksAfterLoad;

        // Seeded ticks (every StartTicks / TickUntil; SeedTicks before it names the run's seed): every tick of that run under
        // its own random state (the run's seed + the tick's index), so the game's randomness does not depend on how many
        // ticks a frame takes.
        private static int tickSeed;
        private static int? nextTickSeed;

        private static void SeedTicks(string name)
        {
            nextTickSeed = FixtureSeed(name);
        }

        private static void StartTicks(int n, string next)
        {
            ticksLeft = n;
            ticksTotal = n;
            stage = next;
            // (every run of ticks seeded tick by tick: by SeedTicks' name, else by this mode, the next stage and the run's
            // index; the same ticks every run however many a frame takes)
            tickSeed = nextTickSeed ?? FixtureSeed($"{mode}_ticks_{next}_{tickRuns}");
            tickRuns++;
            nextTickSeed = null;
        }

        // Ticks of a run per frame: a fixed count, not a time budget, so what happens once a frame between them (the drawing:
        // where a shot is first drawn from, a pawn's drawn position and facing; the reach fog's batched run) falls on the same
        // ticks every run.
        private const int TicksPerFrame = 500;

        // One real game tick inside a stage, outside the tick runs, seeded by its name: what a fixture just built is then
        // seen by the game's once-a-tick caches (vanilla PathFinderMapData gathers the path data at most once a tick), as it
        // is in play. The runs' count (their default seed names) stays as it was; everything after runs one game tick later
        // than without it, the same every run.
        private static void TickOnce(Map map, string name)
        {
            Rand.PushState(FixtureSeed(name));
            try
            {
                TickManager tm = Find.TickManager;
                tm.DoSingleTick();
                if (SeedDebug)
                {
                    Out($"TICKDEBUG {tm.TicksGame} {SeedDebugState(map)} (TickOnce {name})");
                }
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void DoTicks(Map map)
        {
            TickManager tm = Find.TickManager;
            int frameTicks = 0;
            while (ticksLeft > 0 && frameTicks++ < TicksPerFrame)
            {
                bool met = false;
                Rand.PushState(tickSeed + (ticksTotal - ticksLeft) * SeedStride);
                try
                {
                    tm.DoSingleTick();
                    ticksLeft--;
                    if (SeedDebug)
                    {
                        Out($"TICKDEBUG {tm.TicksGame} {SeedDebugState(map)}");
                    }
                    if (tickWatch != null && (ticksTotal - ticksLeft) % watchEvery == 0)
                    {
                        TickHook(map);
                        met = tickWatch();
                    }
                }
                finally
                {
                    Rand.PopState();
                }
                if (met)
                {
                    Out($"  condition met after {ticksTotal - ticksLeft} of {ticksTotal} ticks");
                    ticksTotal -= ticksLeft;
                    ticksLeft = 0;
                    break;
                }
                if ((ticksTotal - ticksLeft) % 15000 == 0)
                {
                    Out($"  tick {ticksTotal - ticksLeft}/{ticksTotal} (game day {GenDate.DaysPassedFloat:0.00}), pawns {map.mapPawns.AllPawnsSpawnedCount}, annex spawns so far {AnnexWatch.AnnexSpawns}");
                }
            }
        }

        private static void Capture(string name)
        {
            string path = Path.Combine(outDir, name + ".png");
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            ScreenCapture.CaptureScreenshot(path);
            pendingShot = path;
            pendingSince = Time.frameCount;
        }

        private static void Finish()
        {
            stage = "done";
            // The run's results first: nothing after them (putting options back, the probe's file) may lose the run.
            try
            {
                if (BandRadial.AnyAnnex)
                {
                    // (every mode on a map with floors: what gravity did, e.g. gravship landings in shipfly / shipstack)
                    results.Add("INFO gravity counters: " + Gravity.Counters);
                }
                results.Add($"SUMMARY fails={fails} errors={errors} warnings={warnings}");
                Out($"SUMMARY fails={fails} errors={errors} warnings={warnings}");
                File.WriteAllLines(Path.Combine(outDir, "results.txt"), results);
                File.WriteAllText(Path.Combine(outDir, "done.txt"), DateTime.Now.ToString("o") + $" fails={fails} errors={errors}");
            }
            catch (Exception e)
            {
                Out("write failed: " + e);
            }
            finally
            {
                RestoreOptions();   // (each restore catches its own failure)
                try
                {
                    RandFlush();
                }
                catch (Exception e)
                {
                    Out("random probe flush failed: " + e.Message);
                }
                Root.Shutdown();
            }
        }

        // ------------------------------------------------------------------ checks

        private static void GenCheck(Map map, string when)
        {
            AnnexMapComponent a = ProjectZ.Annex(map);
            int floors = FloorsOverride > 0 ? FloorsOverride : ProjectZ.FloorsForNewMaps;
            if (a == null)
            {
                Result("annex present " + when, false, $"map {map.Size} has no annex");
                return;
            }
            int gz = a.groundZ;
            int sx = map.Size.x;
            Result("map size " + when, map.Size.z == a.floors * a.stride && a.stride % 17 == 0 && a.stride > gz && a.floors == floors,
                $"size {map.Size}, ground {sx}x{gz}, stride H={a.stride}, floors {a.floors} (expected {floors}); gap rows per band {a.stride - gz}");
            int annexCells = 0, notAir = 0, things = 0, roofs = 0, fogged = 0, snow = 0, plants = 0, pawns = 0, filth = 0;
            Dictionary<string, int> thingDefs = new Dictionary<string, int>();
            for (int z = gz; z < map.Size.z; z++)
            {
                for (int x = 0; x < sx; x++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    annexCells++;
                    if (c.GetTerrain(map) != PZDefOf.PZ_OpenAir)
                    {
                        notAir++;
                    }
                    List<Thing> list = map.thingGrid.ThingsListAtFast(c);
                    for (int i = 0; i < list.Count; i++)
                    {
                        things++;
                        string k = list[i].def.defName;
                        thingDefs[k] = thingDefs.TryGetValue(k, out int n) ? n + 1 : 1;
                        if (list[i] is Plant)
                        {
                            plants++;
                        }
                        if (list[i] is Pawn)
                        {
                            pawns++;
                        }
                        if (list[i] is Filth)
                        {
                            filth++;
                        }
                    }
                    if (map.roofGrid.Roofed(c))
                    {
                        roofs++;
                    }
                    if (map.fogGrid.IsFogged(c))
                    {
                        fogged++;
                    }
                    if (map.snowGrid.GetDepth(c) > 0f)
                    {
                        snow++;
                    }
                }
            }
            // (a tall-mountain world fills the annex with its mountains: tallmtn checks that fill)
            Result("annex empty " + when, Mountains.On(map) || notAir == 0 && things == 0 && roofs == 0 && fogged == 0 && snow == 0,
                $"{(Mountains.On(map) ? "tall mountains (filled, not checked here); " : "")}{annexCells} annex cells: non-open-air {notAir}, things {things} (plants {plants}, pawns {pawns}, filth {filth}) {string.Join(",", thingDefs.Select(kv => kv.Key + "x" + kv.Value))}, roofed {roofs}, fogged {fogged}, snow {snow}");
            // The ground itself was generated normally, right up to its top row.
            int topAir = 0, river = 0, road = 0, water = 0;
            Dictionary<string, int> topTerrain = new Dictionary<string, int>();
            for (int x = 0; x < sx; x++)
            {
                TerrainDef t = new IntVec3(x, 0, gz - 1).GetTerrain(map);
                if (t == PZDefOf.PZ_OpenAir)
                {
                    topAir++;
                }
                topTerrain[t.defName] = topTerrain.TryGetValue(t.defName, out int n) ? n + 1 : 1;
            }
            int groundThings = 0;
            for (int z = 0; z < gz; z++)
            {
                for (int x = 0; x < sx; x++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    TerrainDef t = c.GetTerrain(map);
                    if (t.IsRiver)
                    {
                        river++;
                    }
                    if (t.IsRoad)
                    {
                        road++;
                    }
                    if (t.IsWater)
                    {
                        water++;
                    }
                    groundThings += map.thingGrid.ThingsListAtFast(c).Count;
                }
            }
            Result("ground generated to its top row " + when, topAir == 0, $"top row z={gz - 1}: {string.Join(",", topTerrain.Select(kv => kv.Key + "x" + kv.Value))}");
            Info($"ground {when}: river cells {river}, road cells {road}, water {water}, things {groundThings}, mutators {string.Join(",", map.TileInfo.Mutators.Select(m => m.defName))}, biome {map.Biome.defName}, generator {map.generatorDef?.defName}");
            Info($"floors: {string.Join("; ", Enumerable.Range(0, a.floors).Select(k => $"floor {k} rows {k * a.stride}..{k * a.stride + gz - 1}"))}");
            // predicate round trips
            IntVec3 g = new IntVec3(7, 0, gz - 1);
            IntVec3 f1 = ProjectZ.CellOnFloor(g, 1, map);
            IntVec3 gap = new IntVec3(7, 0, gz);
            bool rt = ProjectZ.FloorOf(g, map) == 0 && ProjectZ.FloorOf(f1, map) == 1 && ProjectZ.GroundCellOf(f1, map) == g && ProjectZ.FloorOf(gap, map) == -1 && !ProjectZ.GroundCellOf(gap, map).IsValid && ProjectZ.IsAnnex(gap, map) && !ProjectZ.IsAnnex(g, map)
                && (a.floors < 3 || ProjectZ.GroundCellOf(ProjectZ.CellOnFloor(g, a.floors - 1, map), map) == g) && !ProjectZ.CellOnFloor(g, a.floors, map).IsValid;
            Result("predicates", rt, $"ground {g} -> floor1 {f1}; gap {gap} floor {ProjectZ.FloorOf(gap, map)}");
            // rooms/regions: the outdoor ground region on the top row touches the map edge (counts as outdoors)
            Region topReg = null;
            for (int x = 0; x < sx && topReg == null; x++)
            {
                IntVec3 c = new IntVec3(x, 0, gz - 1);
                if (c.Standable(map))
                {
                    topReg = c.GetRegion(map);
                }
            }
            Result("top-row region touches the edge " + when, topReg == null || topReg.touchesMapEdge, topReg == null ? "no standable top-row cell" : $"{topReg} outdoors={topReg.Room?.PsychologicallyOutdoors}");
            IntVec3 voidCell = new IntVec3(sx / 2, 0, gz);
            Region voidReg = voidCell.GetRegion(map, RegionType.Set_All);
            if (VoidRule.Off)
            {
                Info($"void region at {voidCell}: {voidReg?.type} touchesMapEdge={voidReg?.touchesMapEdge} (void rule off)");
            }
            else
            {
                Result("void cell has no region (void rule) " + when, voidReg == null, $"{voidCell}: {voidReg?.type.ToString() ?? "none"}");
            }
        }

        private static void FinderStats(Map map)
        {
            const int N = 20000;
            Stat(map, "CellFinder.RandomCell", N, () => CellFinder.RandomCell(map));
            Stat(map, "CellFinderLoose.RandomCellWith(any)", N, () => CellFinderLoose.RandomCellWith(c => true, map));
            Stat(map, "CellFinder.TryFindRandomCell(any)", N, () => CellFinder.TryFindRandomCell(map, c => true, out IntVec3 r) ? r : IntVec3.Invalid);
            Stat(map, "CellFinder.RandomEdgeCell", N, () => CellFinder.RandomEdgeCell(map));
            foreach (Rot4 dir in new[] { Rot4.North, Rot4.East, Rot4.South, Rot4.West })
            {
                Stat(map, "CellFinder.RandomEdgeCell(" + dir.ToStringHuman() + ")", N / 4, () => CellFinder.RandomEdgeCell(dir, map));
            }
            Stat(map, "CellFinder.TryFindRandomEdgeCellWith(any)", N, () => CellFinder.TryFindRandomEdgeCellWith(c => true, map, 0f, out IntVec3 r) ? r : IntVec3.Invalid);
            Stat(map, "TryFindRandomEdgeCellWith(top row only)", 200, () => CellFinder.TryFindRandomEdgeCellWith(c => c.z >= ProjectZ.GroundZ(map) - 1, map, 0f, out IntVec3 r) ? r : IntVec3.Invalid, mustHitTopRow: true);
            Stat(map, "CellFinder.RandomNotEdgeCell(10)", N, () => CellFinder.RandomNotEdgeCell(10, map));
            Stat(map, "RCellFinder.TryFindRandomPawnEntryCell", 2000, () => RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 r, map, 0.2f) ? r : IntVec3.Invalid);
            Stat(map, "DropCellFinder.RandomDropSpot", 2000, () => DropCellFinder.RandomDropSpot(map));
            Stat(map, "DropCellFinder.TryFindRaidDropCenterClose", 500, () => DropCellFinder.TryFindRaidDropCenterClose(out IntVec3 r, map) ? r : IntVec3.Invalid);
            Stat(map, "DropCellFinder.FindRaidDropCenterDistant", 30, () => DropCellFinder.FindRaidDropCenterDistant(map));
            Stat(map, "lightning strike cell (RandomCellWith standable unroofed)", 2000, () => CellFinderLoose.RandomCellWith(sq => sq.Standable(map) && !map.roofGrid.Roofed(sq), map));
            Stat(map, "CellFinderLoose.TryFindSkyfallerCell(meteorite)", 300, () => CellFinderLoose.TryFindSkyfallerCell(ThingDefOf.MeteoriteIncoming, map, TerrainAffordanceDefOf.Walkable, out IntVec3 r, 10, default, -1, allowRoofedCells: true) ? r : IntVec3.Invalid);
            Stat(map, "map.cellsInRandomOrder (all cells)", 1, () => IntVec3.Invalid);
            int gz = ProjectZ.GroundZ(map);
            IntVec3 center = map.Center;
            Result("Map.Center on the ground", center.z < gz && Mathf.Abs(center.z - gz / 2) <= 1, $"center {center}, ground rows {gz}");
            bool edgeTop = new IntVec3(5, 0, gz - 1).OnEdge(map) && !new IntVec3(5, 0, gz - 2).OnEdge(map) && !new IntVec3(5, 0, gz).OnEdge(map) && !new IntVec3(0, 0, gz + 5).OnEdge(map) && new IntVec3(5, 0, gz - 1).OnEdge(map, Rot4.South) && new IntVec3(5, 0, 0).OnEdge(map, Rot4.North);
            Result("OnEdge: ground top row is the north edge, annex never", edgeTop, "");
            Result("DistanceToEdge top row", new IntVec3(50, 0, gz - 1).DistanceToEdge(map) == 0 && new IntVec3(50, 0, gz - 4).DistanceToEdge(map) == 3, $"{new IntVec3(50, 0, gz - 4).DistanceToEdge(map)}");
            int cellsInRandomOrder = map.cellsInRandomOrder.GetAll().Count;
            Result("cellsInRandomOrder covers the full map", cellsInRandomOrder == map.Area, $"{cellsInRandomOrder} of {map.Area}");
            int exitCells = 0, exitTop = 0, exitAnnex = 0;
            if (map.exitMapGrid.MapUsesExitGrid)
            {
                foreach (IntVec3 c in map.AllCells)
                {
                    if (map.exitMapGrid.IsExitCell(c))
                    {
                        exitCells++;
                        if (c.z >= gz)
                        {
                            exitAnnex++;
                        }
                        else if (c.z >= gz - 3)
                        {
                            exitTop++;
                        }
                    }
                }
                Result("exit grid on the ground only", exitAnnex == 0 && exitTop > 0, $"{exitCells} exit cells, {exitTop} in the top 3 ground rows, {exitAnnex} in the annex");
            }
            else
            {
                Info("exit grid not used on this map (home map)");
            }
        }

        private static void Stat(Map map, string name, int n, Func<IntVec3> pick, bool mustHitTopRow = false)
        {
            int gz = ProjectZ.GroundZ(map);
            int annex = 0, invalid = 0, topRow = 0, maxZ = -1;
            for (int i = 0; i < n; i++)
            {
                IntVec3 c = pick();
                if (!c.IsValid)
                {
                    invalid++;
                    continue;
                }
                if (ProjectZ.IsAnnex(c, map))
                {
                    annex++;
                }
                if (c.z == gz - 1)
                {
                    topRow++;
                }
                maxZ = Mathf.Max(maxZ, c.z);
            }
            bool ok = annex == 0 && (!mustHitTopRow || topRow > 0);
            if (name.StartsWith("map.cellsInRandomOrder"))
            {
                return;
            }
            Result(name, ok, $"{n} picks: annex {annex}, invalid {invalid}, on top ground row {topRow}, max z {maxZ} (ground rows 0..{gz - 1})");
        }

        private static void FireIncidents(Map map, bool raidsOnly = false)
        {
            int fired = 0, failed = 0;
            List<string> report = new List<string>();
            foreach (PawnsArrivalModeDef arrive in new[] { PawnsArrivalModeDefOf.EdgeWalkIn, PawnsArrivalModeDefOf.EdgeDrop, PawnsArrivalModeDefOf.CenterDrop, PawnsArrivalModeDefOf.RandomDrop, PawnsArrivalModeDefOf.EdgeWalkInGroups })
            {
                for (int i = 0; i < (raidsOnly ? 10 : 3); i++)
                {
                    IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                    parms.faction = Find.FactionManager.RandomEnemyFaction(allowNonHumanlike: false);
                    parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                    parms.raidArrivalMode = arrive;
                    parms.points = 400f;
                    parms.forced = true;
                    Faction faction = parms.faction;
                    bool ok = IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
                    if (ok)
                    {
                        fired++;
                    }
                    else
                    {
                        failed++;
                        // Why: the raid's points after the arrival mode's factor against the cheapest group the faction can
                        // field. Map-independent: decided before any cell is looked at.
                        float adjusted = IncidentWorker_Raid.AdjustedRaidPoints(400f, arrive, RaidStrategyDefOf.ImmediateAttack, faction, PawnGroupKindDefOf.Combat, map);
                        float min = faction?.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat) ?? -1f;
                        string why = $"RaidEnemy/{arrive.defName} failed: faction {faction?.Name} ({faction?.def.defName}, {faction?.def.techLevel}), points 400 -> {adjusted:0} after the arrival factor, cheapest combat group {min:0}, age restriction {parms.raidAgeRestriction?.defName ?? "none"}, arrival now {parms.raidArrivalMode?.defName}, spawn centre {parms.spawnCenter} (annex {ProjectZ.IsAnnex(parms.spawnCenter, map)})";
                        Out(why);
                        Info(why + (adjusted < min ? " => not enough points (vanilla, map-independent)" : " => points suffice: look further"));
                    }
                    report.Add("RaidEnemy/" + arrive.defName + (ok ? "" : "(failed)") + "[" + faction?.def.defName + "]");
                }
            }
            if (raidsOnly)
            {
                Info($"raids fired {fired}, failed {failed}: {string.Join(", ", report)}");
                return;
            }
            foreach (string defName in new[] { "ManhunterPack", "HerdMigration", "FarmAnimalsWanderIn", "ThrumboPasses", "ResourcePodCrash", "ShipChunkDrop", "MeteoriteImpact", "TraderCaravanArrival", "WildManWandersIn" })
            {
                IncidentDef def = DefDatabase<IncidentDef>.GetNamedSilentFail(defName);
                if (def == null)
                {
                    report.Add(defName + "(missing)");
                    continue;
                }
                for (int i = 0; i < 4; i++)
                {
                    IncidentParms parms = StorytellerUtility.DefaultParmsNow(def.category, map);
                    parms.forced = true;
                    if (def.category == IncidentCategoryDefOf.ThreatBig || def.category == IncidentCategoryDefOf.ThreatSmall)
                    {
                        parms.points = 300f;
                    }
                    bool ok = false;
                    try
                    {
                        ok = def.Worker.TryExecute(parms);
                    }
                    catch (Exception e)
                    {
                        Out(defName + " threw " + e.Message);
                    }
                    if (ok)
                    {
                        fired++;
                    }
                    else
                    {
                        failed++;
                    }
                    report.Add(defName + (ok ? "" : "(failed)"));
                }
            }
            for (int i = 0; i < 40; i++)
            {
                map.weatherManager.eventHandler.AddEvent(new WeatherEvent_LightningStrike(map));
            }
            report.Add("LightningStrike x40");
            // wild animals: the spawner's own entry-cell search, the same call its tick makes
            int animals = 0;
            for (int i = 0; i < 20; i++)
            {
                if (RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 c, map, CellFinder.EdgeRoadChance_Animal, allowFogged: true, cell => map.reachability.CanReachMapEdge(cell, TraverseParms.For(TraverseMode.NoPassClosedDoors).WithFenceblocked(forceFenceblocked: true)))
                    && map.wildAnimalSpawner.SpawnRandomWildAnimalAt(c, canFlyIn: false))
                {
                    animals++;
                }
            }
            report.Add("wild animal groups x" + animals);
            Info($"incidents fired {fired}, failed {failed}: {string.Join(", ", report)}");
        }

        private static void WatchCheck(Map map, string when)
        {
            int pawnsInAnnex = map.mapPawns.AllPawnsSpawned.Count(p => ProjectZ.IsAnnex(p.Position, map) && (ProjectZ.FloorOf(p.Position, map) < 1 || p.Position.GetTerrain(map) == PZDefOf.PZ_OpenAir));
            Result("nothing spawned in the annex: " + when, AnnexWatch.AnnexSpawns == 0 && pawnsInAnnex == 0,
                $"{AnnexWatch.Spawns} spawns ({string.Join(",", AnnexWatch.SpawnsByCategory.Select(kv => kv.Key + "x" + kv.Value))}), annex spawns {AnnexWatch.AnnexSpawns} (+{AnnexWatch.AnnexMotes} visual motes) {string.Join(",", AnnexWatch.AnnexByDef.Select(kv => kv.Key + "x" + kv.Value))}, pawns now in the annex off built floors {pawnsInAnnex}, pawns on map {map.mapPawns.AllPawnsSpawnedCount}");
            Info($"weather now {map.weatherManager.curWeather?.defName}, game day {GenDate.DaysPassedFloat:0.00}, errors so far {errors}, warnings {warnings}");
        }

        private static void PlainCheck(Map map)
        {
            Result("plain save: no annex", !ProjectZ.HasAnnex(map) && map.GetComponent<AnnexMapComponent>() != null, $"size {map.Size}, component floors {map.GetComponent<AnnexMapComponent>()?.floors}");
            int maxZ = 0;
            for (int i = 0; i < 20000; i++)
            {
                maxZ = Mathf.Max(maxZ, CellFinder.RandomCell(map).z);
            }
            IntVec3 center = map.Center;
            bool vanilla = maxZ >= map.Size.z - 3 && new IntVec3(5, 0, map.Size.z - 1).OnEdge(map) && center == new IntVec3(map.Size.x / 2, 0, map.Size.z / 2)
                && ProjectZ.GroundZ(map) == map.Size.z && !ProjectZ.IsAnnex(new IntVec3(1, 0, map.Size.z - 1), map);
            Result("plain save: vanilla behaviour", vanilla, $"RandomCell max z {maxZ} of {map.Size.z - 1}, centre {center}");
            Find.CameraDriver.SetRootPosAndSize(new Vector3(map.Size.x / 2f, 0f, map.Size.z - 3f), 20f);
        }
    }

}
