using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using System;
using RimWorld;
using RimWorld.Planet;
using VanillaGravshipExpanded;
using Vehicles;
using Verse;
using Verse.AI;

namespace SaveOurShip2
{
	//A hovering ship stays low over the ground. Its map is a space map, but there is air outside, it is as warm as on the ground, who leaves the ship falls down, and on the world map it belongs to the view of the planet
	public static class HoverFlight
	{
		//0 is the air on the ground and 1 is space. People, animals and plants suffer from 0.5 on, the sealant poppers of VGE react from 0.25 on
		public const float OutsideVacuum = 0.2f;

		private static ShipMapComp lastComp;

		public static bool IsHovering(Map map)
		{
			if (!(map?.Parent is WorldObjectOrbitingShip))
				return false;
			ShipMapComp comp = lastComp; //path searches ask from other threads
			if (comp?.map != map)
			{
				comp = map.GetComponent<ShipMapComp>();
				lastComp = comp;
			}
			return comp != null && comp.Hovering;
		}
		public static bool IsHovering(WorldObject worldObject)
		{
			return worldObject is WorldObjectOrbitingShip ship && IsHovering(ship.Map);
		}
		//nothing to stand on, only true on the map of a hovering ship
		public static bool IsOpenAir(IntVec3 c, Map map)
		{
			return IsHovering(map) && c.InBounds(map) && c.GetTerrain(map) == TerrainDefOf.Space && c.GetEdifice(map) == null;
		}
		public static bool CanFall(Pawn pawn)
		{
			return !pawn.Flying && !(pawn is VehiclePawn);
		}
		public static void DropPawnsOffShip(Map map)
		{
			foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.Where(p => CanFall(p) && IsOpenAir(p.Position, map)).ToList())
			{
				if (pawn.Dead || !pawn.Spawned) //died with another one
					continue;
				pawn.equipment?.DestroyAllEquipment(); //it would stay behind in the air
				pawn.Kill(new DamageInfo(ResourceBank.DamageDefOf.SoS_Fall, 10000f));
				pawn.Corpse?.Destroy();
			}
		}
	}

	//---- air

	//no room of the map has less air than there is outside
	[HarmonyPatch(typeof(Room), "Vacuum", MethodType.Getter)]
	public static class HoverAirInRooms
	{
		public static void Postfix(Room __instance, ref float __result, ref float ___vacuum)
		{
			if (__result > HoverFlight.OutsideVacuum && HoverFlight.IsHovering(__instance.Map))
				__result = ___vacuum = HoverFlight.OutsideVacuum;
		}
	}

	//cells without a room
	[HarmonyPatch(typeof(VacuumUtility), "GetVacuum")]
	public static class HoverAirInCells
	{
		public static void Postfix(Map map, ref float __result)
		{
			if (__result > HoverFlight.OutsideVacuum && HoverFlight.IsHovering(map))
				__result = HoverFlight.OutsideVacuum;
		}
	}

	//rooms with a leak look at the stored value of the rooms around them, it is only right after the getter was used
	[HarmonyPatch(typeof(VacuumComponent), "ExchangeRoomVacuum")]
	public static class HoverAirThroughLeaks
	{
		public static void Prefix(VacuumComponent __instance)
		{
			if (!HoverFlight.IsHovering(__instance.map))
				return;
			foreach (Room room in __instance.map.regionGrid.AllRooms)
				_ = room.Vacuum;
		}
	}

	//---- temperature

	[HarmonyPatch(typeof(MapTemperature), "OutdoorTemp", MethodType.Getter)]
	public static class HoverTemperature
	{
		public static void Postfix(Map ___map, ref float __result)
		{
			if (HoverFlight.IsHovering(___map))
				__result = Find.World.tileTemperatures.GetOutdoorTemp(((WorldObjectOrbitingShip)___map.Parent).GroundTile);
		}
	}

	[HarmonyPatch(typeof(MapTemperature), "SeasonalTemp", MethodType.Getter)]
	public static class HoverSeasonalTemperature
	{
		public static void Postfix(Map ___map, ref float __result)
		{
			if (HoverFlight.IsHovering(___map))
				__result = Find.World.tileTemperatures.GetSeasonalTemp(((WorldObjectOrbitingShip)___map.Parent).GroundTile);
		}
	}

	//---- falling, see HoverFlight.DropPawnsOffShip

	//nobody looks for work or a place outside. What is being built there can be reached from the ship
	[HarmonyPatch(typeof(ForbidUtility), "InAllowedArea")]
	public static class OpenAirNotAllowed
	{
		public static void Postfix(IntVec3 c, Pawn forPawn, ref bool __result)
		{
			if (__result && HoverFlight.IsOpenAir(c, forPawn.MapHeld) && !c.GetThingList(forPawn.MapHeld).Any(t => t is Blueprint || t is Frame))
				__result = false;
		}
	}

	//only a drafted pawn who was sent outside steps off the ship, all others stop at the edge
	[HarmonyPatch(typeof(Pawn_PathFollower), "SetupMoveIntoNextCell")]
	public static class StopAtEdgeOfHoveringShip
	{
		private static readonly Action<Pawn_PathFollower> PatherFailed = AccessTools.MethodDelegate<Action<Pawn_PathFollower>>(AccessTools.Method(typeof(Pawn_PathFollower), "PatherFailed"));

		public static void Postfix(Pawn_PathFollower __instance, Pawn ___pawn)
		{
			Map map = ___pawn.Map;
			if (!__instance.Moving || !HoverFlight.IsOpenAir(__instance.nextCell, map) || !HoverFlight.CanFall(___pawn) || HoverFlight.IsOpenAir(___pawn.Position, map))
				return;
			if (___pawn.Drafted && HoverFlight.IsOpenAir(__instance.Destination.Cell, map))
				return;
			PatherFailed(__instance);
		}
	}

	//who stands in the same cell as someone else is moved to a free one without a walk
	[HarmonyPatch(typeof(CellFinder), "GetAdjacentCardinalCellsForBestStandCell")]
	public static class NoPushOffHoveringShip
	{
		public static IEnumerable<IntVec3> Postfix(IEnumerable<IntVec3> __result, Pawn pawn)
		{
			if (!HoverFlight.IsHovering(pawn.Map) || HoverFlight.IsOpenAir(pawn.Position, pawn.Map))
				return __result;
			return __result.Where(c => !HoverFlight.IsOpenAir(c, pawn.Map));
		}
	}

	//the same for who is stuck in a door that closed
	[HarmonyPatch(typeof(Pawn_PathFollower), "PawnCanOccupy")]
	public static class NoRecoveryIntoOpenAir
	{
		public static void Postfix(IntVec3 c, Pawn ___pawn, ref bool __result)
		{
			if (__result && HoverFlight.IsOpenAir(c, ___pawn.Map) && !HoverFlight.IsOpenAir(___pawn.Position, ___pawn.Map))
				__result = false;
		}
	}

	//a group that is sent to the deck does not spread into the air
	[HarmonyPatch(typeof(RCellFinder), "BestOrderedGotoDestNear")]
	public static class NoOrderedDestInOpenAir
	{
		public static void Prefix(IntVec3 root, Pawn searcher, ref Predicate<IntVec3> cellValidator)
		{
			Map map = searcher.Map;
			if (!HoverFlight.IsHovering(map) || HoverFlight.IsOpenAir(root, map))
				return;
			Predicate<IntVec3> validator = cellValidator;
			cellValidator = c => !HoverFlight.IsOpenAir(c, map) && (validator == null || validator(c));
		}
	}

	//the oxygen harvester works where there is air
	[HarmonyPatch]
	public static class HoverAirForHarvesters
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.OxygenPipeNet:PostMake");
		}
		public static void Postfix(PipeSystem.PipeNet __instance)
		{
			if (HoverFlight.IsHovering(__instance.map))
				((OxygenPipeNet)__instance).noAtmosphere = false;
		}
	}

	//nobody runs out of air on a hovering ship
	[HarmonyPatch]
	public static class NoOxygenAlertWhileHovering
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.Alert_LowOxygen:MapWithLowOxygen");
		}
		public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			return instructions.MethodReplacer(AccessTools.PropertyGetter(typeof(Map), "Biome"), AccessTools.Method(typeof(NoOxygenAlertWhileHovering), "BiomeOf"));
		}
		//maps without a biome are skipped
		public static BiomeDef BiomeOf(Map map)
		{
			return HoverFlight.IsHovering(map) ? null : map.Biome;
		}
	}

	//---- world map. The world object keeps its tile in orbit, there is none for it on the ground

	//seen in the view of the planet and not in the view of the orbit
	[HarmonyPatch(typeof(WorldObjectSelectionUtility), "HiddenBehindTerrainNow")]
	public static class HoverIconInPlanetView
	{
		public static void Postfix(WorldObject o, ref bool __result)
		{
			if (HoverFlight.IsHovering(o))
				__result = !PlanetLayer.Selected.IsRootSurface || WorldRendererUtility.HiddenBehindTerrainNow(o.DrawPos);
		}
	}

	//its tile in orbit can be clicked there, but the ship is not at it
	[HarmonyPatch(typeof(GenWorldUI), "WorldObjectsUnderMouse")]
	public static class NoHoveringShipUnderMouseInOrbitView
	{
		public static void Postfix(List<WorldObject> __result)
		{
			__result.RemoveAll(o => HoverFlight.IsHovering(o) && o.HiddenBehindTerrainNow());
		}
	}

	//objects of another layer are faint and can not be clicked
	[HarmonyPatch(typeof(ExpandableWorldObjectsUtility), "TransitionPct")]
	public static class HoverIconFullyVisible
	{
		public static void Postfix(WorldObject wo, ref float __result)
		{
			if (HoverFlight.IsHovering(wo))
				__result = 1f;
		}
	}

	//the camera goes to the ship in the view of the planet, not to its tile in orbit
	[HarmonyPatch(typeof(WorldCameraDriver), "JumpTo", typeof(PlanetTile))]
	public static class JumpToHoveringShip
	{
		public static bool Prefix(WorldCameraDriver __instance, PlanetTile tile)
		{
			WorldObject ship = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.Tile == tile && HoverFlight.IsHovering(o));
			if (ship == null)
				return true;
			__instance.JumpTo(ship.DrawPos);
			PlanetLayer.Selected = Find.WorldGrid.Surface;
			return false;
		}
	}
}
