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
	//the start ships of Odyssey and Vanilla Gravship Expanded have no Save Our Ship 2 parts, this adds the ones that a launch to orbit needs:
	//an engine with fuel, sensors, and power at the pilot console
	[HarmonyPatch(typeof(ScenPart_PlayerPawnsArriveMethod), "DoGravship")]
	public static class GravshipStartParts
	{
		public static void Postfix(Map map)
		{
			Building_GravEngine gravEngine = map.listerBuildings.AllBuildingsColonistOfClass<Building_GravEngine>().FirstOrDefault();
			Building_ShipBridge console = map.listerBuildings.AllBuildingsColonistOfClass<Building_ShipBridge>().FirstOrDefault();
			if (gravEngine == null || console == null)
				return;
			HashSet<IntVec3> ship = new HashSet<IntVec3>();
			GravshipUtility.GetConnectedSubstructure(gravEngine, ship, int.MaxValue);
			List<Building> buildings = map.listerBuildings.allBuildingsColonist.Where(b => ship.Contains(b.Position)).ToList();
			//the grav engine is a power plant too
			List<Building> powered = buildings.Where(b => b.TryGetComp<CompPowerPlant>() != null || b.TryGetComp<CompPowerBattery>() != null).ToList();

			if (!buildings.Any(b => b is Building_ShipSensor))
			{
				Building sensor = AddInside(ThingDefOf.Ship_SensorCluster, map, ship);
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
			if (!buildings.Any(b => b.TryGetComp<CompEngineTrail>() != null))
			{
				Building engine = AddEngine(map, gravEngine, ship, buildings);
				if (engine == null)
				{
					Log.Warning("SOS2: no free place for an engine on the start ship.");
				}
				else
				{
					powered.Add(engine);
					AddFuel(map, engine, ship, buildings);
				}
			}
			foreach (Building building in powered)
				Connect(console, building, ThingDefOf.HiddenConduit, c => c.GetTransmitter(map) != null, map, ship);
		}

		//outside at the hull, side by side with the thrusters. Nothing of the ship is behind it and it is not behind a thruster
		private static Building AddEngine(Map map, Building_GravEngine gravEngine, HashSet<IntVec3> ship, List<Building> buildings)
		{
			ThingDef def = ResourceBank.ThingDefOf.Ship_Engine_Small;
			CompProperties_GravshipThruster props = def.GetCompProperties<CompProperties_GravshipThruster>();
			List<Building> thrusters = buildings.Where(b => b.TryGetComp<CompGravshipThruster>() != null).ToList();
			Rot4 rot = thrusters.FirstOrDefault()?.Rotation ?? Rot4.East;
			List<IntVec3> exhaust = new List<IntVec3>();
			HashSet<IntVec3> thrusterExhaust = new HashSet<IntVec3>();
			foreach (Building thruster in thrusters)
			{
				thruster.def.GetCompProperties<CompProperties_GravshipThruster>().GetExclusionZone(thruster.Position, thruster.Rotation, ref exhaust);
				thrusterExhaust.AddRange(exhaust);
			}
			IntVec3 best = IntVec3.Invalid;
			float bestCost = float.MaxValue;
			foreach (IntVec3 pos in CellRect.FromCellList(ship).ExpandedBy(def.size.z).ClipInsideMap(map))
			{
				CellRect rect = GenAdj.OccupiedRect(pos, rot, def.size);
				if (!rect.InBounds(map) || rect.Any(c => ship.Contains(c) || thrusterExhaust.Contains(c)))
					continue;
				int contacts = rect.MovedBy(rot.FacingCell).Count(ship.Contains); //cells of the ship in front of it
				if (contacts == 0 || rect.ExpandedBy(1).Any(c => c.InBounds(map) && c.GetDoor(map) != null))
					continue;
				props.GetExclusionZone(pos, rot, ref exhaust);
				if (exhaust.Any(c => !c.InBounds(map) || ship.Contains(c)))
					continue;
				//in line with the grav engine if possible, and not at a corner
				float cost = (rect.CenterVector3 - gravEngine.TrueCenter()).RotatedBy(rot.Opposite).x;
				cost = Mathf.Abs(cost) + (contacts < def.size.x ? 100f : 0f);
				if (cost < bestCost)
				{
					bestCost = cost;
					best = pos;
				}
			}
			if (!best.IsValid)
				return null;
			HashSet<IntVec3> engineCells = GenAdj.OccupiedRect(best, rot, def.size).ToHashSet();
			props.GetExclusionZone(best, rot, ref exhaust);
			HashSet<IntVec3> clearCells = engineCells.Union(exhaust).ToHashSet();
			GravshipPlacementUtility.ClearAreaForGravship(map, IntVec3.Zero, clearCells);
			MapGenerator.GetOrGenerateVar<List<CellRect>>("UsedRects").Add(CellRect.FromCellList(clearCells));
			foreach (IntVec3 cell in engineCells)
			{
				map.terrainGrid.SetFoundation(cell, TerrainDefOf.Substructure);
				map.areaManager.Home[cell] = true;
				ship.Add(cell);
			}
			return Spawn(def, best, rot, map);
		}

		//a full engine and enough in the tanks for the first launch
		private static void AddFuel(Map map, Building engine, HashSet<IntVec3> ship, List<Building> buildings)
		{
			CompRefuelable engineFuel = engine.TryGetComp<CompRefuelable>();
			engineFuel.Refuel(engineFuel.Props.fuelCapacity);
			List<CompResourceStorage> tanks = buildings.Select(b => b.TryGetComp<CompResourceStorage>()).Where(c => c?.Props.pipeNet == VGEDefOf.VGE_AstrofuelNet).ToList();
			float missing = ship.Count + 100f - engineFuel.Fuel; //a start ship needs about one fuel per cell, the small ones up to 1.5
			while (tanks.Sum(t => t.Props.storageCapacity) < missing)
			{
				Building tank = AddInside(EP_DefOf.VGE_AuxiliaryAstrofuelTank, map, ship);
				if (tank == null)
					break;
				tanks.Add(tank.TryGetComp<CompResourceStorage>());
			}
			missing -= tanks.Sum(t => t.AmountStored);
			foreach (CompResourceStorage tank in tanks)
			{
				float amount = Mathf.Min(missing, tank.Props.storageCapacity - tank.AmountStored);
				if (amount > 0f)
				{
					tank.AddResource(amount);
					missing -= amount;
				}
				Connect(engine, tank.parent, EP_DefOf.VGE_HiddenAstrofuelPipe, c => c.GetThingList(map).Any(t => HasPipe(t, VGEDefOf.VGE_AstrofuelNet)), map, ship);
			}
		}

		//under a roof if possible, and in a corner or along a wall, so that nobody has to walk around it
		private static Building AddInside(ThingDef def, Map map, HashSet<IntVec3> ship)
		{
			HashSet<IntVec3> keepFree = map.listerBuildings.allBuildingsColonist.Where(b => b.def.hasInteractionCell).Select(b => b.InteractionCell).ToHashSet();
			foreach (IntVec3 pos in ship.InRandomOrder().OrderByDescending(c => c.Roofed(map)).ThenByDescending(c => GenAdj.CellsAdjacent8Way(new TargetInfo(c, map)).Any(n => !n.Walkable(map))))
			{
				if (!pos.Standable(map) || keepFree.Contains(pos) || pos.GetFirstPawn(map) != null || pos.GetThingList(map).Any(t => t is Building && !(t.TryGetComp<CompShipCachePart>()?.Props.Plating ?? false)) || BlocksWay(pos, map))
					continue;
				return Spawn(def, pos, Rot4.North, map);
			}
			Log.Warning("SOS2: no free place for " + def.defName + " on the start ship.");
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

		private static Building Spawn(ThingDef def, IntVec3 pos, Rot4 rot, Map map)
		{
			Building building = (Building)ThingMaker.MakeThing(def);
			building.SetFactionDirect(Faction.OfPlayer);
			return (Building)GenSpawn.Spawn(building, pos, map, rot, WipeMode.VanishOrMoveAside);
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
							Spawn(line, cell, Rot4.North, map);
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
