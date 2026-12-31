using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEngine;
using RimWorld;
using Verse;
using LudeonTK;

namespace SaveOurShip2
{
	public static class ShipImporter
	{
		private static HashSet<IntVec3> cellsToDesignate;
		private static HashSet<IntVec3> floorCells;

		private static bool IsRed(Color color)
		{
			return color.r > 0.98 && color.g < 0.02 && color.b < 0.02;
		}

		private static bool IsGreen(Color color)
		{
			return color.r < 0.02 && color.g > 0.98 && color.b < 0.02;
		}

		private static void SpawnAndSetFaction(ThingDef def, IntVec3 position, Map map, Rot4 rot)
        {
			Thing thing = GenSpawn.Spawn(def, position, map, rot);
			thing.factionInt = Faction.OfPlayer;
        }

		public static void ImportShipDesign(bool placeActualBuildings, bool useNanameWalls = false)
		{
			Map map = Find.CurrentMap;
			if (map == null)
			{
				Messages.Message(ResourceBank.noMapMessage, null, MessageTypeDefOf.NeutralEvent);
				return;
			}

			if (useNanameWalls && DefDatabase<ThingDef>.GetNamedSilentFail("Ship_Beam_NAWDiagonal") == null)
            {
				Messages.Message("Naname ship hull def not found", null, MessageTypeDefOf.NeutralEvent);
				return;
			}
			Texture2D tex = TextureUtility.LoadTextureFromSos2Folder("Blueprint.png", useBuiltInTexture:false);
			if (tex == null)
            {
				return;
            }
			cellsToDesignate = new HashSet<IntVec3>();
			floorCells = new HashSet<IntVec3>();

			for (int x = 0; x < Mathf.Min(map.Size.x, tex.width); x++)
			{
				for (int z = 0; z < Mathf.Min(map.Size.z, tex.height); z++)
				{
					Color color = tex.GetPixel(x, z);
					if (IsRed(color))
					{
						cellsToDesignate.Add(new IntVec3(x, 0, z));
					}
					if (IsGreen(color))
					{
						floorCells.Add(new IntVec3(x, 0, z));
					}
				}
			}
			if (placeActualBuildings)
            {
				foreach (IntVec3 item in cellsToDesignate)
				{
					try
					{
						if (map.thingGrid.ThingAt(item, ThingCategory.Building) == null)
						{
							if (!useNanameWalls)
							{
								ShipDesignParts.SpawnHull(map, item, Faction.OfPlayer); //the slopes are drawn by the game
							}
                            else
                            {
								SpawnAndSetFaction(ThingDef.Named("Ship_Beam_NAWDiagonal"), item, map, Rot4.North);
							}
						}
					}
					catch (Exception e)
					{
						// if parts of the blueprint from external file failed to spawn, that isn't  considered major issue
						Log.Warning(e.Message);
					}
				}
				foreach (IntVec3 item in floorCells)
				{
					try
					{
						if (map.thingGrid.ThingAt(item, ThingCategory.Building) == null)
						{
							ShipFloor.Put(map, item);
						}
					}
					catch (Exception e)
					{
						Log.Warning(e.Message);
					}
				}
			}
            else
            {
				Designator_Plan_Add adder = new Designator_Plan_Add();
				adder.PlanCells(cellsToDesignate);
			}
		}
	}
}
