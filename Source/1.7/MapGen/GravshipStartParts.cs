using HarmonyLib;
using PipeSystem;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VanillaGravshipExpanded;
using Verse;

namespace SaveOurShip2
{
	//the start ships of Odyssey and Vanilla Gravship Expanded have no Save Our Ship 2 parts, this adds what a launch to orbit needs:
	//sensors, power at the pilot console and enough fuel
	[HarmonyPatch(typeof(ScenPart_PlayerPawnsArriveMethod), "DoGravship")]
	public static class GravshipStartParts
	{
		public static void Postfix(Map map)
		{
			Building_GravEngine gravEngine = map.listerBuildings.AllBuildingsColonistOfClass<Building_GravEngine>().FirstOrDefault();
			if (gravEngine == null)
				return;
			AddParts(gravEngine);
			//the mass of the ship is not known before the end of the map generation
			LongEventHandler.ExecuteWhenFinished(() => AddFuel(ShipInteriorMod2.GetShipFromGrav(gravEngine)));
		}

		public static void AddParts(Building_GravEngine gravEngine)
		{
			Map map = gravEngine.Map;
			HashSet<IntVec3> ship = new HashSet<IntVec3>();
			GravshipUtility.GetConnectedSubstructure(gravEngine, ship, int.MaxValue);
			List<Building> buildings = ship.SelectMany(c => c.GetThingList(map)).OfType<Building>().Distinct().ToList();
			Building_ShipBridge console = buildings.OfType<Building_ShipBridge>().FirstOrDefault();
			if (console == null)
				return;
			//the grav engine is a power plant too
			List<Building> powered = buildings.Where(b => b.TryGetComp<CompPowerPlant>() != null || b.TryGetComp<CompPowerBattery>() != null).ToList();
			if (!buildings.Any(b => b is Building_ShipSensor))
			{
				Building sensor = AddInside(ThingDefOf.Ship_SensorCluster, console.Faction, map, ship);
				if (sensor != null)
				{
					powered.Add(sensor);
					//would empty the battery in two days, a launch works without its power
					//not earlier, the custom structures of Vanilla Expanded Framework switch everything on at the end of the map generation
					LongEventHandler.ExecuteWhenFinished(() =>
					{
						CompFlickable flickable = sensor.TryGetComp<CompFlickable>();
						flickable.SwitchIsOn = false;
						flickable.wantSwitchOn = false;
					});
				}
			}
			foreach (Building building in powered)
				Connect(console, building, ThingDefOf.HiddenConduit, c => c.GetTransmitter(map) != null, map, ship);
			//the ship of Odyssey has no pipes between its tanks and thrusters
			List<CompResourceStorage> tanks = buildings.Select(b => b.TryGetComp<CompResourceStorage>()).Where(c => c?.Props.pipeNet == VGEDefOf.VGE_AstrofuelNet).ToList();
			foreach (CompResourceThruster thruster in buildings.Select(b => b.TryGetComp<CompResourceThruster>()).Where(c => c != null))
			{
				foreach (CompResourceStorage tank in tanks)
				{
					if (tank.PipeNet != thruster.PipeNet)
						Connect(thruster.parent, tank.parent, EP_DefOf.VGE_HiddenAstrofuelPipe, c => c.GetThingList(map).Any(t => HasPipe(t, VGEDefOf.VGE_AstrofuelNet)), map, ship);
				}
			}
		}

		//a bit more than the first launch needs
		private static void AddFuel(SpaceShipCache ship)
		{
			if (ship == null)
				return;
			float missing = ship.MassTakeoff * 2.2f - SpaceShipCache.FuelStored(ship.Engines);
			foreach (PipeNet pipeNet in ship.Engines.Select(e => e.FuelNet).Where(n => n != null).Distinct())
			{
				pipeNet.DistributeAmongStorage(missing, out float stored, allowOverflow: false);
				missing -= stored;
			}
		}

		//under a roof if possible, and in a corner or along a wall, so that nobody has to walk around it
		private static Building AddInside(ThingDef def, Faction faction, Map map, HashSet<IntVec3> ship)
		{
			HashSet<IntVec3> keepFree = ship.SelectMany(c => c.GetThingList(map)).Where(t => t.def.hasInteractionCell).Select(t => t.InteractionCell).ToHashSet();
			foreach (IntVec3 pos in ship.InRandomOrder().OrderByDescending(c => c.Roofed(map)).ThenByDescending(c => GenAdj.CellsAdjacent8Way(new TargetInfo(c, map)).Any(n => !n.Walkable(map))))
			{
				if (!pos.Standable(map) || keepFree.Contains(pos) || pos.GetFirstPawn(map) != null || pos.GetThingList(map).Any(t => t is Building) || BlocksWay(pos, map))
					continue;
				return Spawn(def, pos, faction, map);
			}
			Log.Warning("SOS2: no free place for " + def.defName + " on the gravship.");
			return null;
		}

		//else the free cells around it are next to each other, so there is a way from each of them to the others
		private static bool BlocksWay(IntVec3 pos, Map map)
		{
			CellRect around = CellRect.SingleCell(pos).ExpandedBy(1);
			if (around.Any(c => c.GetDoor(map) != null))
				return true;
			HashSet<IntVec3> free = around.Where(c => c != pos && c.Walkable(map)).ToHashSet();
			if (free.Count == 0)
				return true;
			HashSet<IntVec3> reached = new HashSet<IntVec3>();
			map.floodFiller.FloodFill(free.First(), (IntVec3 c) => free.Contains(c), (IntVec3 c) => { reached.Add(c); });
			return reached.Count < free.Count;
		}

		private static Building Spawn(ThingDef def, IntVec3 pos, Faction faction, Map map)
		{
			Building building = (Building)ThingMaker.MakeThing(def);
			building.SetFactionDirect(faction);
			return (Building)GenSpawn.Spawn(building, pos, map, WipeMode.VanishOrMoveAside);
		}

		private static bool HasPipe(Thing thing, PipeNetDef net)
		{
			return thing is ThingWithComps twc && twc.GetComps<CompResource>().Any(c => c.Props.pipeNet == net);
		}

		//conduits or pipes on the shortest way over the ship, walls of a gravship carry nothing
		private static void Connect(Thing from, Thing to, ThingDef line, Func<IntVec3, bool> hasLine, Map map, HashSet<IntVec3> ship)
		{
			Dictionary<IntVec3, IntVec3> cameFrom = from.OccupiedRect().ToDictionary(c => c, c => IntVec3.Invalid);
			Queue<IntVec3> open = new Queue<IntVec3>(cameFrom.Keys);
			while (open.Count > 0)
			{
				IntVec3 cell = open.Dequeue();
				if (to.OccupiedRect().Contains(cell))
				{
					for (; cell.IsValid; cell = cameFrom[cell])
					{
						if (!hasLine(cell))
							Spawn(line, cell, from.Faction, map);
					}
					return;
				}
				foreach (IntVec3 next in GenAdj.CellsAdjacentCardinal(cell, Rot4.North, IntVec2.One))
				{
					if (ship.Contains(next) && !cameFrom.ContainsKey(next))
					{
						cameFrom[next] = cell;
						open.Enqueue(next);
					}
				}
			}
		}
	}
}
