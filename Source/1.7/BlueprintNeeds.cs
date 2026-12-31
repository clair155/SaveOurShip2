using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	//The texts of the blueprint items name the resources and the research of the old ship parts. Those of the parts that are placed now take their place
	[StaticConstructorOnStartup]
	public static class BlueprintNeeds
	{
		static BlueprintNeeds()
		{
			foreach (ThingDef item in DefDatabase<ThingDef>.AllDefsListForReading)
			{
				ShipDef design = item.GetCompProperties<CompProps_ShipBlueprint>()?.shipDef;
				if (design == null || item.description == null)
					continue;
				int old = item.description.IndexOf("Required resources", StringComparison.Ordinal);
				if (old >= 0)
					item.description = item.description.Substring(0, old).TrimEnd();
				item.description += "\n\n" + Count(design);
			}
		}

		//same parts in the same three stages as CompShipBlueprint.SpawnShipDefBlueprint
		private static string Count(ShipDef design)
		{
			Dictionary<ThingDef, int> resources = new Dictionary<ThingDef, int>();
			List<ResearchProjectDef>[] research = { new List<ResearchProjectDef>(), new List<ResearchProjectDef>(), new List<ResearchProjectDef>() };
			HashSet<IntVec3> floor = new HashSet<IntVec3>();

			void Add(BuildableDef def, ThingDef stuff, int stage)
			{
				foreach (ThingDefCountClass cost in def.CostList ?? Enumerable.Empty<ThingDefCountClass>()) //CostListAdjusted needs a running game
					resources[cost.thingDef] = resources.TryGetValue(cost.thingDef) + cost.count;
				if (stuff != null)
					resources[stuff] = resources.TryGetValue(stuff) + Mathf.Max(1, Mathf.RoundToInt(def.CostStuffCount / stuff.VolumePerUnit));
				foreach (ResearchProjectDef project in def.researchPrerequisites ?? Enumerable.Empty<ResearchProjectDef>())
				{
					if (!research.Any(list => list.Contains(project)))
						research[stage].Add(project);
				}
			}

			void AddFloor(IntVec3 c)
			{
				if (floor.Add(c))
					Add(TerrainDefOf.Substructure, null, 0);
			}

			foreach (IntVec3 c in ShipDesignParts.FloorOf(design))
				AddFloor(c);
			List<Pair<ShipShape, ThingDef>> parts = new List<Pair<ShipShape, ThingDef>>();
			foreach (ShipShape shape in ShipDesignParts.For(design).Append(design.core))
			{
				ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(shape.shapeOrDef);
				if (def == null)
					continue;
				if (def.defName == "ShipPartTurretSmall")
					def = ThingDef.Named("ShipTurret_Plasma");
				else if (def.defName == "ShipPartTurretLarge")
					def = ThingDef.Named("ShipTurret_Plasma_Large");
				else if (def.defName == "ShipPartTurretSpinal")
					def = ThingDef.Named("ShipSpinalBarrelPlasma");
				if (!def.IsBuildingArtificial || !def.BuildableByPlayer)
					continue;
				if (def.GetCompProperties<CompProps_ShipCachePart>()?.Plating ?? false)
				{
					if (floor.Add(new IntVec3(shape.x, 0, shape.z)))
						Add(def, null, 0);
				}
				else
					parts.Add(new Pair<ShipShape, ThingDef>(shape, def));
			}
			foreach (Pair<ShipShape, ThingDef> part in parts)
			{
				ShipShape shape = part.First;
				ThingDef def = part.Second;
				CompProps_ShipCachePart comp = def.GetCompProperties<CompProps_ShipCachePart>();
				if ((comp?.isHull ?? false) || def.terrainAffordanceNeeded?.defName == "Substructure") //hull and engines need a floor to stand on
				{
					foreach (IntVec3 c in GenAdj.OccupiedRect(new IntVec3(shape.x, 0, shape.z), shape.rot, def.size))
					{
						AddFloor(c);
					}
				}
				Add(def, !def.MadeFromStuff ? null : shape.stuff != null ? ThingDef.Named(shape.stuff) : GenStuff.DefaultStuffFor(def), def.building.shipPart && comp != null ? 1 : 2);
			}

			string text = "SoS.BlueprintResources".Translate();
			foreach (KeyValuePair<ThingDef, int> cost in resources.OrderByDescending(pair => pair.Value))
				text += "\n  - " + cost.Key.LabelCap + ": " + cost.Value;
			text += "\n\n" + "SoS.BlueprintResearch".Translate();
			for (int i = 0; i < 3; i++)
			{
				if (research[i].Any())
					text += "\n  - " + ("SoS.BlueprintPlace" + (i + 1)).Translate() + ": " + research[i].Select(project => project.label).ToCommaList();
			}
			return text;
		}
	}
}
