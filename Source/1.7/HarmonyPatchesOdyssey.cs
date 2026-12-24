using System;
using System.Collections.Generic;
using System.Linq;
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

		public static void TravelTo(Gravship gravship, PlanetTile oldTile, PlanetTile newTile)
		{
			if (!ShipInteriorMod2.LaunchShipFlag)
			{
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
			return __instance.destinationTile.Valid;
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

		private static bool HasFloor(IntVec3 cell, Map map)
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
			PostSetupAfterPlacing.Forget();
			SpaceShipCache ship = ShipInteriorMod2.GetShipFromGrav(engine);
			if (ship == null)
				return;
			PostSetupAfterPlacing.Ship = ship;
			PostSetupAfterPlacing.GravArea.AddRange(engine.ValidSubstructure);
			foreach (Building building in ship.Buildings.Where(b => b.def.building.isAttachment)) //docking clamps have no floor, they come along with their wall
			{
				Thing wall = GenConstruct.GetWallAttachedTo(building);
				if (wall != null && PostSetupAfterPlacing.GravArea.Contains(wall.Position))
					PostSetupAfterPlacing.GravArea.Add(building.Position);
			}
			PostSetupAfterPlacing.Engines.AddRange(PostSetupAfterPlacing.EnginesInUse(ship));

			Map map = engine.Map;
			ShipMapComp mapComp = map.GetComponent<ShipMapComp>();
			bool moving = ShipInteriorMod2.MoveShipFlag;
			ShipInteriorMod2.MoveShipFlag = false; //the docking tubes of other ships are destroyed, not moved. Its own go when the airlock leaves the map
			foreach (Building_ShipAirlock airlock in mapComp.Docked.Where(a => a.dockedTo != null && mapComp.ShipIndexOnVec(a.dockedTo.Position) == ship.Index).ToList())
				airlock.DeSpawnDock();
			ShipInteriorMod2.MoveShipFlag = moving;
			if (map.IsSOS2Space())
				return;
			foreach (CompEngineTrail shipEngine in PostSetupAfterPlacing.Engines)
				GenExplosion.DoExplosion(shipEngine.ExhaustPos, map, 3.9f, shipEngine.BurnsAstrofuel ? EP_DefOf.VGE_AstrofireDamage : DamageDefOf.Flame, null);
		}
	}

	//---- landing

	//the ship is in its new place: move its cache, use the fuel and connect it with the ships next to it
	[HarmonyPatch(typeof(WorldComponent_GravshipController), "PlaceGravship")]
	public static class PostSetupAfterPlacing
	{
		public static SpaceShipCache Ship; //not saved, a game that was saved while the landing place was picked does not have it
		public static readonly List<CompEngineTrail> Engines = new List<CompEngineTrail>();
		public static readonly HashSet<IntVec3> GravArea = new HashSet<IntVec3>();

		public static void Forget()
		{
			Ship = null;
			Engines.Clear();
			GravArea.Clear();
		}

		public static IEnumerable<CompEngineTrail> EnginesInUse(SpaceShipCache ship)
		{
			return ship.Engines.Where(e => e.flickComp.SwitchIsOn && !e.Props.energy && !e.Props.reactionless && e.refuelComp.Fuel > 0 && e.Props.takeOff);
		}

		public static void Prefix()
		{
			ShipInteriorMod2.MoveShipFlag = true; //it is off if something else was moved or removed while the landing place was picked
		}
		//the postfix does not run after an error, the flags would stay on until a game is loaded
		public static void Finalizer(Exception __exception)
		{
			if (__exception == null)
				return;
			Forget();
			ShipInteriorMod2.ResetMoveFlags();
		}
		public static void Postfix(Gravship gravship, IntVec3 root, Map map)
		{
			ShipMapComp targetMapComp = map.GetComponent<ShipMapComp>();
			try
			{
				bool arrived = ShipInteriorMod2.ArriveShipFlag;
				Map sourceMap = Ship?.Map;
				bool sourceIsSpace = sourceMap == null || sourceMap.IsSOS2Space();
				bool moved = map != sourceMap || root != gravship.originalPosition || gravship.Rotation != Rot4.North;
				bool complete = true;
				if (Ship != null)
					complete = MoveCache(gravship, root, map, targetMapComp);
				else if (!FindShip(gravship.Engine, targetMapComp))
					return; //not a SOS2 ship

				if (moved && Ship.Core != null)
				{
					float fuel;
					if (!sourceIsSpace)
						fuel = Ship.MassTakeoff * (ShipInteriorMod2.pctFuelTakeoff - ShipInteriorMod2.pctFuelTakeoffPerOptimizer * Ship.EffectiveFuelOptimizerCount);
					else if (!map.IsSOS2Space())
						fuel = Ship.MassActual * ShipInteriorMod2.pctFuelLand;
					else if (map == sourceMap || sourceMap == null && !arrived)
						fuel = Ship.MassActual * ShipInteriorMod2.pctFuelLocal;
					else
						fuel = Ship.MassActual * ShipInteriorMod2.pctFuelMap;
					SpaceShipCache.ConsumeFuel(Engines, fuel);
				}
				if (moved && arrived)
					gravship.Engine.cooldownCompleteTick = GenTicks.TicksGame + (int)GravshipUtility.LaunchCooldownFromQuality(gravship.Engine.launchInfo?.quality ?? 1f);

				if (!complete) //parts without a connection to the grav engine stayed behind, both sides are new ships now
				{
					if (map != sourceMap && Find.Maps.Contains(sourceMap))
						sourceMap.GetComponent<ShipMapComp>().RecacheFromRoots();
					targetMapComp.RecacheFromRoots();
				}
				else if (map.IsSOS2Space())
					MergeWithNeighbours(targetMapComp);

				if (!map.IsSOS2Space() && sourceIsSpace)
					ShipInteriorMod2.RemoveSpaceMapIfEmpty(sourceMap); //not known after loading, a transit map without ships removes itself

				if (map.IsSOS2Space() && (sourceMap == null || !sourceIsSpace)) //joined a ship in space from the ground
				{
					SpaceShipCache joined = ShipInteriorMod2.GetShipFromGrav(gravship.Engine); //Ship is outdated after merging or splitting
					if (joined != null)
						ShipInteriorMod2.ForbidOuterAirlocks(joined);
				}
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
				Forget();
				targetMapComp.Ship = null;
				targetMapComp.heatGridDirty = true;
				targetMapComp.EngineRot = -1; //the ship can have a new direction
				ShipInteriorMod2.ResetMoveFlags();
				VGECompat.CountGravEngines();
			}
		}

		//gives the cells of the ship to their new places, false if not all of the ship came along
		private static bool MoveCache(Gravship gravship, IntVec3 root, Map map, ShipMapComp targetMapComp)
		{
			ShipMapComp sourceMapComp = Ship.Map.GetComponent<ShipMapComp>();
			Dictionary<IntVec3, Tuple<int, int>> cells = new Dictionary<IntVec3, Tuple<int, int>>();
			bool complete = true;
			foreach (IntVec3 cell in Ship.Area)
			{
				if (!GravArea.Contains(cell))
				{
					complete = false;
					continue;
				}
				if (sourceMapComp.MapShipCells.TryGetValue(cell, out Tuple<int, int> indexAndPath))
					cells[PrefabUtility.GetAdjustedLocalPosition(cell - gravship.originalPosition, gravship.Rotation) + root] = indexAndPath;
				sourceMapComp.MapShipCells.Remove(cell);
			}
			if (map != Ship.Map)
			{
				sourceMapComp.ShipsOnMap.Remove(Ship.Index);
				targetMapComp.ShipsOnMap[Ship.Index] = Ship;
				Ship.Map = map;
			}
			Ship.Area.Clear();
			foreach (KeyValuePair<IntVec3, Tuple<int, int>> cell in cells)
			{
				targetMapComp.MapShipCells[cell.Key] = cell.Value;
				Ship.Area.Add(cell.Key);
			}
			List<Tuple<ThingDef, IntVec3, Rot4>> destroyed = Ship.BuildingsDestroyed.ToList();
			Ship.BuildingsDestroyed.Clear();
			foreach (Tuple<ThingDef, IntVec3, Rot4> building in destroyed)
			{
				//same rule as for the buildings of the gravship
				ThingDef def = building.Item1;
				IntVec3 position = building.Item2 - gravship.originalPosition;
				if (def.rotatable || def.size.x != def.size.z)
					Ship.BuildingsDestroyed.Add(new Tuple<ThingDef, IntVec3, Rot4>(def, PrefabUtility.GetAdjustedLocalPosition(position, gravship.Rotation) + root, new Rot4(building.Item3.AsInt + gravship.Rotation.AsInt)));
				else
					Ship.BuildingsDestroyed.Add(new Tuple<ThingDef, IntVec3, Rot4>(def, PrefabUtility.GetAdjustedThingLocalPosition(def, gravship.Rotation, position) + root, building.Item3));
			}
			return complete;
		}

		private static bool FindShip(Building_GravEngine engine, ShipMapComp mapComp)
		{
			mapComp.RecacheFromRoots();
			Ship = ShipInteriorMod2.GetShipFromGrav(engine);
			if (Ship == null)
				return false;
			Engines.AddRange(EnginesInUse(Ship));
			return true;
		}

		private static void MergeWithNeighbours(ShipMapComp mapComp)
		{
			HashSet<int> ships = new HashSet<int> { Ship.Index };
			foreach (IntVec3 cell in Ship.Area)
			{
				foreach (IntVec3 direction in GenAdj.CardinalDirections)
				{
					int index = mapComp.ShipIndexOnVec(cell + direction);
					if (index != -1 && mapComp.ShipsOnMap[index].Faction == Ship.Faction)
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
			Map sourceMap = PostSetupAfterPlacing.Ship?.Map;
			if (__instance.landingMap != sourceMap && !__instance.landingMap.IsSOS2Space())
				return true;
			if (sourceMap != null)
				ShipInteriorMod2.ReturnShip(Find.CurrentGravship, sourceMap);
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
			if (bridge.RitualArrive)
				LongEventHandler.QueueLongEvent(() => Arrive(bridge), "GeneratingGravship", false, null);
			else
				LongEventHandler.QueueLongEvent(() => Launch(bridge, bridge.RitualHover), "GeneratingMap", false, GameAndMapInitExceptionHandlers.ErrorWhileGeneratingMap);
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

	//substructure from other sources becomes a hull tile, the tile lays its own floor
	[HarmonyPatch(typeof(TerrainGrid), "SetFoundation")]
	public static class ReplaceSubstructure
	{
		public static bool Prefix(TerrainGrid __instance, IntVec3 c, TerrainDef newTerr)
		{
			if (GravshipPlacementUtility.placingGravship)
				return true;
			ThingDef tile;
			bool subarmor = newTerr != null && newTerr == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor; //VGE chapter 2
			if (newTerr == TerrainDefOf.Substructure || subarmor)
				tile = ResourceBank.ThingDefOf.ShipHullTile;
			else if (newTerr != null && newTerr == ResourceBank.TerrainDefOf.VGE_GravshipSubscaffold)
				tile = ResourceBank.ThingDefOf.ScaffoldTile;
			else
				return true;

			Faction faction = MapGenerator.mapBeingGenerated == __instance.map ? __instance.map.ParentFaction : Faction.OfPlayer;
			foreach (Thing thing in c.GetThingList(__instance.map))
			{
				CompShipCachePart part = thing.TryGetComp<CompShipCachePart>();
				if (part == null)
					continue;
				if (part.Props.HasOwnFloor)
				{
					if (!subarmor || __instance.UnderTerrainAt(c) == null)
						return true;
					//under the floor of a special hull, RimWorld does not allow a new foundation there
					__instance.foundationGrid[__instance.map.cellIndices.CellToIndex(c)] = newTerr;
					__instance.map.substructureGrid?.MarkDirty();
					__instance.map.mapDrawer.MapMeshDirty(c, MapMeshFlagDefOf.Terrain);
					return false;
				}
				faction = thing.Faction;
			}
			//a tile that is still planned here would be built on top of this one
			foreach (Thing thing in c.GetThingList(__instance.map).Where(t => (t is Blueprint || t is Frame) && t.def.entityDefToBuild == tile).ToList())
				thing.Destroy(DestroyMode.Cancel);
			Thing hullTile = ThingMaker.MakeThing(tile);
			hullTile.SetFactionDirect(faction);
			GenSpawn.Spawn(hullTile, c, __instance.map);
			return subarmor; //replaces the substructure of the new tile
		}
	}

	//hardpoints and airlocks need the floor under them
	[HarmonyPatch(typeof(WorkGiver_ConstructRemoveFoundation), "AnyBuildingBlockingFoundationRemoval")]
	public static class KeepFoundationUnderShipParts
	{
		public static void Postfix(IntVec3 c, Map map, ref bool __result)
		{
			TerrainDef foundation = map.terrainGrid.FoundationAt(c);
			if (__result || foundation == null || !foundation.Removable || foundation == ResourceBank.TerrainDefOf.VGE_GravshipSubarmor)
				return;
			foreach (Thing thing in c.GetThingList(map))
			{
				CompShipCachePart part = thing.TryGetComp<CompShipCachePart>();
				if (part != null && part.Props.AnyPart && !part.IsAnyTile && !part.OffShip)
					__result = true;
			}
		}
	}

	//the floor of a hull tile only goes away with the tile, without it the floor is back at once and pays its cost again and again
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
		public static bool Prefix(CompAffectedByFacilities __instance, Thing facility, ref bool __result)
		{
			if (__instance.parent is Building_GravEngine engine && !engine.AllConnectedSubstructureNoRegen.Contains(facility.Position))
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
