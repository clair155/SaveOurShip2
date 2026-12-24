using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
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
			//Buildings.Count is the source of truth (BuildingCount field can drift)
			foreach (int index in mapComp.ShipsOnMap.Where(s => s.Value?.Buildings.NullOrEmpty() ?? true).Select(s => s.Key).ToList())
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

	// While a SOS2 engine isn't linked to a grav engine, the comp's red "not functional: not connected"
	// inspect text is just noise on a working SOS2 engine - blank the thruster inspect line in that case.
	[HarmonyPatch(typeof(CompGravshipThruster), nameof(CompGravshipThruster.CompInspectStringExtra))]
	public static class CompGravshipThruster_InspectString_ShipEngine
	{
		public static void Postfix(CompGravshipThruster __instance, ref string __result)
		{
			if (__instance.parent.TryGetComp<CompEngineTrail>() != null && __instance.LinkedBuildings.NullOrEmpty())
				__result = "";
		}
	}
}
