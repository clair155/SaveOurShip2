using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace SaveOurShip2
{
	//The pilot console asks for the destination on the world map, like the one of a vanilla gravship.
	//From orbit the ship flies down as before (ShipMapComp.TransitSlowTick), a missing map is made when it arrives.
	//From the ground it travels like a gravship, without going to orbit.
	[StaticConstructorOnStartup]
	public static class ShipDestination
	{
		private const float GravshipSpeed = 0.00025f; //Gravship.TravelSpeed, radians per tick

		private static readonly Texture2D MouseAttachment = ContentFinder<Texture2D>.Get("UI/Overlays/LaunchableMouseAttachment");
		private static readonly StringBuilder reason = new StringBuilder();

		//---- buttons of the pilot console

		public static Command_Action LandCommand(Building_ShipBridge bridge)
		{
			Command_Action command = Command("SoS.LandAnywhere", delegate { ChooseLandingPlace(bridge); });
			if (ShipCountdown.CountingDown || !bridge.Ship.HasPilotRCSAndFuel(ShipInteriorMod2.pctFuelLand, false))
				command.Disable(bridge.Ship.MoveFailReason(ShipInteriorMod2.pctFuelLand, false));
			return command;
		}

		public static Command_Action TravelCommand(Building_ShipBridge bridge)
		{
			Command_Action command = Command("SoS.FlyToPlace", delegate { ChooseTravelTarget(bridge); });
			string failReason = ShipInFlight.AnyOnTheWorld ? (string)"SoS.OtherShipFlies".Translate() : FindLaunchFailReasons.Reasons(bridge, true).FirstOrDefault();
			if (failReason != null)
				command.Disable(failReason);
			return command;
		}

		private static Command_Action Command(string key, Action action)
		{
			return new Command_Action
			{
				groupable = false,
				action = action,
				defaultLabel = key.Translate(),
				defaultDesc = (key + "Desc").Translate(),
				icon = ContentFinder<Texture2D>.Get("UI/Planet_Landing_Icon")
			};
		}

		//---- tile picker

		private static void ChooseLandingPlace(Building_ShipBridge bridge)
		{
			SpaceShipCache ship = bridge.Ship;
			Choose(bridge, delegate (PlanetTile tile, out float fuel) { return DescentTicks(ship, PosOf(tile), out fuel); }, delegate (PlanetTile tile)
			{
				Action fly = delegate
				{
					ShipInteriorMod2.GravFieldWarning(delegate
					{
						ShipInteriorMod2.LeftBehindWarning(delegate
						{
							ShipInteriorMod2.UnDockWarning(delegate { ship.TryApproachingToMap(ShipInteriorMod2.pctFuelLand, Find.WorldObjects.MapParentAt(tile)?.Map, tile); }, bridge.mapComp, bridge.ShipIndex);
						}, ship);
					}, ship);
				};
				DescentTicks(ship, PosOf(tile), out float needed);
				float stored = ship.FuelNeeded(false);
				if (needed <= stored)
					fly();
				else
					Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("SoS.FlightFuelWarning".Translate(needed.ToString("F0"), stored.ToString("F0")), fly, true));
			});
		}

		private static void ChooseTravelTarget(Building_ShipBridge bridge)
		{
			SpaceShipCache ship = bridge.Ship;
			Choose(bridge, delegate (PlanetTile tile, out float fuel)
			{
				fuel = ship.TravelFuel;
				return TravelTicks(bridge.Map.Tile, tile);
			}, delegate (PlanetTile tile)
			{
				ShipInteriorMod2.GravFieldWarning(delegate { ShipInteriorMod2.BeginLaunchRitual(bridge, false, false, tile); }, ship);
			});
		}

		private delegate float Flight(PlanetTile tile, out float fuel); //gives the ticks

		//same as CompPilotConsole.StartChoosingDestination_NewTemp, but a SOS2 ship can reach every tile and pays by its mass
		private static void Choose(Building_ShipBridge bridge, Flight flight, Action<PlanetTile> chosen)
		{
			CameraJumper.TryJump(CameraJumper.GetWorldTarget(bridge));
			Find.WorldSelector.ClearSelection();
			Find.TilePicker.StartTargeting_NewTemp(delegate (PlanetTile tile)
			{
				string problem = Problem(bridge.Ship, tile);
				if (problem != null)
					Messages.Message(problem, MessageTypeDefOf.RejectInput, false);
				return problem == null;
			}, delegate (PlanetTile tile)
			{
				//without a grav engine the game does not warn about settlements, captured ships have none
				Building_GravEngine engine = bridge.Ship.GravEngine ?? (tile.LayerDef.isSpace ? null : (Building_GravEngine)ThingMaker.MakeThing(ResourceBank.ThingDefOf.TempGravEngine));
				SettlementProximityGoodwillUtility.CheckConfirmSettle(tile, delegate
				{
					CameraJumper.TryJump(bridge, CameraJumper.MovementMode.Cut);
					chosen(tile);
				}, delegate { Choose(bridge, flight, chosen); }, engine);
			}, delegate { DrawFlightInfo(bridge.Ship, flight); }, null, true, delegate
			{
				CameraJumper.TryJump(bridge, CameraJumper.MovementMode.Cut);
			}, "ChooseWhereToLand".Translate(), showRandomButton: false, selectTileBehindObject: true, hideFormCaravanGizmo: true, canCancel: true, noTileChosenMessage: "MessageNoLandingSiteSelected".Translate());
			if (bridge.Map.IsSOS2Space()) //the world object of the ship is on the orbit layer
			{
				PlanetLayer.Selected = Find.WorldGrid.Surface;
				Find.WorldCameraDriver.JumpTo(bridge.Map.Parent.DrawPos);
			}
		}

		private static void DrawFlightInfo(SpaceShipCache ship, Flight flight)
		{
			Vector2 mouse = Event.current.mousePosition;
			GUI.DrawTexture(new Rect(mouse.x + 8f, mouse.y + 8f, 32f, 32f), MouseAttachment);
			WorldObject selected = Find.WorldSelector.SingleSelectedObject;
			PlanetTile mouseTile = GenWorld.MouseTile();
			PlanetTile tile = mouseTile.Valid || selected == null ? mouseTile : selected.Tile;
			if (!tile.Valid)
				return;
			float ticks = flight(tile, out float fuel);
			float stored = ship.FuelNeeded(false);
			string text = "SoS.FlightInfo".Translate(fuel.ToString("F0"), stored.ToString("F0"), Mathf.CeilToInt(ticks).ToStringTicksToPeriod());
			Color color = fuel <= stored ? Color.white : ColorLibrary.RedReadable;
			if (mouseTile.Valid)
				Widgets.MouseAttachedLabel(text, 0f, 0f, color);
			else
				Widgets.WorldAttachedLabel(selected.DrawPos, text, 0f, 0f, color);
		}

		//why the ship can not land there, null if it can
		private static string Problem(SpaceShipCache ship, PlanetTile tile)
		{
			Map map = ship.Map;
			if (!tile.Valid)
				return "CannotLaunchDestination".Translate();
			if (!map.IsSOS2Space() && tile == map.Tile && !map.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor))
				return "CannotLandOnSameTile".Translate();
			MapParent parent = Find.WorldObjects.MapParentAt(tile);
			if (parent != null)
			{
				if (parent.RequiresSignalJammerToReach && !(ship.GravEngine?.HasSignalJammer ?? false))
					return "TransportPodDestinationRequiresSignalJammer".Translate();
				if (parent.IsSpaceMapParent() || (parent.HasMap && parent.Map.IsTempIncidentMap)) //ships and wrecks of SOS2 are reached in other ways
					return "TileOccupied".Translate();
			}
			else if (NothingAt(tile))
				return "SoS.NothingToLandOn".Translate();
			CellRect room = Room(MapSize(parent), tile);
			CellRect bounds = CellRect.FromCellList(ship.Area);
			if (bounds.Width > room.Width || bounds.Height > room.Height)
				return "SoS.ShipTooBigToLand".Translate();
			if (parent != null && parent.HasMap)
				return null;
			reason.Clear();
			return TileFinder.IsValidTileForNewSettlement(tile, reason, true) ? null : reason.ToString();
		}

		public static bool NothingAt(PlanetTile tile)
		{
			return tile.Valid && tile.LayerDef.isSpace && Find.WorldObjects.MapParentAt(tile) == null;
		}

		//size of the map there, GravshipUtility.ArriveNewMap makes a new one like this
		private static IntVec3 MapSize(MapParent parent)
		{
			if (parent != null && parent.HasMap)
				return parent.Map.Size;
			IntVec3 size = parent?.def.overrideMapSize ?? Find.World.info.initialMapSize;
			if (parent is Site site)
			{
				IntVec3 min = site.MainSitePartDef.minMapSize ?? IntVec3.Zero;
				size.x = Mathf.Max(size.x, site.PreferredMapSize.x, min.x);
				size.z = Mathf.Max(size.z, site.PreferredMapSize.z, min.z);
			}
			return size;
		}

		//the part of a map where a gravship can stand
		private static CellRect Room(IntVec3 mapSize, PlanetTile tile)
		{
			return new CellRect(0, 0, mapSize.x, mapSize.z).ContractedBy(tile.LayerDef.ignoreNoBuildArea ? 1 : 10); //GenGrid.InNoBuildEdgeArea
		}

		//place for the landing marker on a new map. The player can still move it, but a big ship may fit nowhere else
		public static IntVec3 FindLandingSpot(Gravship gravship, Map map)
		{
			HashSet<IntVec3> cells = gravship.OccupiedRects.SelectMany(r => r.Cells).ToHashSet();
			CellRect bounds = CellRect.FromCellList(cells);
			CellRect room = Room(map.Size, map.Tile);
			IntRange x = new IntRange(room.minX - bounds.minX, room.maxX - bounds.maxX);
			IntRange z = new IntRange(room.minZ - bounds.minZ, room.maxZ - bounds.maxZ);
			IntVec3 best = MapGenerator.PlayerStartSpotValid ? MapGenerator.PlayerStartSpot : new IntVec3((x.min + x.max) / 2, 0, (z.min + z.max) / 2);
			long lowest = Obstacles(best, cells, map, long.MaxValue);
			for (int i = 0; i < 200 && lowest > 0; i++)
			{
				IntVec3 spot = new IntVec3(x.RandomInRange, 0, z.RandomInRange);
				long obstacles = Obstacles(spot, cells, map, lowest);
				if (obstacles < lowest)
				{
					lowest = obstacles;
					best = spot;
				}
			}
			if (lowest > 0 && !map.Tile.LayerDef.isSpace)
				MakeRoom(cells.Select(c => best + c), map);
			return best;
		}

		//how bad a place is, counted until the limit is reached. Water can be filled up, what was built for a quest should not be crushed, and everything else that refuses the ship is much worse
		private static long Obstacles(IntVec3 spot, HashSet<IntVec3> cells, Map map, long limit)
		{
			List<CellRect> usedRects = MapGenerator.UsedRects;
			long count = 0;
			foreach (IntVec3 cell in cells.Select(c => spot + c))
			{
				if (usedRects.Any(r => r.Contains(cell)))
					count += 1000;
				if (!Designator_MoveGravship.IsValidCell(cell, map).Accepted)
				{
					bool onlyTerrain = cell.InBounds(map) && !cell.InNoBuildEdgeArea(map) && !map.landingBlockers.Any(b => b.Contains(cell)) && !ShipFloor.At(map, cell)
						&& cell.GetThingList(map).All(t => t.def.destroyable);
					count += onlyTerrain ? 1 : 1000000;
				}
				if (count >= limit)
					break;
			}
			return count;
		}

		//only what refuses the ship goes away, Vanilla Gravship Expanded asks the player before the ship crushes the rest
		private static void MakeRoom(IEnumerable<IntVec3> cells, Map map)
		{
			Thing.allowDestroyNonDestroyable = true; //geysers
			try
			{
				foreach (IntVec3 cell in cells)
				{
					if (!cell.InBounds(map) || Designator_MoveGravship.IsValidCell(cell, map).Accepted)
						continue;
					bool otherShip = ShipFloor.At(map, cell);
					foreach (Thing thing in cell.GetThingList(map).Where(t => !t.def.destroyable || (otherShip && t is Building)).ToList())
						thing.Destroy();
					if (otherShip)
						ShipFloor.Cut(map, cell);
					if (!GenConstruct.CanBuildOnTerrain(TerrainDefOf.Substructure, cell, map, Rot4.North))
						map.terrainGrid.SetTerrain(cell, GravshipPlacementUtility.GetReplacementTerrain(cell.GetTerrain(map), map) ?? map.Biome.TerrainForAffordance(TerrainAffordanceDefOf.Medium));
				}
			}
			finally
			{
				Thing.allowDestroyNonDestroyable = false;
			}
		}

		//---- from orbit

		public static Vector3 PosOf(PlanetTile tile)
		{
			return Find.WorldGrid.GetTileCenter(tile);
		}

		//the place where the ship of this map will land, null if it does not fly to one
		public static Vector3? LandingPos(ShipMapComp mapComp)
		{
			if (mapComp.MoveToMap != null)
				return mapComp.MoveToMap.Parent.DrawPos;
			return mapComp.Approaching && mapComp.MoveToTile.Valid ? PosOf(mapComp.MoveToTile) : (Vector3?)null;
		}

		public static string LandingLabel(ShipMapComp mapComp)
		{
			WorldObject target = mapComp.MoveToMap?.Parent ?? Find.WorldObjects.MapParentAt(mapComp.MoveToTile);
			return target?.LabelCap ?? (mapComp.MoveToTile.Valid ? mapComp.MoveToTile.Tile.PrimaryBiome.LabelCap.Resolve() : "");
		}

		//one step on the way to the target, around the planet and not through it
		public static Vector3 FlyTowards(Vector3 pos, Vector3 target, float step)
		{
			float distance = Vector3.Distance(pos, target);
			return distance <= step ? target : Vector3.Slerp(pos, target, step / distance);
		}

		//time and fuel to fly there and land. The engines burn all the way
		private static float DescentTicks(SpaceShipCache ship, Vector3 target, out float fuel)
		{
			fuel = ship.LandingFuel;
			if (ship.NeedsTransitMap)
				fuel += ship.MassActual * ShipInteriorMod2.pctFuelMap;
			float thrustRatio = ship.FlightThrustRatio;
			if (!(thrustRatio > 0f))
				return 0f;

			//FlyTowards covers the part (step / distance) of what is left in each tick
			Vector3 start = ship.Map.Parent.DrawPos;
			float WayAt(float left) => Vector3.Distance(Vector3.Slerp(target, start, left), target) / left;
			float slowPart = Mathf.Min(1f, WorldObjectOrbitingShip.SlowDownDistance / WayAt(0.01f));
			const int samples = 20;
			float way = 0f;
			for (int i = 0; i < samples; i++)
				way += WayAt(Mathf.Lerp(slowPart, 1f, (i + 0.5f) / samples)) * (1f - slowPart) / samples;
			return BurnTicks(ship, thrustRatio, way, OutputLevel(ship.Map), ref fuel)
				+ BurnTicks(ship, thrustRatio, Mathf.Min(WorldObjectOrbitingShip.SlowDownDistance, Vector3.Distance(start, target)), 1, ref fuel);
		}

		private static float BurnTicks(SpaceShipCache ship, float thrustRatio, float way, int outputLevel, ref float fuel)
		{
			float ticks = way / (ShipInteriorMod2.ShipMoveSpeed(outputLevel, thrustRatio) * 100f);
			ShipInteriorMod2.EngineConsumption(outputLevel, out float fuelFactor);
			fuel += ship.FlightFuelUse / thrustRatio * fuelFactor * ticks / 60f;
			return ticks;
		}

		public static int OutputLevel(Map map)
		{
			return (map.Parent as WorldObjectOrbitingShip)?.outputLevel ?? 1;
		}

		//The ship is above a place without a map. The map is made like for a vanilla gravship, with free ground for the ship and its marker on it.
		//False if there is a map by now, or if the ship can not land there any more
		public static bool LandOnNewMap(ShipMapComp mapComp)
		{
			PlanetTile tile = mapComp.MoveToTile;
			if (!mapComp.Approaching || mapComp.Crashing || !tile.Valid || Find.Maps.Contains(mapComp.MoveToMap))
				return false;
			string problem = Problem(mapComp.MainShip, tile);
			if (problem != null)
			{
				Messages.Message(problem, MessageTypeDefOf.NegativeEvent);
				return false;
			}
			mapComp.MoveToMap = Find.WorldObjects.MapParentAt(tile)?.Map;
			if (mapComp.MoveToMap != null)
				return false;
			LongEventHandler.QueueLongEvent(delegate
			{
				Gravship gravship = ShipInteriorMod2.PickUpForLanding(mapComp.MainShip, tile);
				((WorldObjectOrbitingShip)mapComp.map.Parent).movingDrawPos = false;
				mapComp.Approaching = false;
				if (gravship == null)
					return;
				ShipInteriorMod2.MoveShipFlag = false; //the things of the new map are not a part of the ship. PlaceGravship sets it again
				GravshipUtility.ArriveNewMap(gravship);
			}, "GeneratingMap", false, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
			return true;
		}

		//---- from the ground

		private static float TravelTicks(PlanetTile start, PlanetTile end)
		{
			return GenMath.SphericalDistance(PosOf(start).normalized, PosOf(end).normalized) / GravshipSpeed;
		}

		//after the launch ritual, same as CompPilotConsole does it
		public static void Travel(Building_ShipBridge bridge, PlanetTile tile)
		{
			Building_GravEngine engine = bridge.Map == null ? null : bridge.Ship?.GravEngine;
			if (engine == null || ShipInteriorMod2.OtherShipOnItsWay())
				return;
			string problem = ShipInFlight.AnyOnTheWorld ? (string)"SoS.OtherShipFlies".Translate() : Problem(bridge.Ship, tile); //the ritual took a while
			if (problem != null)
			{
				Messages.Message("GravshipLaunchInterrupted".Translate() + " " + problem, bridge, MessageTypeDefOf.NegativeEvent);
				return;
			}
			if (tile.LayerDef.isSpace)
				ShipInteriorMod2.CloseHull(bridge.Ship.CarriedBuildings);
			WorldComponent_GravshipController.DestroyTreesAroundSubstructure(bridge.Map, engine.ValidSubstructure);
			Find.World.renderer.wantedMode = WorldRenderMode.None;
			engine.ConsumeFuel(tile); //only the cooldown, a SOS2 ship pays by its mass (PickUpShip)
			Find.GravshipController.InitiateTakeoff(engine, tile);
			SoundDefOf.Gravship_Launch.PlayOneShotOnCamera();
		}
	}

	//engines and fuel for flights
	public partial class SpaceShipCache
	{
		//these lift the ship off the ground
		public IEnumerable<CompEngineTrail> TakeoffEngines => Engines.Where(e => e.ReadyForLaunch && e.Props.takeOff);
		//these burn when the ship moves in space, see MoveAtThrustToWeight
		private IEnumerable<CompEngineTrail> FlightEngines
		{
			get
			{
				if (Engines.NullOrEmpty())
					return Enumerable.Empty<CompEngineTrail>();
				Rot4 rot = new Rot4(NeedsTransitMap ? Rot : mapComp.EngineRot); //alone on its transit map a ship flies the way it faces
				return Engines.Where(e => e.CanFire(rot));
			}
		}
		public float FlightThrustRatio => ThrustToWeight(FlightEngines.Sum(e => e.PreciseThrust));
		public float FlightFuelUse => FlightEngines.Sum(e => e.PodFueled ? e.Props.fuelUse * 2 : e.Props.fuelUse); //in a second
		//what the grav engine lifts, other parts of the ship stay on the ground
		public IEnumerable<Building> CarriedBuildings => Buildings.Where(b => GravEngine.ValidSubstructureAt(b.Position));
		//anything else on the map stays behind when the ship flies away
		public bool NeedsTransitMap => !Map.IsSOS2Space() || mapComp.ShipsOnMap.Count > 1 || Map.mapPawns.AllPawnsSpawned.Any(p => !mapComp.MapShipCells.ContainsKey(p.Position));

		public float TakeoffFuel => MassTakeoff * (ShipInteriorMod2.pctFuelTakeoff - ShipInteriorMod2.pctFuelTakeoffPerOptimizer * EffectiveFuelOptimizerCount);
		public float LandingFuel => MassActual * ShipInteriorMod2.pctFuelLand;
		public float TravelFuel => TakeoffFuel + LandingFuel;
		//null is a new map
		public float FuelToReach(Map targetMap)
		{
			if (!Map.IsSOS2Space())
				return TakeoffFuel;
			if (targetMap == null || !targetMap.IsSOS2Space())
				return LandingFuel;
			return MassActual * (targetMap == Map ? ShipInteriorMod2.pctFuelLocal : ShipInteriorMod2.pctFuelMap);
		}
	}
}
