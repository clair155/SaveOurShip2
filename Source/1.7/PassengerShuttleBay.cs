using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Vehicles;
using Verse;

namespace SaveOurShip2
{
	//The passenger shuttle of Odyssey on the shuttle bays of a ship. It lands there with CanLandShuttleOnBay
	public static class PassengerShuttleBay
	{
		public static bool ThroughRoof; //there is no other place left

		//something on the bay that a shuttle can not land on, pipes and cables under the bay do not matter
		public static Thing ObstacleAt(IntVec3 cell, Map map, Thing bay)
		{
			return cell.GetThingList(map).FirstOrDefault(t => t != bay && (t is IActiveTransporter || t is Skyfaller || t is VehiclePawn || (t.def.category == ThingCategory.Building && t.def.passability != Traversability.Standable)));
		}
		//the roof of a ship holds the air, only a bay opens it
		public static bool UnderShipRoof(IntVec3 cell, Map map)
		{
			return !ThroughRoof && map.roofGrid.RoofAt(cell) == ResourceBank.RoofDefOf.RoofShip && cell.GetFirstThingWithComp<CompShipBay>(map) == null;
		}
		public static bool IsAt(IntVec3 cell, Map map)
		{
			return cell.GetFirstThing<Building_PassengerShuttle>(map) != null;
		}
	}

	//When another shuttle has taken the bay in the meantime, the next free one is used. Without any free place the shuttle has to break through a roof,
	//it would crush the other one or be lost in space, where the bay was shot off
	[HarmonyPatch(typeof(TransportersArrivalActionUtility), "DropShuttle")]
	public static class LandOnFreeBay
	{
		public static void Prefix(ActiveTransporterInfo transporter, Map map, ref IntVec3 near, Rot4? rotation)
		{
			IntVec3 chosen = near;
			if (!chosen.InBounds(map))
				return;
			ThingDef shuttle = (transporter.GetShuttle()?.TryGetComp<CompShuttle>()?.Props.shipDef ?? TransportShipDefOf.Ship_Shuttle).shipThing;
			Rot4 rot = rotation ?? shuttle.defaultPlacingRot;
			bool CanLand(IntVec3 c) => RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere(c, map, shuttle, rot).Accepted;
			if (CanLand(chosen))
				return;
			ICollection<SpaceShipCache> ships = map.GetComponent<ShipMapComp>().ShipsOnMap.Values;
			if (chosen.GetFirstThingWithComp<CompShipBay>(map) != null)
				near = ships.SelectMany(s => s.Bays).SelectMany(b => b.parent.OccupiedRect()).OrderBy(c => c.DistanceToSquared(chosen)).Where(CanLand).FirstOrFallback(chosen);
			if (near != chosen || CellFinder.TryFindRandomCell(map, CanLand, out _))
				return;
			PassengerShuttleBay.ThroughRoof = true;
			if (!CellFinder.TryFindRandomCell(map, CanLand, out _)) //pipes in the floor of every room, the shuttle can stand on them
				near = ships.SelectMany(s => s.Area).OrderBy(c => c.DistanceToSquared(chosen)).Where(c => GenSpawn.CanSpawnAt(shuttle, c, map, rot, false)).FirstOrFallback(chosen);
		}
		public static void Finalizer()
		{
			PassengerShuttleBay.ThroughRoof = false;
		}
	}

	//The roof over a bay opens for everything that stands on the bay
	[HarmonyPatch(typeof(CompLaunchable), "AnyInGroupIsUnderRoof", MethodType.Getter)]
	public static class LaunchFromBay
	{
		public static void Postfix(CompLaunchable __instance, ref bool __result)
		{
			Map map = __instance.parent.Map;
			__result = __result && __instance.TransportersInGroup.Any(t => t.parent.Position.Roofed(map) && t.parent.Position.GetFirstThingWithComp<CompShipBay>(map) == null);
		}
	}
}
