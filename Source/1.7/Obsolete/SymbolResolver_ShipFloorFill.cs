using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Verse;
using RimWorld;

using RimWorld.BaseGen;

namespace SaveOurShip2
{
	public class SymbolResolver_ShipFloorFill : SymbolResolver
	{
		public override void Resolve(ResolveParams rp)
		{
			Map map = BaseGen.globalSettings.map;
			TerrainGrid terrainGrid = map.terrainGrid;
			foreach (var item in rp.rect)
			{
				if (rp.disableSinglePawn==true)
					ShipFloor.Put(map, item);
				else
					GenSpawn.Spawn(ResourceBank.ThingDefOf.ShipHullTileWrecked, item, map, WipeMode.Vanish);
			}
		}
	}
}