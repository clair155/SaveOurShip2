using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SaveOurShip2
{
	// Plasma "blast landing": a SOS2 ship carrying enough plasma firepower can land on an obstructed
	// spot - bombarding it on approach to destroy obstacles, blast off roofs, and fuse the ground to
	// volcanic glass. Without the firepower the ship crashes into the obstacles, as VGE does it.
	public static class BlastLanding
	{
		static TerrainDef glassTerrainCached;
		static bool glassTerrainResolved;
		public static TerrainDef GlassTerrain
		{
			get
			{
				if (!glassTerrainResolved)
				{
					glassTerrainCached = DefDatabase<TerrainDef>.GetNamedSilentFail("ShipVolcanicGlass");
					glassTerrainResolved = true;
				}
				return glassTerrainCached;
			}
		}

		// True if the map is space - SOS2 outer space, or Odyssey's own orbital void. A SOS2 ship
		// "landing" on either is a space arrival, not a ground landing, so blast landing never applies.
		public static bool IsSpaceLanding(Map map)
		{
			if (map == null)
				return false;
			if (map.IsSOS2Space())
				return true;
			//hard requirement, not DLC gating: the Space/Orbit biomes ARE Odyssey content, so this
			//test is only meaningful (and only worth the defName lookups) when the DLC is loaded
			if (ModsConfig.OdysseyActive && map.Biome != null
				&& (map.Biome.defName == "Space" || map.Biome.defName == "Orbit"))
				return true;
			return false;
		}

		// --- capability: does the ship pack enough plasma firepower and energy capacity ---
		// Looks at the things on board, the ship itself is already off the map while its landing place is picked.
		public static bool CanBlastLand(Gravship gravship)
		{
			//LEGAL gate, not a technical one: the bombardment mechanic is kept Odyssey-exclusive because it
			//mirrors Odyssey's gravship-landing feature
			if (!ModsConfig.OdysseyActive || gravship == null)
				return false;
			int firepower = 0;
			bool battery = false;
			foreach (Thing t in gravship.Things)
			{
				if (t is Building_ShipTurret turret)
				{
					if (!IsPlasma(turret))
						continue;
					if (turret.TryGetComp<CompSpinalMount>() != null)
						firepower += 3; //spinal plasma lance
					else if (turret.def.defName.Contains("Large"))
						firepower += 2;
					else
						firepower += 1;
				}
				else if (t.TryGetComp<CompPowerBattery>() != null)
					battery = true;
			}
			//soft bar: one large or spinal plasma weapon, or two small plasma turrets,
			//and a reasonable energy capacity to dump into the bombardment
			return battery && firepower >= 2;
		}

		static Gravship checkedGravship;
		static bool checkedCanBlast;
		// True if only the ground (deep water, ...) keeps the ship from landing on this cell and it can melt it.
		// Called for each cell of the ship, each frame.
		public static bool CanMeltGround(IntVec3 c, Map map)
		{
			Gravship gravship = Find.CurrentGravship;
			if (checkedGravship != gravship)
			{
				checkedGravship = gravship;
				checkedCanBlast = CanBlastLand(gravship);
			}
			return checkedCanBlast && !IsSpaceLanding(map) && c.InBounds(map, 1) && !c.InNoBuildEdgeArea(map)
				&& !CellIsHardBlocked(c, map) && c.GetThingList(map).All(t => t.def.destroyable);
		}

		static bool IsPlasma(Building_ShipTurret t)
		{
			if (t == null)
				return false;
			if (t.def.defName.Contains("Plasma"))
				return true;
			return t.gun != null && t.gun.def != null && t.gun.def.defName.Contains("Plasma");
		}

		// --- target analysis ---
		// Cells that can never be landed on, even with a bombardment.
		public static bool CellIsHardBlocked(IntVec3 c, Map map)
		{
			if (map.roofGrid.RoofAt(c) == RoofDefOf.RoofRockThick) //overhead mountain - indestructible
				return true;
			//cells of an already-landed ship (or ship wreck): a blast cannot clear ship parts (GlassCell
			//spares them), and landing on top of one would corrupt both ships' caches - MoveShip would
			//throw adding the cell to MapShipCells twice, aborting the move halfway
			ShipMapComp targetMapComp = map.GetComponent<ShipMapComp>();
			if (targetMapComp != null && targetMapComp.MapShipCells.ContainsKey(c))
				return true;
			//Odyssey-specific landing gates: scripted no-landing zones (quest sites populate map.landingBlockers)
			//and the per-def preventGravshipLandingOn flag. Both fields live in Core but only carry meaning when
			//Odyssey is loaded - skip them otherwise so we don't waste cycles on always-empty/false checks.
			//Perf shortcut only, NOT the legal gate: without the DLC these checks would merely always be false.
			bool odyssey = ModsConfig.OdysseyActive;
			if (odyssey && map.landingBlockers != null)
			{
				foreach (CellRect rect in map.landingBlockers)
				{
					if (rect.Contains(c))
						return true;
				}
			}
			foreach (Thing t in c.GetThingList(map))
			{
				if (t is Building_SteamGeyser)
					return true;
				//indestructible building (e.g. ancient quest walls) - blast can't clear it,
				//so reject the cell rather than pound it forever every salvo
				if (t is Building && !t.def.destroyable)
					return true;
				//things flagged as never-land-on (e.g. monoliths, special items) - respect even if destroyable,
				//to match vanilla gravship-landing intent
				if (odyssey && t.def.preventGravshipLandingOn)
					return true;
			}
			return false;
		}

		// Cells that are landable only after a bombardment clears them.
		// Only cells a normal landing genuinely cannot use - so blast landing engages only when needed.
		public static bool CellNeedsBlast(IntVec3 c, Map map)
		{
			if (map.roofGrid.Roofed(c)) //any roof (overhead mountain is treated as hard-blocked separately)
				return true;
			if (!GroundCarriesShip(c, map))
				return true;
			foreach (Thing t in c.GetThingList(map))
			{
				//buildings, walls, rock, enemy structures block a landing. Trees and small ancient junk
				//do NOT - a normal landing already wipes them as it sets down.
				if (t is Building && !t.def.building.canLandGravshipOn && !(t is Building_SteamGeyser))
					return true;
			}
			return false;
		}

		public static bool GroundCarriesShip(IntVec3 c, Map map)
		{
			return GenConstruct.CanBuildOnTerrain(TerrainDefOf.Substructure, c, map, Rot4.North);
		}

		public static bool FootprintNeedsBlast(IEnumerable<IntVec3> footprint, Map map)
		{
			foreach (IntVec3 c in footprint)
			{
				if (c.InBounds(map) && !CellIsHardBlocked(c, map) && CellNeedsBlast(c, map))
					return true;
			}
			return false;
		}

		// --- the bombardment ---
		// All of it at once: the game stands still while the landing place is picked and while the ship
		// comes down, so there is no time for salvos and flying rounds.
		public static void Bombard(Map map, HashSet<IntVec3> footprint)
		{
			//hammer the obstacles first, the other rounds spread the glass raggedly over the landing zone
			List<IntVec3> obstacles = footprint.Where(c => c.InBounds(map) && CellNeedsBlast(c, map)).InRandomOrder().ToList();
			HashSet<IntVec3> glassed = new HashSet<IntVec3>();
			for (int rounds = Mathf.Clamp(footprint.Count / 12, 6, 80); rounds > 0; rounds--)
			{
				obstacles.RemoveAll(glassed.Contains);
				IntVec3 target = obstacles.Count > 0 ? obstacles[0] : footprint.RandomElement();
				foreach (IntVec3 c in GenRadial.RadialCellsAround(target, 3.4f, true))
				{
					if (glassed.Add(c)) //survivors get out of there, so nobody is hit twice
						GlassCell(map, c);
				}
				PanicFleeNearby(map, target, 12f);
			}
			FinalizeLandingZone(map, footprint);
			ScatterFlames(map, footprint);
			PlasmaFireSound?.PlayOneShot(new TargetInfo(footprint.First(), map));
			Find.CameraDriver.shaker.DoShake(0.3f, 60);
		}

		static SoundDef plasmaFireSound;
		static SoundDef PlasmaFireSound => plasmaFireSound ?? (plasmaFireSound = DefDatabase<SoundDef>.GetNamedSilentFail("ShipCombatPlasma"));

		static void StripRoof(Map map, IntVec3 c)
		{
			if (map.roofGrid.Roofed(c) && map.roofGrid.RoofAt(c) != RoofDefOf.RoofRockThick)
				map.roofGrid.SetRoof(c, null);
		}

		// Carves and glasses a single cell - called by each glassing round.
		public static void GlassCell(Map map, IntVec3 c)
		{
			if (map == null || !c.InBounds(map) || CellIsHardBlocked(c, map))
				return;
			TerrainDef glass = GlassTerrain;
			bool firstGlassing = glass == null || map.terrainGrid.TerrainAt(c) != glass;
			StripRoof(map, c);
			foreach (Thing t in c.GetThingList(map).ToList())
			{
				//never destroy geysers, blueprints/frames, motes or the marker of the landing place -
				//destroying the heat-haze motes every overlapping blast kills the molten look
				if (t is Mote || t is Building_SteamGeyser || t is Blueprint || t is Frame || t is GravshipLandingMarker)
					continue;
				//never wreck a SOS2 ship part - guards against a stray late round hitting the landed ship
				if (t is Building bld && bld.TryGetComp<CompShipCachePart>() != null)
					continue;
				//pawns standing in a glassing round take plasma burn damage, but are never Vanished -
				//that would skip the death event (no corpse, no notify). Let damage kill them properly.
				if (t is Pawn p)
				{
					if (!p.Dead)
						p.TakeDamage(new DamageInfo(DamageDefOf.Burn, 12f, instigator: null));
					continue;
				}
				if (t.def.destroyable && !t.Destroyed)
					t.Destroy(DestroyMode.Vanish);
			}
			if (glass != null)
				map.terrainGrid.SetTerrain(c, glass);
			//heat haze off the freshly fused glass - only on a cell's first glassing, to bound mote count
			if (firstGlassing && Rand.Chance(0.4f))
			{
				ThingDef heat = DefDatabase<ThingDef>.GetNamedSilentFail("Mote_BlastLandingHeat");
				if (heat != null)
					MoteMaker.MakeStaticMote(c.ToVector3Shifted(), map, heat, Rand.Range(1.4f, 2.2f));
			}
		}

		// Kindles a few fires on vegetated ground OUTSIDE the blast area - inside it everything is
		// destroyed, so a fire set there has no fuel and dies instantly.
		public static void ScatterFlames(Map map, HashSet<IntVec3> footprint)
		{
			if (map == null || footprint == null || footprint.Count == 0)
				return;
			List<IntVec3> fp = footprint.ToList();
			int fires = Rand.RangeInclusive(2, 4);
			for (int i = 0; i < fires; i++)
			{
				for (int attempt = 0; attempt < 8; attempt++)
				{
					//step well clear of the footprint (and its glassed bleed) onto living vegetation
					IntVec3 c = fp.RandomElement() + GenAdj.AdjacentCells[Rand.Range(0, 8)] * Rand.Range(5, 10);
					if (c.InBounds(map) && !footprint.Contains(c) && c.GetPlant(map) != null)
					{
						FireUtility.TryStartFireIn(c, map, Rand.Range(0.2f, 0.5f), null);
						break;
					}
				}
			}
		}

		// Each glassing impact panics nearby pawns into PanicFlee mental state - mirrors how pawns flee
		// from the Ideology hacked ancient drone before it self-destructs.
		public static void PanicFleeNearby(Map map, IntVec3 center, float radius)
		{
			if (map == null)
				return;
			foreach (Pawn p in map.mapPawns.AllPawnsSpawned.ToList())
			{
				if (p.Dead || p.Downed || p.mindState == null)
					continue;
				if (!p.Position.InHorDistOf(center, radius))
					continue;
				//already panic-fleeing - leave them be, don't restart the state every round
				if (p.InMentalState && p.MentalStateDef == MentalStateDefOf.PanicFlee)
					continue;
				p.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.PanicFlee,
					reason: null, forced: false, forceWake: false, causedByMood: false,
					otherPawn: null, transitionSilently: true, causedByDamage: true);
			}
		}

		// Final deterministic pass at the moment of touchdown. The rounds target randomly, so footprint
		// cells can still be roofed or hold a building. Glass every cell that still needs it so the hull
		// sets down on a fully cleared zone.
		public static void FinalizeLandingZone(Map map, IEnumerable<IntVec3> cells)
		{
			if (map == null || cells == null)
				return;
			foreach (IntVec3 c in cells)
			{
				if (c.InBounds(map) && !CellIsHardBlocked(c, map) && CellNeedsBlast(c, map))
					GlassCell(map, c);
			}
		}
	}
}
