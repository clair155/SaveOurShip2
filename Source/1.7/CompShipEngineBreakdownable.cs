using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace SaveOurShip2
{
	// CompGravshipThruster hard-requires a CompBreakdownable - its CanBeActive (and inspect string)
	// dereference Breakdownable and NRE without one. SOS2 engines should never actually break down,
	// so this variant satisfies that requirement but immediately drops out of the BreakdownManager's
	// roster, and DoBreakdown is patched out for it (see below).
	public class CompShipEngineBreakdownable : CompBreakdownable
	{
		public override void PostSpawnSetup(bool respawningAfterLoad)
		{
			base.PostSpawnSetup(respawningAfterLoad); //base registers with the BreakdownManager
			parent.Map?.GetComponent<BreakdownManager>()?.Deregister(this); //...drop straight back out
		}
	}


	// ===== Harmony patches =====

	// Sweep empty SpaceShipCache entries on map FinalizeInit - catches zombie ships persisted from
	// older saves or any other source of 0-part ships.
	[HarmonyPatch(typeof(Map), nameof(Map.FinalizeInit))]
	public static class Map_FinalizeInit_PruneEmptyShipCaches
	{
		public static void Postfix(Map __instance)
		{
			ShipMapComp mapComp = __instance.GetComponent<ShipMapComp>();
			if (mapComp == null)
				return;
			//PartCount is the source of truth (BuildingCount field can drift)
			foreach (int index in mapComp.ShipsOnMap.Where(s => (s.Value?.PartCount ?? 0) == 0).Select(s => s.Key).ToList())
			{
				mapComp.RemoveShipFromCache(index);
			}
		}
	}

	// DoBreakdown is the single chokepoint for every breakdown - the BreakdownManager's random check
	// AND direct calls such as a failed gravship landing outcome. Deregistering only stops the former;
	// skipping DoBreakdown here makes SOS2 engines immune to all of them.
	[HarmonyPatch(typeof(CompBreakdownable), nameof(CompBreakdownable.DoBreakdown))]
	public static class CompBreakdownable_DoBreakdown_ShipEngine
	{
		public static bool Prefix(CompBreakdownable __instance)
		{
			return !(__instance is CompShipEngineBreakdownable);
		}
	}

	// The mishap "thrusters broke down" of a bad landing leaves out the engines that can't break.
	[HarmonyPatch(typeof(LandingOutcomeWorker_ThrusterBreakdown), nameof(LandingOutcomeWorker_ThrusterBreakdown.ApplyOutcome))]
	public static class ThrusterBreakdown_ShipEngine
	{
		public static bool Prefix(LandingOutcomeWorker_ThrusterBreakdown __instance, Gravship gravship)
		{
			List<ThingWithComps> thrusters = gravship.Engine.GravshipComponents.Select(c => c.parent).Where(t => t.HasComp<CompGravshipThruster>()).ToList();
			if (thrusters.RemoveAll(t => t.HasComp<CompShipEngineBreakdownable>()) == 0)
				return true;
			if (thrusters.Count == 0)
				return false;
			thrusters = thrusters.InRandomOrder().Take(Rand.RangeInclusive(2, 3)).ToList();
			foreach (ThingWithComps thruster in thrusters)
				thruster.GetComp<CompBreakdownable>()?.DoBreakdown();
			__instance.SendStandardLetter(gravship.Engine, "ThrustersBrokeDown".Translate() + ":\n" + thrusters.Select(t => t.LabelCap).ToLineList(" - "), new LookTargets(thrusters));
			return false;
		}
	}

	// While a SOS2 engine isn't linked to a grav engine, the comp's red "not functional: not connected"
	// inspect text is just noise on a working SOS2 engine - blank the thruster inspect line in that case.
	// Gravship thrusters need the grav engine, but on a ship without one (captured) they work too.
	// A blocked engine can't be linked, there the text tells what is in the way.
	[HarmonyPatch(typeof(CompGravshipThruster), nameof(CompGravshipThruster.CompInspectStringExtra))]
	public static class CompGravshipThruster_InspectString_ShipEngine
	{
		public static void Postfix(CompGravshipThruster __instance, ref string __result)
		{
			CompEngineTrail engine = __instance.parent.TryGetComp<CompEngineTrail>();
			if (engine == null || !__instance.LinkedBuildings.NullOrEmpty() || __instance.Blocked)
				return;
			if (!(engine is CompThrusterTrail) || (engine.ship != null && engine.ship.GravEngines.Count == 0))
				__result = "";
		}
	}
}
