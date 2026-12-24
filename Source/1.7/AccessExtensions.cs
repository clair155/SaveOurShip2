using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Vehicles;
using Verse;

namespace SaveOurShip2
{
	public static class AccessExtensions
	{
		public static ShipGameComp Utility;

		//maps of ships in space, space sites and moon bases, not the space maps of Odyssey
		public static bool IsSOS2Space(this Map map)
		{
			MapParent mapParent = map?.info?.parent;
			if (mapParent == null)
				return false;
			if (mapParent.IsSpaceMapParent())
				return true;
			List<WorldObjectComp> comps = mapParent.AllComps;
			for (int i = 0; i < comps.Count; i++)
			{
				if (comps[i] is MoonPillarSiteComp)
					return true;
			}
			return false;
		}

		public static bool IsSpaceMapParent(this MapParent mapParent)
		{
			return mapParent is WorldObjectOrbitingShip || mapParent is SpaceSite || mapParent is MoonBase;
		}

		public static Thing GetThingOfDefAt(this Map map, IntVec3 cell, IEnumerable<ThingDef> thingDefs)
		{
			foreach (Thing t in map.thingGrid.ThingsAt(cell))
			{
				if (thingDefs.Contains(t.def))
				{
					return t;
				}
			}
			return null;
		}
		public static Thing GetThingOfDefAt(this Map map, IntVec3 cell, ThingDef thingDef)
		{
			return GetThingOfDefAt(map, cell, new List<ThingDef>() { thingDef });
		}

		public static string GetNameForLogs(this Map map)
		{
			ShipMapComp mapComp = map.GetComponent<ShipMapComp>(); 
			if (map == ShipInteriorMod2.FindPlayerShipMap())
			{
				return "player map";
			}
			else if (map == ShipInteriorMod2.FindEnemyShipMap())
			{
				return "enemy map";
			}
			else if (mapComp.ShipMapState == ShipMapState.isGraveyard)
			{
				return "graveyard map";
			}
			else
			{
				return "other map";
			}

		}
	}
}
