using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace SaveOurShip2
{
	//A SOS2 ship that left its map as a gravship and has no new place yet. One can travel over the planet while others take off, land or move
	public class ShipInFlight
	{
		private static readonly ConditionalWeakTable<Building_GravEngine, ShipInFlight> Flights = new ConditionalWeakTable<Building_GravEngine, ShipInFlight>(); //not saved

		public readonly SpaceShipCache Ship;
		public readonly List<CompEngineTrail> Engines; //these lift the ship
		public readonly HashSet<IntVec3> GravArea; //this part of the map comes along
		public readonly Dictionary<IntVec3, Tuple<int, int>> OldCells = new Dictionary<IntVec3, Tuple<int, int>>(); //of the ship in the cache of its old map
		public bool TakeoffPaid; //flies to its landing place like a vanilla gravship. All others pay in their new place
		public bool Complete = true; //false if parts without a connection to the grav engine stay behind
		private bool leftCache;

		private ShipInFlight(SpaceShipCache ship, HashSet<IntVec3> gravArea)
		{
			Ship = ship;
			Engines = ship.TakeoffEngines.ToList();
			GravArea = gravArea;
		}

		public static ShipInFlight Start(Building_GravEngine engine, SpaceShipCache ship, HashSet<IntVec3> gravArea)
		{
			ShipInFlight flight = new ShipInFlight(ship, gravArea);
			Flights.AddOrUpdate(engine, flight);
			return flight;
		}
		//null if it is no SOS2 ship, or if the game was saved and loaded since the takeoff
		public static ShipInFlight Of(Gravship gravship)
		{
			return gravship?.Engine != null && Flights.TryGetValue(gravship.Engine, out ShipInFlight flight) ? flight : null;
		}
		public static void End(Building_GravEngine engine)
		{
			Flights.Remove(engine);
		}

		//the game counts only the people on one gravship, the others would be gone for ideoligions, quests and factions
		public static bool AnyOnTheWorld => Find.WorldObjects.AllWorldObjects.Any(o => o is Gravship);

		public void LeaveCache()
		{
			if (leftCache)
				return;
			leftCache = true;
			ShipMapComp mapComp = Ship.Map.GetComponent<ShipMapComp>();
			foreach (IntVec3 cell in Ship.Area)
			{
				if (!GravArea.Contains(cell))
				{
					Complete = false;
					continue;
				}
				if (mapComp.MapShipCells.TryGetValue(cell, out Tuple<int, int> indexAndPath))
					OldCells[cell] = indexAndPath;
				mapComp.MapShipCells.Remove(cell);
			}
			mapComp.ShipsOnMap.Remove(Ship.Index);
		}
		//the old place is free for others while the ship is on its way
		public void StartTravel()
		{
			LeaveCache();
			if (!Complete && Find.Maps.Contains(Ship.Map))
				Ship.Map.GetComponent<ShipMapComp>().RecacheFromRoots(); //what stayed behind is a new ship
			if (Ship.Map.IsSOS2Space())
				ShipInteriorMod2.RemoveSpaceMapIfEmpty(Ship.Map);
		}

		//the game knows only one gravship, and it does not save that the things of a gravship are moved and not built
		public static void SetCurrent(Gravship gravship)
		{
			Current.Game.Gravship = gravship;
			foreach (Thing thing in gravship.Things)
				thing.beingTransportedOnGravship = true;
			foreach (Pawn pawn in gravship.Pawns)
				pawn.beingTransportedOnGravship = true;
		}
		//a ship is in its new place, another one can still be on its way
		public static void ForgetCurrent()
		{
			Current.Game.Gravship = Find.WorldObjects.AllWorldObjects.OfType<Gravship>().FirstOrDefault();
		}
	}

	[HarmonyPatch]
	public static class ArrivingGravshipIsCurrent
	{
		public static IEnumerable<MethodBase> TargetMethods()
		{
			yield return AccessTools.Method(typeof(GravshipUtility), "ArriveExistingMap");
			yield return AccessTools.Method(typeof(GravshipUtility), "ArriveNewMap");
		}
		public static void Prefix(Gravship gravship)
		{
			ShipInFlight.SetCurrent(gravship);
		}
	}

	[HarmonyPatch(typeof(WorldComponent_GravshipController), "LandingEnded")]
	public static class OtherGravshipIsCurrent
	{
		public static void Postfix()
		{
			ShipInFlight.ForgetCurrent();
		}
	}

	//the map of an empty place in space gets the size of the gravship, but the game only looks how far it reaches to the east and north of its engine
	[HarmonyPatch(typeof(GetOrGenerateMapUtility), "GetOrGenerateMap", typeof(PlanetTile), typeof(IntVec3), typeof(WorldObjectDef), typeof(IEnumerable<GenStepWithParams>), typeof(bool))]
	public static class SpaceMapFitsGravship
	{
		public static void Prefix(ref IntVec3 size, WorldObjectDef suggestedMapParentDef)
		{
			if (suggestedMapParentDef == null || !suggestedMapParentDef.canResizeToGravship || Find.CurrentGravship == null)
				return;
			CellRect bounds = Find.CurrentGravship.Bounds;
			size.x = Mathf.Max(size.x, bounds.Width + 20);
			size.z = Mathf.Max(size.z, bounds.Height + 20);
		}
	}

	//The game looks for a random place, and Vanilla Gravship Expanded does not even know the size of the ship then. A new map has no button to fly on, so the ship has to fit somewhere
	[HarmonyPatch(typeof(GenStep_GravshipMarker), "Generate")]
	public static class MarkerWhereShipFits
	{
		[HarmonyPriority(Priority.First)] //Vanilla Gravship Expanded replaces the method
		public static void Prefix(Map map, GenStepParams parms)
		{
			if (parms.gravship != null)
				MapGenerator.PlayerStartSpot = ShipDestination.FindLandingSpot(parms.gravship, map);
		}
	}

	//mechs do not mind the vacuum and go for a walk off the deck. A moving ship leaves them behind, see KillAllOffShip.
	//Nobody minds the thin air next to a hovering ship either, but there is nothing to stand on
	[HarmonyPatch(typeof(RCellFinder), "RandomWanderDestFor")]
	public static class NoWalkOffMovingShip
	{
		public static void Postfix(Pawn pawn, ref IntVec3 __result)
		{
			if (pawn.Map.Parent is WorldObjectOrbitingShip ship && (ship.movingDrawPos || HoverFlight.IsHovering(ship)) && LeavesShip(pawn, __result))
				__result = pawn.Position;
		}
		private static bool LeavesShip(Pawn pawn, IntVec3 goal) //there is no way to another ship but through space
		{
			ShipMapComp mapComp = pawn.Map.GetComponent<ShipMapComp>();
			int ship = mapComp.ShipIndexOnVec(pawn.Position);
			return ship != -1 && mapComp.ShipIndexOnVec(goal) != ship;
		}
		//everyone on the deck who was about to leave it when the ship started
		public static void CallBack(Map map)
		{
			if (Current.ProgramState != ProgramState.Playing) //a ship that was moving in an old save
				return;
			foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.Where(p => p.pather != null && p.pather.Moving && LeavesShip(p, p.pather.Destination.Cell)).ToList())
				pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
		}
	}
}
