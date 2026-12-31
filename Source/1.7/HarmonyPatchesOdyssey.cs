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
using Verse.Sound;

namespace SaveOurShip2
{
	//SOS2 ships launch, land and move as gravships, these patches connect both systems

	//---- takeoff

	//the ship does not travel to a tile, it goes to its own space map and flies there
	[HarmonyPatch(typeof(WorldComponent_GravshipController), "TakeoffEnded")]
	public static class MakeShipNotTravel
	{
		public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			return instructions.MethodReplacer(AccessTools.Method(typeof(GravshipUtility), "TravelTo"), AccessTools.Method(typeof(MakeShipNotTravel), "TravelTo"));
		}

		[HarmonyPriority(Priority.First)] //Vanilla Gravship Expanded would ask if the player wants to settle in the empty space
		public static void Prefix(WorldComponent_GravshipController __instance)
		{
			if (__instance.map.IsSOS2Space()) //ShipInFlight.StartTravel removes it
				__instance.mapHasGravAnchor = true;
		}

		public static void TravelTo(Gravship gravship, PlanetTile oldTile, PlanetTile newTile)
		{
			if (!ShipInteriorMod2.LaunchShipFlag)
			{
				ShipInFlight.Of(gravship)?.StartTravel();
				GravshipUtility.TravelTo(gravship, oldTile, newTile);
				return;
			}
			//only keeps the ship until ShipMapComp puts it on its space map
			gravship.SetFaction(gravship.Engine.Faction);
			gravship.Tile = new PlanetTile(0);
			Find.WorldObjects.Add(gravship);
		}
	}

	//a launched ship has no destination, it does not move and is drawn at its tile
	[HarmonyPatch(typeof(Gravship), "TickInterval")]
	public static class DisableTick
	{
		public static bool Prefix(Gravship __instance)
		{
			//two ships can not arrive in the same tick, the second landing marker would replace the first one
			return __instance.destinationTile.Valid && !ShipInteriorMod2.ShipOnItsWay && !ShipInteriorMod2.LaunchShipFlag && !LongEventHandler.AnyEventNowOrWaiting;
		}
	}

	[HarmonyPatch(typeof(Gravship), "DrawPos", MethodType.Getter)]
	public static class DisableDrawPos
	{
		public static bool Prefix(Gravship __instance, ref Vector3 __result)
		{
			if (__instance.destinationTile.Valid)
				return true;
			__result = Find.WorldGrid.GetTileCenter(__instance.Tile);
			return false;
		}
	}

	//ships that are moved by an AI core or a temporary engine have no pilot console
	[HarmonyPatch(typeof(Gravship), "DetermineLaunchDirection")]
	public static class IfNoCore
	{
		public static bool Prefix(Gravship __instance)
		{
			if (__instance.PilotConsole != null)
				return true;
			if (__instance.launchDirection == IntVec3.Zero)
				__instance.launchDirection = Rot4.North.AsIntVec3;
			return false;
		}
	}

	//ship corners have no floor, space is visible behind them. The engines of most ships that are not built by the player have none too
	//they are still a part of the ship, and so is a floor that only they connect to the rest of it
	[HarmonyPatch(typeof(GravshipUtility), "GetConnectedSubstructure")]
	public static class AddPartsWithoutFloor
	{
		public static void Postfix(Building_GravEngine engine, HashSet<IntVec3> cells, int maxCells, bool requireInsideFootprint)
		{
			SpaceShipCache ship = ShipInteriorMod2.GetShipFromGrav(engine);
			if (ship == null)
				return;
			List<CellRect> parts = new List<CellRect>();
			foreach (Building part in ship.Parts)
			{
				if (part.Spawned && !part.def.building.isAttachment && part.OccupiedRect().Any(c => !HasFloor(c, part.Map)))
					parts.Add(part.OccupiedRect());
			}
			int floor = cells.Count;
			bool added = true;
			while (added) //a corner can also hang on another corner
			{
				added = false;
				for (int i = parts.Count - 1; i >= 0; i--)
				{
					if (!parts[i].AdjacentCellsCardinal.Any(cells.Contains))
						continue;
					floor += AddFloor(parts[i], ship, engine.Map, cells, maxCells - floor, requireInsideFootprint);
					cells.AddRange(parts[i].Cells);
					parts.RemoveAt(i);
					added = true;
				}
			}
		}

		public static bool HasFloor(IntVec3 cell, Map map)
		{
			return map.terrainGrid.FoundationAt(cell)?.IsSubstructure ?? false;
		}

		private static int AddFloor(CellRect part, SpaceShipCache ship, Map map, HashSet<IntVec3> cells, int maxCells, bool requireInsideFootprint)
		{
			int added = 0;
			Queue<IntVec3> open = new Queue<IntVec3>(part.Cells.Concat(part.AdjacentCellsCardinal));
			while (open.Count > 0 && added < maxCells)
			{
				IntVec3 cell = open.Dequeue();
				if (cells.Contains(cell) || !ship.Area.Contains(cell) || !HasFloor(cell, map) || (requireInsideFootprint && !GravshipUtility.InsideFootprint(cell, map)))
					continue;
				cells.Add(cell);
				added++;
				foreach (IntVec3 dir in GenAdj.CardinalDirections)
					open.Enqueue(cell + dir);
			}
			return added;
		}
	}

	//every link that a part gets or loses makes the engine search all its cells again, on a big ship many times for one lost wall.
	//The cells only change with the floor, the parts without floor and the size of the grav field
	[HarmonyPatch(typeof(Building_GravEngine), "UpdateSubstructureIfNeeded")]
	public static class KeepConnectedSubstructure
	{
		private class Search
		{
			public ShipMapComp mapComp;
			public int floorVersion;
			public IntVec3 position;
			public SpaceShipCache ship;
			public int shipCells;
			public int support;
			public bool drawn;
		}
		private static readonly ConditionalWeakTable<Building_GravEngine, Search> searches = new ConditionalWeakTable<Building_GravEngine, Search>();

		public static void Forget(Building_GravEngine engine)
		{
			searches.Remove(engine);
		}
		//all cells of the engine, without the limit of the grav field
		public static HashSet<IntVec3> AllCells(Building_GravEngine engine)
		{
			return engine.substructureDirty && StillValid(engine, out _) ? engine.allConnectedSubstructure : engine.AllConnectedSubstructureNoRegen;
		}
		private static bool StillValid(Building_GravEngine engine, out Search search)
		{
			if (!engine.Spawned || !searches.TryGetValue(engine, out search))
			{
				search = null;
				return false;
			}
			if (search.mapComp.map != engine.Map || search.floorVersion != search.mapComp.floorVersion || search.position != engine.Position)
				return false;
			SpaceShipCache ship = ShipInteriorMod2.GetShipFromGrav(engine);
			return search.ship == ship && search.shipCells == (ship?.Area.Count ?? 0);
		}

		[HarmonyPriority(Priority.First)] //others draw the ship again when the engine is dirty
		public static void Prefix(Building_GravEngine __instance, bool regenerateSectionLayers, out int? __state)
		{
			__state = null;
			if (!__instance.substructureDirty || !__instance.Spawned)
				return;
			__instance.substructureDirty = false; //before the support is counted, same as in the search
			int support = (int)__instance.GetStatValue(StatDefOf.SubstructureSupport);
			if (StillValid(__instance, out Search search) && search.support == support && (search.drawn || !regenerateSectionLayers))
				return;
			__instance.substructureDirty = true;
			__state = support; //after the search other extenders can be in the field, then the next search gives more cells
		}
		public static void Postfix(Building_GravEngine __instance, bool regenerateSectionLayers, int? __state)
		{
			if (__state == null)
				return;
			Forget(__instance);
			ShipMapComp mapComp = __instance.Map?.GetComponent<ShipMapComp>();
			if (__instance.substructureDirty || mapComp == null)
				return;
			SpaceShipCache ship = ShipInteriorMod2.GetShipFromGrav(__instance);
			searches.Add(__instance, new Search
			{
				mapComp = mapComp,
				floorVersion = mapComp.floorVersion,
				position = __instance.Position,
				ship = ship,
				shipCells = ship?.Area.Count ?? 0,
				support = __state.Value,
				drawn = regenerateSectionLayers
			});
		}
	}
	[HarmonyPatch]
	public static class FloorChanged
	{
		public static IEnumerable<MethodBase> TargetMethods()
		{
			yield return AccessTools.Method(typeof(SubstructureGrid), "MarkDirty");
			yield return AccessTools.Method(typeof(TerrainGrid), "RemoveGravshipTerrainUnsafe");
		}
		public static void Postfix(Map ___map)
		{
			ShipMapComp mapComp = ___map.GetComponent<ShipMapComp>();
			if (mapComp != null) //not while the map is made
				mapComp.floorVersion++;
		}
	}

	[HarmonyPatch(typeof(Gravship), "CopyCellContents")]
	public static class LeaveGroundUnderParts
	{
		public static void Postfix(Gravship __instance)
		{
			foreach (IntVec3 cell in __instance.foundations.Where(f => f.Value == null).Select(f => f.Key).ToList())
			{
				__instance.foundations.Remove(cell);
				__instance.terrains.Remove(cell);
				__instance.terrainColors.Remove(cell);
			}
		}
	}

	//remember the ship before it leaves the map, a launch from the ground burns everything behind the engines
	[HarmonyPatch(typeof(GravshipUtility), "GenerateGravship")]
	public static class PickUpShip
	{
		public static void Prefix(Building_GravEngine engine)
		{
			ShipInFlight.End(engine);
			SpaceShipCache ship = ShipInteriorMod2.GetShipFromGrav(engine);
			if (ship == null)
				return;
			HashSet<IntVec3> gravArea = engine.ValidSubstructure.ToHashSet();
			foreach (Building building in ship.Buildings.Where(b => b.def.building.isAttachment)) //docking clamps have no floor, they come along with their wall
			{
				Thing wall = GenConstruct.GetWallAttachedTo(building);
				if (wall != null && gravArea.Contains(wall.Position))
					gravArea.Add(building.Position);
			}
			ShipInFlight flight = ShipInFlight.Start(engine, ship, gravArea);

			Map map = engine.Map;
			ShipMapComp mapComp = map.GetComponent<ShipMapComp>();
			bool moving = ShipInteriorMod2.MoveShipFlag;
			ShipInteriorMod2.MoveShipFlag = false; //the docking tubes of other ships are destroyed, not moved. Its own go when the airlock leaves the map
			foreach (Building_ShipAirlock airlock in mapComp.Docked.Where(a => a.dockedTo != null && mapComp.ShipIndexOnVec(a.dockedTo.Position) == ship.Index).ToList())
				airlock.DeSpawnDock();
			ShipInteriorMod2.MoveShipFlag = moving;
			if (map.IsSOS2Space())
				return;
			if (!moving && !ShipInteriorMod2.LaunchShipFlag)
			{
				SpaceShipCache.ConsumeFuel(flight.Engines, ship.TakeoffFuel);
				flight.TakeoffPaid = true;
			}
			foreach (CompEngineTrail shipEngine in flight.Engines)
				GenExplosion.DoExplosion(shipEngine.ExhaustPos, map, 3.9f, shipEngine.BurnsAstrofuel ? EP_DefOf.VGE_AstrofireDamage : DamageDefOf.Flame, null);
		}
	}

	//---- landing

	//the ship is in its new place: move its cache, use the fuel and connect it with the ships next to it
	[HarmonyPatch(typeof(WorldComponent_GravshipController), "PlaceGravship")]
	public static class PostSetupAfterPlacing
	{
		public static void Prefix()
		{
			ShipInteriorMod2.MoveShipFlag = true; //it is off if something else was moved or removed while the landing place was picked
		}
		//the postfix does not run after an error, the flags would stay on until a game is loaded
		public static void Finalizer(Exception __exception, Gravship gravship)
		{
			if (__exception == null)
				return;
			ShipInFlight.End(gravship.Engine);
			ShipInteriorMod2.ResetMoveFlags();
		}
		public static void Postfix(Gravship gravship, IntVec3 root, Map map)
		{
			ShipMapComp targetMapComp = map.GetComponent<ShipMapComp>();
			try
			{
				bool arrived = ShipInteriorMod2.ArriveShipFlag;
				ShipInFlight flight = ShipInFlight.Of(gravship);
				Map sourceMap = flight?.Ship.Map; //not known after loading
				bool sourceIsSpace = sourceMap == null || sourceMap.IsSOS2Space();
				bool takeoffPaid = flight?.TakeoffPaid ?? false;
				bool moved = takeoffPaid || map != sourceMap || root != gravship.originalPosition || gravship.Rotation != Rot4.North;
				if (flight == null) //saved while the ship was on its way, all of its parts are new here
					targetMapComp.RecacheFromRoots();
				else
					MoveCache(flight, gravship, root, map, targetMapComp);
				SpaceShipCache ship = flight?.Ship ?? ShipInteriorMod2.GetShipFromGrav(gravship.Engine);
				if (ship == null)
					return; //not a SOS2 ship
				if (flight == null)
					map.GetComponent<ShipFloorComp>()?.Moved(ship.Area);
				if (gravship.Engine.def == ResourceBank.ThingDefOf.TempGravEngine && !ship.GravEngines.Contains(gravship.Engine))
					ship.AddToCache(gravship.Engine); //the next tick of the ship finds and removes it

				if (moved && ship.Core != null)
				{
					float fuel;
					if (flight == null && ShipInteriorMod2.FuelDue >= 0f) //the ship can be a part of another one by now
						fuel = ShipInteriorMod2.FuelDue;
					else if (!sourceIsSpace && !takeoffPaid)
						fuel = ship.TakeoffFuel;
					else if (!map.IsSOS2Space())
						fuel = ship.LandingFuel;
					else if (map == sourceMap || sourceMap == null && !arrived)
						fuel = ship.MassActual * ShipInteriorMod2.pctFuelLocal;
					else
						fuel = ship.MassActual * ShipInteriorMod2.pctFuelMap;
					SpaceShipCache.ConsumeFuel(flight?.Engines ?? gravship.Things.Select(t => t.TryGetComp<CompEngineTrail>()).Where(e => e != null && e.Props.takeOff), fuel);
				}
				if (moved && arrived)
					gravship.Engine.cooldownCompleteTick = GenTicks.TicksGame + (int)GravshipUtility.LaunchCooldownFromQuality(gravship.Engine.launchInfo?.quality ?? 1f);

				if (flight != null && !flight.Complete) //parts without a connection to the grav engine stayed behind, both sides are new ships now
				{
					if (map != sourceMap && !takeoffPaid && Find.Maps.Contains(sourceMap))
						sourceMap.GetComponent<ShipMapComp>().RecacheFromRoots();
					targetMapComp.RecacheFromRoots();
				}
				else if (map.IsSOS2Space())
					MergeWithNeighbours(ship, targetMapComp);

				if (!map.IsSOS2Space() && sourceIsSpace)
					ShipInteriorMod2.RemoveSpaceMapIfEmpty(sourceMap); //not known after loading, a transit map without ships removes itself

				if (map.IsSOS2Space() && (sourceMap == null || !sourceIsSpace)) //came from the ground. The ship that was here already does not fly
					ShipInteriorMod2.CloseHull(gravship.Things.OfType<Building>());
				if (ShipInteriorMod2.HoverShipFlag)
					targetMapComp.Hovering = true;
				if (ShipInteriorMod2.CrashShipFlag)
				{
					SpaceShipCache crashed = ShipInteriorMod2.GetShipFromGrav(gravship.Engine);
					if (crashed != null)
						crashed.FellToGround = true;
				}
				if (targetMapComp.ShipMapState != ShipMapState.inTransit)
					targetMapComp.MapFullStop();
			}
			finally
			{
				ShipInFlight.End(gravship.Engine);
				targetMapComp.Ship = null;
				targetMapComp.heatGridDirty = true;
				targetMapComp.redrawMap = true;
				targetMapComp.EngineRot = -1; //the ship can have a new direction
				ShipInteriorMod2.ResetMoveFlags();
				VGECompat.CountGravEngines();
			}
		}

		//gives the cells of the ship to their new places
		private static void MoveCache(ShipInFlight flight, Gravship gravship, IntVec3 root, Map map, ShipMapComp targetMapComp)
		{
			SpaceShipCache ship = flight.Ship;
			flight.LeaveCache();
			targetMapComp.ShipsOnMap[ship.Index] = ship;
			ship.Map = map;
			ship.Area.Clear();
			foreach (KeyValuePair<IntVec3, Tuple<int, int>> oldCell in flight.OldCells)
			{
				IntVec3 cell = PrefabUtility.GetAdjustedLocalPosition(oldCell.Key - gravship.originalPosition, gravship.Rotation) + root;
				int other = targetMapComp.ShipIndexOnVec(cell);
				if (other != -1 && other != ship.Index) //landed on the floor of another ship
				{
					targetMapComp.ShipsOnMap[other].RemoveFloor(cell);
					targetMapComp.ShipsOnMap[other].Area.Remove(cell);
				}
				targetMapComp.MapShipCells[cell] = oldCell.Value;
				ship.Area.Add(cell);
			}
			List<Tuple<ThingDef, IntVec3, Rot4>> destroyed = ship.BuildingsDestroyed.ToList();
			ship.BuildingsDestroyed.Clear();
			foreach (Tuple<ThingDef, IntVec3, Rot4> building in destroyed)
			{
				//same rule as for the buildings of the gravship
				ThingDef def = building.Item1;
				IntVec3 position = building.Item2 - gravship.originalPosition;
				if (def == null || def.rotatable || def.size.x != def.size.z)
					ship.BuildingsDestroyed.Add(new Tuple<ThingDef, IntVec3, Rot4>(def, PrefabUtility.GetAdjustedLocalPosition(position, gravship.Rotation) + root, new Rot4(building.Item3.AsInt + gravship.Rotation.AsInt)));
				else
					ship.BuildingsDestroyed.Add(new Tuple<ThingDef, IntVec3, Rot4>(def, PrefabUtility.GetAdjustedThingLocalPosition(def, gravship.Rotation, position) + root, building.Item3));
			}
			ship.RefreshFloor(ship.Area);
			foreach (Building building in ship.Buildings.Where(b => !b.Spawned || b.Map != map || !b.OccupiedRect().Any(c => ship.Area.Contains(c))).ToList()) //partly over a hole in the floor, it stayed behind
				ship.RemoveFromCache(building, DestroyMode.Vanish);
		}

		private static void MergeWithNeighbours(SpaceShipCache ship, ShipMapComp mapComp)
		{
			HashSet<int> ships = new HashSet<int> { ship.Index };
			foreach (IntVec3 cell in ship.Area)
			{
				foreach (IntVec3 direction in GenAdj.CardinalDirections)
				{
					int index = mapComp.ShipIndexOnVec(cell + direction);
					if (index != -1 && mapComp.ShipsOnMap[index].Faction == ship.Faction)
						ships.Add(index);
				}
			}
			if (ships.Count > 1)
			{
				Log.Message("SOS2: ".Colorize(Color.cyan) + " ship move found adjacent ships in area, merging!");
				mapComp.CheckAndMerge(ships);
			}
		}
	}

	//a move on the same map is no landing
	[HarmonyPatch(typeof(WorldComponent_GravshipController), "BeginLandingCutscene")]
	public static class SkipLandingCutscene
	{
		public static bool Prefix(WorldComponent_GravshipController __instance)
		{
			if (!ShipInteriorMod2.SkipLandingCutscene)
				return true;
			ShipInteriorMod2.SkipLandingCutscene = false;
			__instance.timeLeft = 0f; //the next update ends the landing
			return false;
		}
	}

	//next to a ship of another faction both would be one ship
	[HarmonyPatch(typeof(Designator_MoveGravship), "IsValidCell")]
	public static class NotNextToOtherShips
	{
		private static Map lastMap;
		private static ShipMapComp mapComp; //null if the map is not in space

		public static void Postfix(IntVec3 cell, Map map, ref AcceptanceReport __result)
		{
			if (!__result.Accepted)
				return;
			if (ShipFloor.At(map, cell)) //no building tells the game that there is a ship
			{
				__result = "GravshipBlockedByTerrain".Translate(cell.GetTerrain(map));
				return;
			}
			if (map != lastMap) //this runs for each cell of the ship
			{
				lastMap = map;
				mapComp = map.IsSOS2Space() ? map.GetComponent<ShipMapComp>() : null;
			}
			if (mapComp == null)
				return;
			foreach (IntVec3 direction in GenAdj.CardinalDirections)
			{
				int index = mapComp.ShipIndexOnVec(cell + direction);
				if (index != -1 && mapComp.ShipsOnMap[index].Faction != Faction.OfPlayer)
				{
					__result = "SoS.MoveFailFaction".Translate();
					return;
				}
			}
		}
	}

	//an aborted landing goes to a random tile nearby. In space the ship just stays where it was
	[HarmonyPatch(typeof(WorldComponent_GravshipController), "AbortLanding")]
	public static class AbortMoveInSpace
	{
		public static bool Prefix(WorldComponent_GravshipController __instance)
		{
			Gravship gravship = __instance.landingMarker.gravship;
			ShipInFlight flight = ShipInFlight.Of(gravship);
			Map sourceMap = flight?.Ship.Map;
			if (!__instance.landingMap.IsSOS2Space() && (__instance.landingMap != sourceMap || flight.TakeoffPaid))
			{
				ShipInteriorMod2.MoveShipFlag = false; //same as in ShipDestination.LandOnNewMap
				return true;
			}
			if (sourceMap != null)
				ShipInteriorMod2.ReturnShip(gravship, sourceMap);
			else //only after loading, the old place is not known any more
				Messages.Message("GravshipLandingMarkerNotPlaced".Translate(), MessageTypeDefOf.RejectInput);
			return false;
		}
	}

	//---- launch ritual

	//the landing uses the ritual of the launch, its texts ("gravship launch has begun", "cancel gravship launch") would be wrong for it
	[HarmonyPatch(typeof(RitualBehaviorWorker), "PostExecute")]
	public static class LandingRitualBegunMessage
	{
		public static bool Prefix(TargetInfo target)
		{
			if (!LandingRitualCancelText.IsLanding(target))
				return true;
			Messages.Message("SoS.LandingRitualBegun".Translate(), target, MessageTypeDefOf.NeutralEvent);
			return false;
		}
	}

	[HarmonyPatch(typeof(LordJob_Ritual), "GetReport")]
	public static class LandingRitualReport
	{
		public static void Postfix(LordJob_Ritual __instance, ref string __result)
		{
			if (LandingRitualCancelText.IsLanding(__instance.selectedTarget))
				__result = "LordReportAttending".Translate("SoS.LandingRitual".Translate().Resolve().UncapitalizeFirst());
		}
	}

	[HarmonyPatch(typeof(LordJob_Ritual), "RitualLabel", MethodType.Getter)]
	public static class LandingRitualLabel
	{
		public static void Postfix(LordJob_Ritual __instance, ref string __result)
		{
			if (LandingRitualCancelText.IsLanding(__instance.selectedTarget))
				__result = "SoS.LandingRitual".Translate();
		}
	}

	[HarmonyPatch(typeof(LordJob_Ritual), "ApplyOutcome")]
	public static class LandingRitualCanceledMessage
	{
		static readonly System.Reflection.MethodInfo RitualFinished = AccessTools.Method(typeof(LordJob_Ritual), "RitualFinished");

		public static void Prefix(LordJob_Ritual __instance, float progress, ref bool showFailedMessage, bool cancelled)
		{
			if (showFailedMessage && !__instance.ended && LandingRitualCancelText.IsLanding(__instance.selectedTarget) && !(bool)RitualFinished.Invoke(__instance, new object[] { progress, cancelled }))
			{
				showFailedMessage = false;
				Messages.Message("SoS.LandingRitualInterrupted".Translate(), MessageTypeDefOf.NegativeEvent);
			}
		}
	}

	[HarmonyPatch(typeof(LordJob_Ritual), "GetCancelGizmo")]
	public static class LandingRitualCancelText
	{
		public static bool IsLanding(TargetInfo target)
		{
			return target.Thing is Building_ShipBridge { RitualArrive: true } bridge && (bridge.mapComp?.Approaching ?? false);
		}

		public static void Postfix(LordJob_Ritual __instance, Gizmo __result)
		{
			if (__result is Command_Action command && IsLanding(__instance.selectedTarget))
			{
				command.defaultLabel = "SoS.LandingRitualCancel".Translate();
				command.defaultDesc = "SoS.LandingRitualCancelDesc".Translate();
				command.action = () =>
				{
					Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("SoS.LandingRitualCancelConfirm".Translate(), __instance.Cancel));
					SoundDefOf.Tick_Low.PlayOneShotOnCamera();
				};
			}
		}
	}

	//the ritual launches the ship to its own space map, or lands or docks it if it goes to another map
	[HarmonyPatch(typeof(RitualOutcomeEffectWorker_GravshipLaunch), "Apply")]
	public static class ReplaceRitualOutcome
	{
		public static bool Prefix(RitualOutcomeEffectWorker_GravshipLaunch __instance, float progress, LordJob_Ritual jobRitual)
		{
			if (!(jobRitual.selectedTarget.Thing is Building_ShipBridge bridge))
				return true;
			Building_GravEngine engine = bridge.TryGetComp<CompPilotConsole>()?.engine;
			if (progress < 1f || engine == null)
			{
				Messages.Message((LandingRitualCancelText.IsLanding(jobRitual.selectedTarget) ? "SoS.LandingRitualInterrupted" : "GravshipLaunchInterrupted").Translate(), MessageTypeDefOf.NegativeEvent);
				return false;
			}
			float quality = __instance.GetQuality(jobRitual, progress);
			engine.launchInfo = new LaunchInfo
			{
				pilot = jobRitual.PawnWithRole("pilot"),
				copilot = jobRitual.PawnWithRole("copilot"),
				quality = quality,
				doNegativeOutcome = Rand.Chance(GravshipUtility.NegativeLandingOutcomeFromQuality(quality))
			};
			//the ritual has to end before the ship and everyone on it leaves the map
			Action leave = delegate
			{
				if (bridge.RitualArrive)
					LongEventHandler.QueueLongEvent(() => Arrive(bridge), "GeneratingGravship", false, null);
				else if (bridge.RitualTile.Valid)
					LongEventHandler.QueueLongEvent(() => ShipDestination.Travel(bridge, bridge.RitualTile), "GeneratingGravship", false, null);
				else
					LongEventHandler.QueueLongEvent(() => Launch(bridge, bridge.RitualHover), "GeneratingMap", false, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
			};
			if (bridge.mapComp.Approaching) //asked before the descent, now the ship would land while the question is open
				leave();
			else
				ShipInteriorMod2.LeftBehindWarning(leave, bridge.Ship);
			return false;
		}

		public static void Arrive(Building_ShipBridge bridge)
		{
			ShipMapComp mapComp = bridge.Map?.GetComponent<ShipMapComp>();
			if (mapComp == null || mapComp.Crashing) //landed without waiting for the ritual, or falls down now
				return;
			if (mapComp.Approaching)
			{
				mapComp.LandShip();
				return;
			}
			if (ShipInteriorMod2.OtherShipOnItsWay())
				return;
			if (mapComp.MoveToMap == null || !Find.Maps.Contains(mapComp.MoveToMap))
			{
				Messages.Message("GravshipLaunchInterrupted".Translate(), MessageTypeDefOf.NegativeEvent);
				return;
			}
			if (mapComp.MoveToMap.GetComponent<ShipMapComp>().LeavingOrbit)
			{
				Messages.Message("SoS.MoveFailLanding".Translate(), bridge, MessageTypeDefOf.NegativeEvent);
				return;
			}
			mapComp.MapFullStop();
			mapComp.BurnTimer = 0;
			Map targetMap = mapComp.MoveToMap;
			mapComp.MoveToMap = null;
			ShipInteriorMod2.PlaceShipWithMarker(bridge.Ship, targetMap);
		}

		private static void Launch(Building_ShipBridge bridge, bool hover)
		{
			Map map = bridge.Map;
			if (map == null || map.IsSOS2Space() || ShipInteriorMod2.OtherShipOnItsWay())
				return;
			Map home = ShipInteriorMod2.FindPlayerShipMap();
			if (home != null) //another ship was faster, dock there
			{
				map.GetComponent<ShipMapComp>().MoveToMap = home;
				Arrive(bridge);
				return;
			}
			ShipInteriorMod2.worldTileOverride = PlanetTile.Invalid;
			ShipInteriorMod2.launchOrigin = map.Tile;
			List<string> questTags = map.Parent.questTags;
			ShipInteriorMod2.LaunchShip(bridge, hover);
			QuestUtility.SendQuestTargetSignals(questTags, "LaunchedShip");
		}
	}

	//the gravlift of Vanilla Gravship Expanded opens the window without BeginLaunchRitual and launches to orbit, not to the place that was chosen last
	[HarmonyPatch(typeof(Precept_Ritual), "ShowRitualBeginWindow")]
	public static class ForgetLastDestination
	{
		[HarmonyPriority(Priority.First)] //Vanilla Gravship Expanded can skip the method
		public static void Prefix(TargetInfo targetInfo)
		{
			if (!(targetInfo.Thing is Building_ShipBridge bridge))
				return;
			bridge.RitualArrive = false;
			bridge.RitualHover = false;
			bridge.RitualTile = PlanetTile.Invalid;
		}
	}

	//launches start with the buttons of the bridge, these check what the ship needs
	[HarmonyPatch(typeof(Precept_Ritual), "ShouldShowGizmo")]
	public static class NoRitualButtonOnBridges
	{
		public static void Postfix(Precept_Ritual __instance, TargetInfo target, ref bool __result)
		{
			if (__instance is Precept_GravshipLaunch && target.Thing is Building_ShipBridge)
				__result = false;
		}
	}

	[HarmonyPatch(typeof(CompPilotConsole), "CompFloatMenuOptions")]
	public static class NoPilotOptionOnBridges
	{
		public static void Postfix(CompPilotConsole __instance, ref IEnumerable<FloatMenuOption> __result)
		{
			if (__instance.parent is Building_ShipBridge)
				__result = Enumerable.Empty<FloatMenuOption>();
		}
	}

	//---- grav engine and substructure

	//the size of a ship is only limited by the grav engine, not by the place of its extenders
	[HarmonyPatch(typeof(GravshipUtility), "InsideFootprint")]
	public static class DisableFootprint
	{
		public static bool Prefix(ref bool __result)
		{
			__result = true;
			return false;
		}
	}

	//parts look for their grav engine once per tick. When a map is loaded or a ship lands, they are asked before the engine is on the map itself:
	//they would find none in this tick, and the engine would count without its extenders and carry only 500 cells of the ship
	[HarmonyPatch(typeof(Building_GravEngine), "SpawnSetup")]
	public static class PartsFindNewEngine
	{
		public static void Postfix(Building_GravEngine __instance)
		{
			foreach (CompGravshipFacility part in __instance.GravshipComponents)
				part.lastGotEnginesTick = -1;
			__instance.ForceSubstructureDirty();
		}
	}
	[HarmonyPatch(typeof(CompGravshipFacility), "PostSpawnSetup")]
	public static class NewPartFindsEngine
	{
		public static void Prefix(CompGravshipFacility __instance)
		{
			__instance.lastGotEnginesTick = -1;
		}
	}

	//a part tells only the first engine that it is there or gone. Two joined ships are one ship with two engines, and the field of the other one would keep its size
	[HarmonyPatch]
	public static class EveryEngineCountsItsParts
	{
		public static IEnumerable<MethodBase> TargetMethods()
		{
			Type[] arguments = { typeof(CompFacility), typeof(Thing) };
			yield return AccessTools.Method(typeof(CompGravshipFacility), "Notify_LinkAdded", arguments);
			yield return AccessTools.Method(typeof(CompGravshipFacility), "Notify_LinkRemoved", arguments);
		}
		public static void Postfix(Thing thing)
		{
			(thing as Building_GravEngine)?.ForceSubstructureDirty();
		}
	}

	[HarmonyPatch(typeof(PlaceWorker_InRangeOfGravEngine), "AllowsPlacing")]
	public static class DisableFootprint2
	{
		public static bool Prefix(ref AcceptanceReport __result)
		{
			__result = AcceptanceReport.WasAccepted;
			return false;
		}
	}

	[HarmonyPatch(typeof(SubstructureGrid), "DrawSubstructureFootprint")]
	public static class DisableFieldedges
	{
		public static bool Prefix()
		{
			return false;
		}
	}

	//hardpoints and airlocks need the floor under them
	[HarmonyPatch(typeof(WorkGiver_ConstructRemoveFoundation), "AnyBuildingBlockingFoundationRemoval")]
	public static class KeepFoundationUnderShipParts
	{
		public static void Postfix(IntVec3 c, Map map, ref bool __result)
		{
			TerrainDef foundation = map.terrainGrid.FoundationAt(c);
			if (__result || foundation == null || !foundation.Removable)
				return;
			if (ShipFloor.At(map, c) && !ShipFloor.OwnedByPlayer(map, c))
				__result = true;
			if (__result || foundation == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor)
				return;
			foreach (Thing thing in c.GetThingList(map))
			{
				CompShipCachePart part = thing.TryGetComp<CompShipCachePart>();
				if (part != null && part.Props.AnyPart && !part.IsAnyTile && !part.OffShip)
					__result = true;
			}
		}
	}

	//the floor of special plating only goes away with the plating, without it the floor is back at once and pays its cost again and again
	[HarmonyPatch(typeof(JobDriver_RemoveFoundation), "DoEffect")]
	public static class RemoveTileWithFoundation
	{
		public static bool Prefix(JobDriver_RemoveFoundation __instance, IntVec3 c)
		{
			Map map = __instance.Map;
			TerrainDef foundation = map.terrainGrid.FoundationAt(c);
			if (foundation == null || foundation == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor) //under subarmor is the substructure of the tile
				return true;
			if (WorkGiver_ConstructRemoveFoundation.AnyBuildingBlockingFoundationRemoval(c, map))
				return false;
			Building tile = c.GetThingList(map).OfType<Building>().FirstOrDefault(b => b.TryGetComp<CompShipCachePart>()?.IsAnyTile ?? false);
			if (tile == null)
				return true;
			if (tile.DeconstructibleBy(Faction.OfPlayer))
			{
				tile.Destroy(DestroyMode.Deconstruct);
				FilthMaker.RemoveAllFilth(c, map);
			}
			return false;
		}
	}

	//a console or thruster only belongs to the grav engine of its own ship
	[HarmonyPatch(typeof(CompAffectedByFacilities), "CanLinkTo")]
	public static class FixMultiEnginesBug
	{
		public static void Relink(Building_GravEngine engine)
		{
			KeepConnectedSubstructure.Forget(engine);
			engine.ForceSubstructureDirty();
			KeepConnectedSubstructure.AllCells(engine); //while the extenders are still linked, or the grav field shrinks
			engine.AffectedByFacilities.Notify_ThingChanged();
		}
		public static bool Prefix(CompAffectedByFacilities __instance, Thing facility, ref bool __result)
		{
			if (__instance.parent is Building_GravEngine engine && !KeepConnectedSubstructure.AllCells(engine).Contains(facility.Position))
			{
				__result = false;
				return false;
			}
			return true;
		}
	}

	//the temporary engine looks the same all the time
	[HarmonyPatch(typeof(Building_GravEngine), "Graphic", MethodType.Getter)]
	public static class TempGravEngineGraphic
	{
		public static void Postfix(Building_GravEngine __instance, ref Graphic __result)
		{
			if (__instance.def == ResourceBank.ThingDefOf.TempGravEngine)
				__result = __instance.DefaultGraphic;
		}
	}

	[HarmonyPatch(typeof(Building_GravEngine), "RenamableLabel", MethodType.Setter)]
	public static class SyncName
	{
		public static void Postfix(Building_GravEngine __instance, string value)
		{
			SpaceShipCache ship = ShipInteriorMod2.GetShipFromGrav(__instance);
			if (ship != null)
				ship.Name = value;
		}
	}

	//a ship that had a name before its grav engine was built keeps it
	[HarmonyPatch(typeof(Dialog_NamePlayerGravship), MethodType.Constructor, typeof(Building_GravEngine))]
	public static class KeepShipName
	{
		[HarmonyPriority(Priority.Last)]
		public static void Postfix(Dialog_NamePlayerGravship __instance, Building_GravEngine engine)
		{
			string name = ShipInteriorMod2.GetShipFromGrav(engine)?.Name;
			if (!name.NullOrEmpty() && name != "SoS.Ship.DefaultName".Translate().ToString())
				__instance.curName = name;
		}
	}

	//a ship has no range, it flies as far as its fuel lasts. The way to choose a destination is in ShipDestination
	[HarmonyPatch(typeof(CompPilotConsole), "CompGetGizmosExtra")]
	public static class NoRangeButton
	{
		public static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result)
		{
			string label = "ViewRange".Translate();
			return __result.Where(gizmo => !(gizmo is Command command && command.defaultLabel == label));
		}
	}

	//range and fuel per tile say nothing about a ship that flies to orbit
	[HarmonyPatch(typeof(CompPilotConsole), "CompInspectStringExtra")]
	public static class RemoveUnwantedStrings
	{
		public static void Postfix(CompPilotConsole __instance, ref string __result)
		{
			if (__instance.engine == null || __result.NullOrEmpty())
				return;
			List<string> unwanted = new List<string>
			{
				"GravshipRange".Translate().CapitalizeFirst() + ":",
				"StoredChemfuel".Translate().CapitalizeFirst() + ":",
				"FuelConsumption".Translate().CapitalizeFirst() + ":"
			};
			if (VGECompat.Active && __instance.parent.Spawned)
				unwanted.Add("VGE_GravshipRangeCurrentLayer".Translate(__instance.parent.Map.Tile.LayerDef.label).CapitalizeFirst() + ":");
			__result = string.Join("\n", __result.Split('\n').Where(line => !unwanted.Any(text => line.StartsWith(text))).Select(line => line.TrimEnd()));
		}
	}

	//---- camera

	//the planet behind a space map is as far away as the ship is high
	[HarmonyPatch(typeof(WorldCameraDriver), "ApplyMapPositionToGameObject")]
	public static class ChangeAltitude
	{
		public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			return instructions.MethodReplacer(AccessTools.PropertyGetter(typeof(PlanetLayer), "BackgroundWorldCameraOffset"), AccessTools.Method(typeof(ChangeAltitude), "CameraOffset"));
		}

		public static float CameraOffset(PlanetLayer layer)
		{
			if (!WorldComponent_GravshipController.CutsceneInProgress && Find.CurrentMap?.Parent is WorldObjectOrbitingShip ship)
				return ship.CameraHeight;
			return layer.BackgroundWorldCameraOffset;
		}
	}
}
