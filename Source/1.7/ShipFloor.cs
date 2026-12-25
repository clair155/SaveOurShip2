using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using VanillaGravshipExpanded;

namespace SaveOurShip2
{
	//The floor of a ship is substructure, like the floor of any gravship. The terrain itself is the ship part, there is no hull tile on it.
	//Plating of mechanoids and archotechs, hull foam and wreck plating are still buildings, with their own floor on top of the substructure.
	public static class ShipFloor
	{
		public const int MaxHitPoints = 300; //same as the old hull tile

		private static bool paused; //whoever changes the floor now takes care of the ships
		private static HashSet<ThingDef> ownPlating; //plating that is still a building, also from other mods

		private static bool Paused => paused || GravshipPlacementUtility.placingGravship || ShipInteriorMod2.MoveShipFlag;

		public static bool IsFloor(TerrainDef def)
		{
			return def != null && (def == TerrainDefOf.Substructure || def == ResourceBank.TerrainDefOf.VGE_GravshipSubscaffold || def == VGEDefOf.VGE_DamagedSubstructure || def == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor);
		}

		//only ship designs, old saves and the restore tool still have them, a floor takes their place at once
		public static bool IsTile(ThingDef def)
		{
			return def == ResourceBank.ThingDefOf.ShipHullTile || def == ResourceBank.ThingDefOf.ScaffoldTile;
		}

		//the floor that special parts have on top of the substructure
		private static bool IsSpecial(TerrainDef def)
		{
			return def != null && (def == ResourceBank.TerrainDefOf.FakeFloorInsideShipMech || def == ResourceBank.TerrainDefOf.FakeFloorInsideShipArchotech ||
				def == ResourceBank.TerrainDefOf.FakeFloorInsideShipFoam || def == ResourceBank.TerrainDefOf.ShipWreckageTerrain);
		}

		private static bool HasOwnPlating(Map map, IntVec3 c)
		{
			ownPlating ??= DefDatabase<ThingDef>.AllDefs.Where(d => d.GetCompProperties<CompProps_ShipCachePart>()?.Plating == true && !IsTile(d)).ToHashSet();
			List<Thing> things = map.thingGrid.ThingsListAtFast(c);
			for (int i = 0; i < things.Count; i++)
			{
				if (ownPlating.Contains(things[i].def))
					return true;
			}
			return false;
		}

		//plain ship floor, not the substructure under a special part
		public static bool At(Map map, IntVec3 c)
		{
			return c.InBounds(map) && IsFloor(map.terrainGrid.FoundationAt(c)) && !IsSpecial(map.terrainGrid.TopTerrainAt(c)) && !HasOwnPlating(map, c);
		}

		public static IEnumerable<IntVec3> AllCells(Map map)
		{
			TerrainDef[] foundations = map.terrainGrid.foundationGrid;
			for (int i = 0; i < foundations.Length; i++)
			{
				if (!IsFloor(foundations[i]))
					continue;
				IntVec3 c = map.cellIndices.IndexToCell(i);
				if (At(map, c))
					yield return c;
			}
		}

		//the player can build on it
		public static bool OwnedByPlayer(Map map, IntVec3 c)
		{
			ShipMapComp mapComp = map.GetComponent<ShipMapComp>();
			int index = mapComp.ShipIndexOnVec(c);
			return index == -1 || mapComp.ShipsOnMap[index].IsWreck || mapComp.ShipsOnMap[index].Faction == Faction.OfPlayer;
		}

		private static bool HasAnyPart(Map map, IntVec3 c)
		{
			return c.GetThingList(map).Any(t => t.def.building != null && t.def.building.shipPart && (t.TryGetComp<CompShipCachePart>()?.Props.AnyPart ?? false));
		}

		//RimWorld does not allow a new foundation under a floor
		private static void SetFoundation(Map map, IntVec3 c, TerrainDef floor)
		{
			TerrainGrid grid = map.terrainGrid;
			if (grid.UnderTerrainAt(c) == null)
			{
				bool wasPaused = paused;
				paused = true;
				try
				{
					grid.SetFoundation(c, floor);
				}
				finally
				{
					paused = wasPaused;
				}
				return;
			}
			grid.foundationGrid[map.cellIndices.CellToIndex(c)] = floor;
			map.substructureGrid?.MarkDirty();
			map.mapDrawer.MapMeshDirty(c, MapMeshFlagDefOf.Terrain);
		}

		//the floor under a ship part. A special part puts its own floor on top, there it is no plain floor
		public static void LayUnder(CompShipCachePart part, IntVec3 c)
		{
			Map map = part.parent.Map;
			if (part.Props.SpecialFloor)
				SetFoundation(map, c, TerrainDefOf.Substructure);
			else
				map.terrainGrid.SetFoundation(c, TerrainDefOf.Substructure);
		}

		//the floor that a hull tile stands for
		public static void Lay(Map map, IntVec3 c, ThingDef tile)
		{
			TerrainGrid grid = map.terrainGrid;
			TerrainDef old = grid.FoundationAt(c);
			TerrainDef floor = tile == ResourceBank.ThingDefOf.ScaffoldTile ? ResourceBank.TerrainDefOf.VGE_GravshipSubscaffold : TerrainDefOf.Substructure;
			if (old != floor && old != TerrainDefOf.Substructure && (old == null || old != ResourceBank.TerrainDefOf.VGE_GravshipSubarmor))
				SetFoundation(map, c, floor);
			TerrainDef top = grid.TopTerrainAt(c);
			if (grid.UnderTerrainAt(c) != null && (top == ResourceBank.TerrainDefOf.FakeFloorInsideShip || (IsSpecial(top) && !HasOwnPlating(map, c)))) //from before substructure, or from a special wall that stands here
				grid.RemoveTopLayer(c, false);
			if (!Paused)
				Added(map, c, old);
		}

		//all layers of the floor, the ship is taken care of by the caller
		public static void Strip(Map map, IntVec3 c)
		{
			bool wasPaused = paused;
			paused = true;
			try
			{
				for (int i = 0; i < 2 && map.terrainGrid.CanRemoveTopLayerAt(c); i++) //temporary terrain, floor
					map.terrainGrid.RemoveTopLayer(c, false);
				if (IsFloor(map.terrainGrid.FoundationAt(c)))
					map.terrainGrid.RemoveFoundation(c, false);
			}
			finally
			{
				paused = wasPaused;
			}
		}

		//a hole in the floor
		public static void Cut(Map map, IntVec3 c)
		{
			for (int i = 0; i < 2 && map.terrainGrid.CanRemoveTopLayerAt(c); i++)
				map.terrainGrid.RemoveTopLayer(c, false);
			if (IsFloor(map.terrainGrid.FoundationAt(c)))
				map.terrainGrid.RemoveFoundation(c, false);
		}

		//a floor was laid or took the place of another one
		public static void Added(Map map, IntVec3 c, TerrainDef old)
		{
			if (!At(map, c))
				return;
			//a hull tile that is still planned here is not needed any more
			foreach (Thing thing in c.GetThingList(map).Where(t => (t is Blueprint || t is Frame) && t.def.entityDefToBuild is ThingDef def && IsTile(def)).ToList())
				thing.Destroy(DestroyMode.Cancel);
			map.GetComponent<ShipFloorComp>()?.Repair(c, map.terrainGrid.FoundationAt(c));
			ShipMapComp mapComp = map.GetComponent<ShipMapComp>();
			if (mapComp == null)
				return;
			if (!IsFloor(old))
			{
				if (map.roofGrid.RoofAt(c) != RoofDefOf.RoofConstructed)
					map.roofGrid.SetRoof(c, ResourceBank.RoofDefOf.RoofShip);
				mapComp.breathableZoneDirty = true;
			}
			if (!mapComp.MapShipCells.ContainsKey(c))
				mapComp.MapShipCells.Add(c, new Tuple<int, int>(-1, -1));
			if (mapComp.CacheOff)
				return;
			int index = mapComp.ShipIndexOnVec(c);
			if (index != -1)
			{
				mapComp.ShipsOnMap[index].AddFloor(c);
				return;
			}
			HashSet<IntVec3> cellsToMerge = GenAdj.CellsAdjacentCardinal(c, Rot4.North, IntVec2.One).Where(v => mapComp.MapShipCells.ContainsKey(v)).ToHashSet();
			if (cellsToMerge.Any(v => mapComp.ShipIndexOnVec(v) != -1))
			{
				cellsToMerge.Add(c);
				mapComp.CheckAndMerge(cellsToMerge);
			}
			else
				ShipInteriorMod2.WorldComp.AddNewShip(mapComp.ShipsOnMap, map, c);
		}

		//the floor is gone, a ship part that still stands here keeps the cell in the ship
		public static void Removed(Map map, IntVec3 c, TerrainDef old, bool destroyed)
		{
			if (At(map, c)) //the wall on it laid it again
				return;
			ShipMapComp mapComp = map.GetComponent<ShipMapComp>();
			if (mapComp == null || !mapComp.MapShipCells.ContainsKey(c))
				return;
			if (old == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor && !destroyed) //it was built on substructure
			{
				SetFoundation(map, c, TerrainDefOf.Substructure);
				return;
			}
			int index = mapComp.CacheOff ? -1 : mapComp.ShipIndexOnVec(c);
			SpaceShipCache ship = index == -1 ? null : mapComp.ShipsOnMap[index];
			if (destroyed && ship != null && !ship.IsWreck && ship.FoamDistributors.Any())
				ship.BuildingsToFoam.Add(new Tuple<bool, IntVec3, int>(false, c, mapComp.MapShipCells[c].Item2));
			bool partExists = false;
			HashSet<Building> buildings = new HashSet<Building>();
			foreach (Thing thing in c.GetThingList(map))
			{
				if (!(thing is Building building))
					continue;
				if (building.def.building.shipPart)
					partExists = true;
				else
					buildings.Add(building);
			}
			mapComp.breathableZoneDirty = true;
			if (!HasAnyPart(map, c))
			{
				map.roofGrid.SetRoof(c, null);
				ShipDesignParts.RemoveLines(map, c);
			}
			if (partExists)
			{
				ship?.RemoveFloor(c, destroyed);
				return;
			}
			foreach (Building building in buildings)
			{
				if (building is Building_ShipBridge bridge)
					bridge.terminate = true;
			}
			if (ship == null)
			{
				mapComp.MapShipCells.Remove(c);
				return;
			}
			ship.RemoveFloor(c, destroyed);
			CompShipCachePart.CellsLeaveShip(mapComp, ship, new List<IntVec3> { c }, buildings, destroyed ? DestroyMode.KillFinalize : DestroyMode.Deconstruct);
		}

		//plans a floor that was shot away
		public static void PlaceBlueprint(Map map, IntVec3 c)
		{
			if (At(map, c) || c.GetThingList(map).Any(t => t.def.entityDefToBuild == TerrainDefOf.Substructure || (t.def.entityDefToBuild is ThingDef def && IsTile(def))))
				return;
			if (c.GetThingList(map).Any(t => t.def == ResourceBank.ThingDefOf.ShipHullfoamTile || t.def == ResourceBank.ThingDefOf.ShipHullTileWrecked)) //takes the place of a building
				GenConstruct.PlaceBlueprintForBuild(ResourceBank.ThingDefOf.ShipHullTile, c, map, Rot4.North, Faction.OfPlayer, null);
			else if (map.terrainGrid.FoundationAt(c) == null)
				GenConstruct.PlaceBlueprintForBuild(TerrainDefOf.Substructure, c, map, Rot4.North, Faction.OfPlayer, null);
		}

		//same as for a building
		public static void TakeDamage(Map map, IntVec3 c, DamageDef def, float amount)
		{
			if (!def.harmsHealth || !At(map, c) || map.terrainGrid.FoundationAt(c) == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor || HasAnyPart(map, c)) //subarmor can not be destroyed, and walls bring their floor back
				return;
			amount *= def.buildingDamageFactor * def.buildingDamageFactorPassable;
			if (def.scaleDamageToBuildingsBasedOnFlammability)
				amount *= 0.05f;
			ShipFloorComp comp = map.GetComponent<ShipFloorComp>();
			if (comp != null && comp.Damage(c, GenMath.RoundRandom(amount)))
				map.terrainGrid.Notify_FoundationDestroyed(c);
		}

		//hull tiles of old saves and of moved wrecks
		public static void ConvertTiles(Map map)
		{
			List<Thing> tiles = map.listerThings.ThingsOfDef(ResourceBank.ThingDefOf.ShipHullTile);
			List<Thing> scaffoldTiles = map.listerThings.ThingsOfDef(ResourceBank.ThingDefOf.ScaffoldTile);
			int count = tiles.Count + scaffoldTiles.Count;
			if (count == 0)
				return;
			foreach (Thing tile in tiles.Concat(scaffoldTiles).ToList())
				Convert(tile);
			Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Hull tiles replaced by substructure: " + count);
		}

		public static void Convert(Thing tile)
		{
			Map map = tile.Map;
			IntVec3 c = tile.Position;
			int lost = tile.MaxHitPoints - tile.HitPoints;
			tile.Destroy(DestroyMode.Vanish);
			if (GravshipPlacementUtility.placingGravship) //of a ship that was in flight in an old save, it has its own floor
				return;
			Lay(map, c, tile.def);
			if (lost > 0 && At(map, c))
				map.GetComponent<ShipFloorComp>()?.Damage(c, Math.Min(lost, MaxHitPoints - 1));
		}

		//some old code needs a building to find a ship. This one goes away with the next tick
		public static Building TempRoot(SpaceShipCache ship)
		{
			if (ship.Floor.Count == 0)
				return null;
			bool moving = ShipInteriorMod2.MoveShipFlag;
			ShipInteriorMod2.MoveShipFlag = true;
			try
			{
				return (Building)GenSpawn.Spawn(ResourceBank.ThingDefOf.ShipHullTile, ship.Floor.First(), ship.Map);
			}
			finally
			{
				ShipInteriorMod2.MoveShipFlag = moving;
			}
		}

		//a cell of a random part of a ship. Plain floor counts like a building, a wall is one part together with its floor and the conduits in it
		public static IntVec3 RandomTarget(ShipMapComp mapComp, List<Building> buildings)
		{
			List<IntVec3> targets = buildings.Where(b => !ShipDesignParts.IsLine(b)).Select(b => b.Position).ToList();
			targets.AddRange(mapComp.ShipsOnMap.Values.SelectMany(s => s.Floor).Where(c => !ResourceBank.HullDefs.Contains(c.GetEdifice(mapComp.map)?.def)));
			return targets.Any() ? targets.RandomElement() : mapComp.map.Center;
		}

		//hull tiles are spawned by ship designs, the restore tool and old blueprints
		[HarmonyPatch(typeof(Building), "SpawnSetup")]
		public static class TileBecomesFloor
		{
			[HarmonyPriority(Priority.Last)]
			public static void Postfix(Building __instance, bool respawningAfterLoad)
			{
				if (IsTile(__instance.def) && !respawningAfterLoad && __instance.Spawned && !ShipInteriorMod2.MovingWithoutGravship)
					Convert(__instance);
			}
		}

		[HarmonyPatch(typeof(TerrainGrid), "SetFoundation")]
		public static class FloorAdded
		{
			public static bool Prefix(TerrainGrid __instance, IntVec3 c, TerrainDef newTerr, out TerrainDef __state)
			{
				__state = __instance.FoundationAt(c);
				if (newTerr == null || newTerr != ResourceBank.TerrainDefOf.VGE_GravshipSubarmor || !IsFloor(__state) || __instance.UnderTerrainAt(c) == null)
					return true;
				SetFoundation(__instance.map, c, newTerr); //subarmor of VGE chapter 2 can be built under a floor
				return false;
			}
			public static void Postfix(TerrainGrid __instance, IntVec3 c, TerrainDef __state)
			{
				if (Paused)
					return;
				if (IsFloor(__instance.FoundationAt(c)))
					Added(__instance.map, c, __state);
				else if (IsFloor(__state))
					Removed(__instance.map, c, __state, false);
			}
		}

		[HarmonyPatch(typeof(TerrainGrid), "RemoveFoundation")]
		public static class FloorRemoved
		{
			public static void Prefix(TerrainGrid __instance, IntVec3 c, out TerrainDef __state)
			{
				__state = __instance.FoundationAt(c);
			}
			public static void Postfix(TerrainGrid __instance, IntVec3 c, bool doLeavings, TerrainDef __state)
			{
				if (!Paused && IsFloor(__state))
					Removed(__instance.map, c, __state, !doLeavings);
			}
		}

		//a roof over ship floor is always a ship roof
		[HarmonyPatch(typeof(RoofGrid), "SetRoof")]
		public static class RoofOverFloor
		{
			public static void Prefix(IntVec3 c, ref RoofDef def, Map ___map)
			{
				if (def != null && !def.isThickRoof && def != ResourceBank.RoofDefOf.RoofShip && ShipInteriorMod2.IsRoofDefAirtight(def) && def.defName != "VGE_VacBarrierRoof" && At(___map, c) && ___map.roofGrid.RoofAt(c) != def)
					def = ResourceBank.RoofDefOf.RoofShip;
			}
		}

		//explosions do not reach terrain that is under a wall, and artillery of VGE damages the floor in its own way
		[HarmonyPatch(typeof(DamageWorker), "ExplosionDamageTerrain")]
		public static class ExplosionHitsFloor
		{
			public static void Postfix(DamageWorker __instance, Explosion explosion, IntVec3 c)
			{
				if (explosion.weapon?.GetModExtension<SubstructureDamageExtension>() == null && explosion.projectile?.GetModExtension<SubstructureDamageExtension>() == null)
					TakeDamage(explosion.Map, c, __instance.def, explosion.GetDamageAmountAt(c));
			}
		}
	}

	//plain floor in the cache of a ship
	public partial class SpaceShipCache
	{
		public HashSet<IntVec3> Floor = new HashSet<IntVec3>(); //the cells of Area with plain floor, each counts like a building
		public int PartCount => Buildings.Count + Floor.Count;
		//for the retreat of the AI: a wall is one part, together with its floor and the conduits in it
		public int CombatPartCount => PartCount - Buildings.Count(b => ShipDesignParts.IsLine(b) || (ResourceBank.HullDefs.Contains(b.def) && Floor.Contains(b.Position)));
		//a few loose parts, they do not hold up the other ships
		public bool IsDebris => PartCount < 20 && CombatPartCount < 5;

		public void AddFloor(IntVec3 cell)
		{
			if (Floor.Contains(cell) || !ShipFloor.At(Map, cell))
				return;
			Floor.Add(cell);
			Area.Add(cell);
			AreaDestroyed.Remove(cell);
			BuildingCount++;
			Mass += platingWeightMultiplier;
			RelinkFacilities();
		}

		public void RemoveFloor(IntVec3 cell, bool destroyed = false)
		{
			if (!Floor.Remove(cell))
				return;
			BuildingCount--;
			Mass -= platingWeightMultiplier;
			if (destroyed && !IsWreck && mapComp.ShipMapState == ShipMapState.inCombat)
				BuildingsDestroyed.Add(new Tuple<ThingDef, IntVec3, Rot4>(ResourceBank.ThingDefOf.ShipHullTile, cell, Rot4.North));
			RelinkFacilities();
		}

		//for the alerts, a wreck can be nothing but floor
		public AlertReport AlertReport()
		{
			List<Thing> culprits = GetCulpritsForAlert();
			return culprits.Any() ? RimWorld.AlertReport.CulpritsAre(culprits) : RimWorld.AlertReport.CulpritIs(new GlobalTargetInfo(Area.First(), Map));
		}

		//after the ship was moved to these cells
		public void RefreshFloor(IEnumerable<IntVec3> moved)
		{
			BuildingCount -= Floor.Count;
			Mass -= Floor.Count * platingWeightMultiplier;
			Floor.Clear();
			bool rebuilding = rebuildingCache;
			rebuildingCache = true;
			foreach (IntVec3 cell in mapComp.MapShipCells.Where(c => c.Value.Item1 == Index).Select(c => c.Key).ToList()) //after a merge the area is not complete before the floor is there
				AddFloor(cell);
			rebuildingCache = rebuilding;
			Map.GetComponent<ShipFloorComp>()?.Moved(moved);
		}
	}

	//damage of the floor, and its roof on the roof overlay
	public class ShipFloorComp : MapComponent
	{
		private const int HealInterval = 2000;
		private const int HealAmount = 10;
		private const int RoofInterval = 30; //frames

		private Dictionary<IntVec3, int> damage = new Dictionary<IntVec3, int>();
		private readonly List<Tuple<IntVec3, Material>> roofs = new List<Tuple<IntVec3, Material>>();
		private bool overlayShown;
		private int lastRoofFrame = -RoofInterval;

		public ShipFloorComp(Map map) : base(map)
		{
		}

		public override void ExposeData()
		{
			base.ExposeData();
			Scribe_Collections.Look(ref damage, "damage", LookMode.Value, LookMode.Value);
			if (Scribe.mode == LoadSaveMode.PostLoadInit && damage == null)
				damage = new Dictionary<IntVec3, int>();
		}

		//true if nothing is left of the floor
		public bool Damage(IntVec3 cell, int amount)
		{
			if (amount <= 0)
				return false;
			damage.TryGetValue(cell, out int before);
			if (before + amount >= ShipFloor.MaxHitPoints)
			{
				damage.Remove(cell);
				return true;
			}
			damage[cell] = before + amount;
			return false;
		}

		public void Repair(IntVec3 cell, TerrainDef floor)
		{
			if (floor == VGEDefOf.VGE_DamagedSubstructure)
				damage[cell] = Math.Max(damage.TryGetValue(cell, 0), ShipFloor.MaxHitPoints / 2);
			else
				damage.Remove(cell);
		}

		//the floor that came here loses its damage, but not the one that has to be repaired
		public void Moved(IEnumerable<IntVec3> cells)
		{
			foreach (IntVec3 cell in cells)
				Repair(cell, map.terrainGrid.FoundationAt(cell));
		}

		public override void MapComponentTick()
		{
			base.MapComponentTick();
			if (!ShipInteriorMod2.MoveShipFlag) //a temporary one can be left, see TempRoot
				ShipFloor.ConvertTiles(map);
			if (damage.Count == 0 || Find.TickManager.TicksGame % HealInterval != 0 || map.GetComponent<ShipMapComp>()?.ShipMapState == ShipMapState.inCombat)
				return;
			foreach (IntVec3 cell in damage.Keys.ToList())
			{
				int left = damage[cell] - HealAmount;
				int least = map.terrainGrid.FoundationAt(cell) == VGEDefOf.VGE_DamagedSubstructure ? ShipFloor.MaxHitPoints / 2 : 0; //this one has to be repaired
				if (!ShipFloor.At(map, cell) || left <= 0)
					damage.Remove(cell);
				else
					damage[cell] = Math.Max(left, least);
			}
		}

		public override void MapComponentDraw()
		{
			base.MapComponentDraw();
			bool overlay = Find.PlaySettings.showRoofOverlay;
			if (overlay != overlayShown || Time.frameCount >= lastRoofFrame + RoofInterval)
			{
				overlayShown = overlay;
				lastRoofFrame = Time.frameCount;
				FindRoofs(overlay);
			}
			if (roofs.Count == 0)
				return;
			CellRect view = Find.CameraDriver.CurrentViewRect;
			foreach (Tuple<IntVec3, Material> roof in roofs)
			{
				if (view.Contains(roof.Item1))
					Graphics.DrawMesh(MeshPool.plane10, roof.Item1.ToVector3ShiftedWithAltitude(AltitudeLayer.MoteOverhead), Quaternion.identity, roof.Item2, 0);
			}
		}

		//the roof hides the inside of a ship that is not discovered yet
		private void FindRoofs(bool overlay)
		{
			roofs.Clear();
			Dictionary<int, SpaceShipCache> ships = map.GetComponent<ShipMapComp>()?.ShipsOnMap;
			if (ships == null)
				return;
			foreach (SpaceShipCache ship in ships.Values)
			{
				foreach (IntVec3 cell in ship.Floor)
				{
					if ((overlay || map.fogGrid.IsFogged(cell)) && map.roofGrid.Roofed(cell) && !HasOwnRoof(cell))
						roofs.Add(new Tuple<IntVec3, Material>(cell, ((Graphic_256)CompShipCachePart.roofedGraphicTile).MatForCell(cell, map)));
				}
			}
		}

		private bool HasOwnRoof(IntVec3 cell)
		{
			foreach (Thing thing in map.thingGrid.ThingsListAtFast(cell))
			{
				if (thing is Building && (thing.TryGetComp<CompShipBay>() != null || (thing.TryGetComp<CompShipHeat>()?.Props.showOnRoof ?? false)))
					return true;
			}
			return false;
		}
	}
}
