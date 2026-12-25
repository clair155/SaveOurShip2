using RimWorld;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	class PlaceWorker_ShipEngine : PlaceWorker
	{
		public override AcceptanceReport AllowsPlacing(BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
		{
			if (ShipInteriorMod2.HasSoS2CK)
				return AcceptanceReport.WasAccepted;
			//prefer ships with a bridge, engines of others do not count. An engine that gets a new place can be turned if it is the only one
			SpaceShipCache ship = map.GetComponent<ShipMapComp>().ShipsOnMap.Values.Where(s => s.Engines.Any(e => e.parent != thingToIgnore && e.parent.Faction == Faction.OfPlayer)).OrderBy(s => s.IsWreck).FirstOrDefault();
			if (ship != null && ship.Rot != rot.AsInt)
				return (AcceptanceReport)TranslatorFormattedStringExtensions.Translate("SoS.EnginePlaceRotation");
			return AcceptanceReport.WasAccepted;
		}
		public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
		{
			List<IntVec3> rect = GenAdj.CellsOccupiedBy(center, rot, def.size).ToList();
			int minx = 99999;
			int minz = 99999;
			foreach (IntVec3 vec in rect)
			{
				if (vec.x < minx)
					minx = vec.x;
				if (vec.z < minz)
					minz = vec.z;
			}

			HashSet<IntVec3> exhaustArea = CompEngineTrail.GetExhaustArea(center, rot, def, Find.CurrentMap);

			GenDraw.DrawFieldEdges(exhaustArea.ToList(), Color.red);
		}
	}
}
