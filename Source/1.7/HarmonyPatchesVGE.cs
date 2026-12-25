using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using VanillaGravshipExpanded;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace SaveOurShip2
{
	//Vanilla Gravship Expanded. Its types are only used inside of methods that do not run without it, so SOS2 can still start then
	public static class VGECompat
	{
		public static readonly bool Active = ModsConfig.IsActive("vanillaexpanded.gravship");

		//VGE needs the start of a flight when it ends
		public static void SetLaunchSource(LaunchInfo info, PlanetTile tile)
		{
			if (Active)
				SetLaunchSourceInt(info, tile);
		}
		private static void SetLaunchSourceInt(LaunchInfo info, PlanetTile tile)
		{
			info.ExtendedInfo(true).launchSourceTile = tile;
		}

		//the dialog of the launch ritual shows what a flight to this tile brings
		public static void SetRitualTarget(Precept_Ritual ritual, Building_ShipBridge bridge, PlanetTile tile)
		{
			if (Active)
				SetRitualTargetInt(ritual, bridge, tile);
		}
		private static void SetRitualTargetInt(Precept_Ritual ritual, Building_ShipBridge bridge, PlanetTile tile)
		{
			Dialog_BeginRitual_ShowRitualBeginWindow_Patch.state = new GravshipLaunchState(ritual, bridge, null, null, null, tile);
			SettlementProximityGoodwillUtility_CheckConfirmSettle_Patch.targetTile = tile;
		}

		//no gravship can start in this event of VGE
		public static bool InAnomaly(Map map)
		{
			return Active && InAnomalyInt(map);
		}
		private static bool InAnomalyInt(Map map)
		{
			return map.gameConditionManager.ConditionIsActive(VGEDefOf.VGE_GravitationalAnomaly);
		}

		//VGE stops all grav engines as soon as there are two of them, for SOS2 only two on the same ship are too many
		public static void CountGravEngines()
		{
			if (Active)
				CountGravEnginesInt();
		}
		private static void CountGravEnginesInt()
		{
			HashSet<CompMultipleGravEnginesHandler> counted = CompMultipleGravEnginesHandler.ActiveGravEngines;
			foreach (CompMultipleGravEnginesHandler comp in counted)
			{
				comp.overlayDrawer?.Disable(comp.parent, VGEDefOf.VGE_MultipleGravEnginesOverlay);
			}
			counted.Clear();
			foreach (Map map in Find.Maps)
			{
				foreach (SpaceShipCache ship in map.GetComponent<ShipMapComp>().ShipsOnMap.Values)
				{
					if (ship.GravEngines.Count < 2)
						continue;
					foreach (Building_GravEngine engine in ship.GravEngines)
					{
						CompMultipleGravEnginesHandler comp = engine.GetComp<CompMultipleGravEnginesHandler>();
						if (comp != null && engine.Spawned && counted.Add(comp))
							comp.overlayDrawer?.Enable(engine, VGEDefOf.VGE_MultipleGravEnginesOverlay);
					}
				}
			}
		}
		public static bool IsCounted(ThingComp comp)
		{
			return CompMultipleGravEnginesHandler.ActiveGravEngines.Contains((CompMultipleGravEnginesHandler)comp);
		}

		//VGE knows only one grav engine in the game. Animals and mechs that board or leave a ship have to look at the engine of that ship
		public static Building_GravEngine SwapPlayerEngine(Building_GravEngine engine)
		{
			Building_GravEngine cached = GravEngineTracker.Cached;
			GravEngineTracker.Cached = engine;
			return cached;
		}

		//VGE remembers what is in the way and damages the ship with it after the landing
		public static void ForgetObstacles(IEnumerable<IntVec3> footprint, Map map)
		{
			GravshipMapGenUtility.GetBlockingThings(footprint, map);
		}

		//some mishaps of VGE need special buildings
		public static bool CanHappen(LandingOutcomeDef outcome, Gravship gravship)
		{
			return !Active || CanHappenInt(outcome, gravship);
		}
		private static bool CanHappenInt(LandingOutcomeDef outcome, Gravship gravship)
		{
			return !(outcome.Worker is LandingOutcomeWorker_GravshipBase worker) || worker.CanTrigger(gravship);
		}
	}

	[HarmonyPatch]
	public static class CountGravEnginesPerShip
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static IEnumerable<MethodBase> TargetMethods()
		{
			yield return AccessTools.Method("VanillaGravshipExpanded.CompMultipleGravEnginesHandler:PostSpawnSetup");
			yield return AccessTools.Method("VanillaGravshipExpanded.CompMultipleGravEnginesHandler:PostDeSpawn");
			yield return AccessTools.Method("VanillaGravshipExpanded.CompMultipleGravEnginesHandler:Notify_MapRemoved");
		}
		public static void Postfix()
		{
			VGECompat.CountGravEngines();
		}
	}

	[HarmonyPatch]
	public static class NoWarningForOtherShips
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.CompMultipleGravEnginesHandler:CompInspectStringExtra");
		}
		public static bool Prefix(ThingComp __instance)
		{
			return VGECompat.IsCounted(__instance);
		}
	}

	//a SOS2 ship pays by its mass (PickUpShip, PostSetupAfterPlacing), not for the distance
	[HarmonyPatch]
	public static class NoFuelForDistance
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.GravshipFuelProviderUtility:ConsumeFuelRatioForAllProviders");
		}
		public static bool Prefix(Building_GravEngine engine)
		{
			return !PaysByMass(engine, out _);
		}
		public static bool PaysByMass(Building_GravEngine engine, out SpaceShipCache ship)
		{
			ship = ShipInteriorMod2.GetShipFromGrav(engine);
			return ship?.Core != null && ship.Engines.Any(e => e.Props.takeOff);
		}
	}

	//VGE also turns that fuel into heat, a long flight would cook everyone on the ship
	[HarmonyPatch]
	public static class NoHeatForDistance
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.CompHeatManager:HeatGeneratedFromFuel");
		}
		public static bool Prefix(ThingComp __instance)
		{
			return !NoFuelForDistance.PaysByMass(__instance.parent as Building_GravEngine, out _);
		}
	}

	//more heat and saved fuel, there are none of both
	[HarmonyPatch]
	public static class NoEventsForDistance
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static IEnumerable<MethodBase> TargetMethods()
		{
			yield return AccessTools.Method("VanillaGravshipExpanded.LandingOutcomeWorker_CriticalHeatSpike:CanTrigger");
			yield return AccessTools.Method("VanillaGravshipExpanded.LaunchBoonWorker_PerfectTrajectory:CanTrigger");
		}
		public static bool Prefix(Gravship gravship)
		{
			return !NoFuelForDistance.PaysByMass(gravship.Engine, out _);
		}
	}

	//same for what the player reads before the launch
	[HarmonyPatch]
	public static class ShowFuelByMass
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.GravshipFuelProviderUtility:GetFuelConsumptionReport");
		}
		public static bool Prefix(Building_GravEngine engine, string startingText, ref string __result)
		{
			if (!NoFuelForDistance.PaysByMass(engine, out SpaceShipCache ship))
				return true;
			__result = (startingText + " " + ship.TravelFuel.ToString("F0")).Trim();
			return false;
		}
	}

	//the escape pod that crashes into a ship destroys what it hits, and on ships engines and weapons have a roof too
	[HarmonyPatch]
	public static class EscapePodHitsFreeFloor
	{
		public static bool Prepare()
		{
			return VGECompat.Active && TargetMethod() != null;
		}
		//the condition for the cell in TryExecuteWorker
		public static MethodBase TargetMethod()
		{
			return AccessTools.TypeByName("VanillaGravshipExpanded.IncidentWorker_EscapePodCrash")?.GetNestedTypes(AccessTools.all)
				.SelectMany(type => type.GetMethods(AccessTools.allDeclared)).FirstOrDefault(method => method.Name.Contains("TryExecuteWorker"));
		}
		public static void Postfix(IntVec3 c, Map ___map, ref bool __result)
		{
			__result = __result && !c.GetThingList(___map).Any(t => t is Building b && (b.def.IsEdifice() || b.def.size.Area > 1 || b.TryGetComp<CompShipBay>() != null)); //bays and hardpoints are no edifices
		}
	}

	[HarmonyPatch]
	public static class SealHoleOfEscapePod
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.Skyfaller_EscapePod:CreateHoleInCeiling");
		}
		public static void Postfix(IntVec3 position, Map map)
		{
			SealHole.Postfix(new[] { position }, map);
		}
	}

	//the launch ritual waits for these pawns
	[HarmonyPatch]
	public static class BoardShipOfRitual
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static IEnumerable<MethodBase> TargetMethods()
		{
			yield return AccessTools.Method(typeof(JobGiver_BoardOrLeaveGravship), "TryGiveJob");
			yield return AccessTools.Method(typeof(JobDriver_BoardOrLeaveGravship), "CheckFailedToBoardOrLeave");
		}
		public static void Prefix(object __instance, object[] __args, out Building_GravEngine __state)
		{
			__state = null;
			Pawn pawn = __instance is JobDriver driver ? driver.pawn : (Pawn)__args[0];
			Building_GravEngine engine = pawn.Map?.GetComponent<ShipMapComp>()?.ShipsOnMap.Values.SelectMany(s => s.GravEngines) //also the small engines of VGE
				.FirstOrDefault(e => (e.pawnsToBoard?.Contains(pawn) ?? false) || (e.pawnsToLeave?.Contains(pawn) ?? false));
			if (engine != null)
				__state = VGECompat.SwapPlayerEngine(engine);
		}
		public static void Finalizer(Building_GravEngine __state)
		{
			if (__state != null)
				VGECompat.SwapPlayerEngine(__state);
		}
	}

	//gravship projects are normal research, not paid with gravdata
	[HarmonyPatch]
	public static class NoGravdataResearch
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.GravshipResearchUtility:IsGravshipResearch");
		}
		public static bool Prefix()
		{
			return false;
		}
	}

	//a ship with plasma weapons clears its landing place instead of crashing into it
	[HarmonyPatch]
	public static class BlastInsteadOfCrash
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.WorldComponent_GravshipController_WorldComponentOnGUI_Patch:TryBeginLanding");
		}
		public static bool Prefix(GravshipLandingMarker marker, WorldComponent_GravshipController controller)
		{
			Map map = marker.Map;
			if (BlastLanding.IsSpaceLanding(map) || !BlastLanding.CanBlastLand(marker.gravship))
				return true;
			HashSet<IntVec3> footprint = marker.GravshipCells.Select(c => c + marker.Position).ToHashSet();
			if (footprint.Any(c => !c.InBounds(map) || BlastLanding.CellIsHardBlocked(c, map)))
			{
				//can still crash here, but not on ground that would have to be melted
				foreach (IntVec3 c in footprint)
				{
					if (c.InBounds(map) && !BlastLanding.GroundCarriesShip(c, map))
					{
						Messages.Message("GravshipBlockedByTerrain".Translate(c.GetTerrain(map)), MessageTypeDefOf.RejectInput, false);
						return false;
					}
				}
				return true;
			}
			if (!BlastLanding.FootprintNeedsBlast(footprint, map))
				return true;
			Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("SoS.BlastLandingConfirm".Translate(), delegate
			{
				BlastLanding.Bombard(map, footprint);
				VGECompat.ForgetObstacles(footprint, map);
				marker.BeginLanding(controller);
				controller.landingMarker = null;
				SoundDefOf.Gravship_Land.PlayOneShotOnCamera();
			}, true, "SoS.BlastLandingTitle".Translate()));
			return false;
		}
	}

	[HarmonyPatch(typeof(Designator_MoveGravship), "IsValidCell")]
	public static class BlastBadGround
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static void Postfix(IntVec3 cell, Map map, ref AcceptanceReport __result)
		{
			if (!__result.Accepted && BlastLanding.CanMeltGround(cell, map))
				__result = true;
		}
	}

	//ancient gravships and enemies that land next to the ship (VGE chapter 2) get their walls before their deck
	[HarmonyPatch]
	public static class SpawnForeignGravship
	{
		public static bool Prepare()
		{
			return TargetMethods().Any();
		}
		public static IEnumerable<MethodBase> TargetMethods()
		{
			return new[] { "LandingStructure_EnemyStructure:RestoreStructureToMap", "GenStep_GravshipWreck:GenerateSpaceMap", "GenStep_GravshipGraveyard:GenerateSpaceMap" }
				.Select(name => (MethodBase)AccessTools.Method("VanillaGravshipExpanded2." + name)).Where(method => method != null);
		}
		public static void Prefix()
		{
			CompShipCachePart.SpawningForeignShip = true;
		}
		public static void Finalizer()
		{
			CompShipCachePart.SpawningForeignShip = false;
		}
	}

	//the damaged gravjumper of the mechanoid signal quest needs the same parts for a launch to orbit as the start ships. It is spawned part by part
	[HarmonyPatch]
	public static class CacheLandedGravship
	{
		public static bool Prepare()
		{
			return VGECompat.Active;
		}
		public static MethodBase TargetMethod()
		{
			return AccessTools.Method("VanillaGravshipExpanded.LandingStructure:SpawnLayout");
		}
		public static void Postfix(Map map, CellRect __result)
		{
			Building_GravEngine gravEngine = __result.Cells.Select(c => c.GetFirstThing<Building_GravEngine>(map)).FirstOrDefault(e => e != null);
			if (gravEngine != null)
				GravshipStartParts.AddParts(gravEngine);
			map.GetComponent<ShipMapComp>().RecacheMap();
		}
	}
}
