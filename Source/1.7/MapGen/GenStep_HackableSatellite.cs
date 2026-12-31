using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Verse;

namespace SaveOurShip2
{
	class GenStep_HackableSatellite : GenStep_Scatterer
	{

		public override int SeedPart
		{
			get
			{
				return Rand.Range(1337, 69420);
			}
		}

		protected override bool CanScatterAt(IntVec3 c, Map map)
		{
			return true;
		}

		protected override void ScatterAt(IntVec3 c, Map map, GenStepParams stepparams, int stackCount = 1)
		{
			int radius = Rand.RangeInclusive(5, 7);
			List<IntVec3> border = new List<IntVec3>();
			List<IntVec3> interior = new List<IntVec3>();
			ShipInteriorMod2.CircleUtility(c.x,c.z,radius,ref border, ref interior);
			foreach (IntVec3 vec in interior)
			{
				if (vec.GetFirstBuilding(map) == null)
					ShipFloor.Put(map, vec);
			}
			foreach (IntVec3 vec in border)
			{
				ShipDesignParts.SpawnHull(map, vec, Faction.OfMechanoids);
			}
			Thing core = ThingMaker.MakeThing(ThingDef.Named("Space_Satellite_Core"));
			core.SetFaction(Faction.OfMechanoids);
			GenSpawn.Spawn(core, c, map);
			foreach (IntVec3 side in new[] { IntVec3.East, IntVec3.West, IntVec3.North })
			{
				for (int i = 1; i <= 3; i++)
				{
					IntVec3 vec = c + side * (radius + i);
					if (!vec.InBounds(map) || vec.GetFirstBuilding(map) != null)
						break;
					ShipFloor.Put(map, vec);
					Thing panel = ThingMaker.MakeThing(VanillaGravshipExpanded.VGEDefOf.VGE_SolarPanelling);
					panel.SetFaction(Faction.OfMechanoids);
					GenSpawn.Spawn(panel, vec, map);
					map.roofGrid.SetRoof(vec, null); //the panels need the sun
				}
			}
			GenSpawn.Spawn(ThingMaker.MakeThing(EP_DefOf.Autodoor, ThingDefOf.Plasteel), new IntVec3(c.x, 0, c.z - radius), map);
		}
	}
}
