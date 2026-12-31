using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	//The parts that ships are made of. Hull and airlocks are gravship hull and autodoors, with hidden conduits for power and heat in them, and clamps hang on the wall.
	//The designs in Defs/Misc/ShipDefs were rebuilt with these parts by Source/1.7/Tools/ship_designs.py.
	public static class ShipDesignParts
	{
		private static readonly bool water = ModLister.HasActiveModWithName("Dubs Bad Hygiene");
		private static readonly string[] hull = { ThingDefOf.GravshipHull.defName, EP_DefOf.Autodoor.defName };
		private static readonly string[] inHull = { ThingDefOf.HiddenConduit.defName, EP_DefOf.HiddenShipHeatConduit.defName };

		//the water systems are left out if Dubs Bad Hygiene is not there, they only use power without it. All hull of a wreck is wrecked
		public static IEnumerable<ShipShape> For(ShipDef design, int wreckLevel = 0, bool withDrives = true)
		{
			IEnumerable<ShipShape> parts = water ? design.parts : design.parts.Where(s => !s.shapeOrDef.StartsWith("Ship_LifeSupport"));
			if (!withDrives)
				parts = WithThrusters(parts);
			return wreckLevel > 2 ? Wrecked(parts) : parts;
		}

		public static IEnumerable<IntVec3> FloorOf(ShipDef design)
		{
			return design.parts.Where(IsFloor).Select(s => new IntVec3(s.x, 0, s.z)).Distinct();
		}

		//for prices. A piece of hull counts once, its floor stands for it and for the lines and pipes in it
		public static int SizeOf(ShipDef design)
		{
			return design.parts.Count(s => !hull.Contains(s.shapeOrDef) && !inHull.Contains(s.shapeOrDef) && s.shapeOrDef != "VGE_HiddenOxygenPipe");
		}

		private static bool IsFloor(ShipShape shape)
		{
			return shape.shapeOrDef == TerrainDefOf.Substructure.defName;
		}

		//Two small thrusters at the stern and hull in place of each JT drive, for players who have not found it yet. The designs have pipes and a tank for them
		private static IEnumerable<ShipShape> WithThrusters(IEnumerable<ShipShape> parts)
		{
			string drive = ResourceBank.ThingDefOf.Ship_Engine_Interplanetary.defName;
			ShipShape wall = parts.FirstOrDefault(s => s.shapeOrDef == ThingDefOf.GravshipHull.defName);
			HashSet<IntVec3> floor = parts.Where(IsFloor).Select(s => new IntVec3(s.x, 0, s.z)).ToHashSet();
			foreach (ShipShape shape in parts)
			{
				if (shape.shapeOrDef != drive)
				{
					yield return shape;
					continue;
				}
				IntVec3 center = new IntVec3(shape.x, 0, shape.z);
				IntVec3 ahead = shape.rot.FacingCell;
				IntVec3 side = shape.rot.RighthandCell;
				for (int column = -1; column <= 1; column++)
				{
					for (int row = -1; row <= 1; row++)
					{
						IntVec3 c = center + side * column + ahead * row;
						if (floor.Add(c))
							yield return Part(TerrainDefOf.Substructure.defName, c, Rot4.North);
						yield return Part(ThingDefOf.HiddenConduit.defName, c, Rot4.North);
						if (column == 0 || row == 1)
							yield return Part(ThingDefOf.GravshipHull.defName, c, Rot4.North, ThingDefOf.Plasteel.defName, wall.colorDef);
						else if (row == -1)
							yield return Part(EP_DefOf.SmallThruster.defName, c, shape.rot);
					}
				}
			}
		}

		private static ShipShape Part(string def, IntVec3 c, Rot4 rot, string stuff = null, string color = null)
		{
			return new ShipShape { shapeOrDef = def, stuff = stuff, x = c.x, z = c.z, rot = rot, colorDef = color };
		}

		//wrecked walls and doors have their own floor, there are no conduits in them and nothing hangs on them
		private static IEnumerable<ShipShape> Wrecked(IEnumerable<ShipShape> parts)
		{
			HashSet<IntVec3> walls = parts.Where(s => hull.Contains(s.shapeOrDef)).Select(s => new IntVec3(s.x, 0, s.z)).ToHashSet();
			foreach (ShipShape shape in parts)
			{
				if (shape.shapeOrDef == ResourceBank.ThingDefOf.WallShipAirlockBeam.defName || shape.shapeOrDef == "OxygenPump")
					continue;
				if ((IsFloor(shape) || inHull.Contains(shape.shapeOrDef)) && walls.Contains(new IntVec3(shape.x, 0, shape.z)))
					continue;
				yield return shape;
			}
		}

		private static readonly HashSet<string> oldParts = new HashSet<string> { "ShipHullTile", "Ship_Beam", "ShipPilotSeatMini", "ShipCapacitor", "ShipCapacitorSmall", "Ship_Engine_Small", "Ship_Engine", "ShipInside_PassiveVent", "ShipInside_SolarGenerator" };

		//ships of other mods can still be made of parts that this version does not have
		public static void FindOldParts()
		{
			foreach (ShipDef design in DefDatabase<ShipDef>.AllDefs.Where(d => d.parts != null && (oldParts.Contains(d.core.shapeOrDef ?? "") || d.parts.Any(s => oldParts.Contains(s.shapeOrDef)))))
				Log.Error("SOS2: ".Colorize(Color.cyan) + design.modContentPack?.Name + ": the ship " + design + " is made of parts that do not exist any more. Its file has to be converted with Source/1.7/Tools/ship_designs.py");
		}

		//All ship floor has a roof, but solar panelling outside needs the sun
		public static void OpenRoofOver(Thing panel)
		{
			if (panel.Map.roofGrid.RoofAt(panel.Position) == ResourceBank.RoofDefOf.RoofShip && (panel.Position.GetRoom(panel.Map)?.UsesOutdoorTemperature ?? false))
				panel.Map.roofGrid.SetRoof(panel.Position, null);
		}

		[HarmonyPatch(typeof(CompPowerPlant), "PostSpawnSetup")]
		public static class PanelBuilt
		{
			public static void Postfix(CompPowerPlant __instance, bool respawningAfterLoad)
			{
				//while a map is made there are no rooms yet, PostGenerateShipDef does it then
				if (!respawningAfterLoad && __instance is VanillaGravshipExpanded.CompPowerPlantSolarPanelling && !ShipInteriorMod2.MoveShipFlag && __instance.parent.Map.regionAndRoomUpdater.Enabled)
					OpenRoofOver(__instance.parent);
			}
		}

		//a wall for ships that are not made from a design
		public static void SpawnHull(Map map, IntVec3 c, Faction faction)
		{
			foreach (ThingDef def in new[] { ThingDefOf.GravshipHull, ThingDefOf.HiddenConduit, EP_DefOf.HiddenShipHeatConduit })
			{
				Thing part = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Plasteel : null);
				part.SetFaction(faction);
				GenSpawn.Spawn(part, c, map);
			}
		}

		public static bool IsLine(Thing t)
		{
			return t.def == ThingDefOf.HiddenConduit || t.def == EP_DefOf.HiddenShipHeatConduit;
		}

		//Hidden conduits can not be damaged. In the hull of other ships they go with the wall, like the lines of the old hull
		public static void RemoveLines(Map map, IntVec3 c, bool ofPlayer = false)
		{
			foreach (Thing line in c.GetThingList(map).Where(t => IsLine(t) && (ofPlayer || t.Faction != Faction.OfPlayer)).ToList())
				line.Destroy();
		}

		//a docking clamp hangs on this wall
		public static bool HasClamp(Map map, IntVec3 c)
		{
			return GenAdj.CardinalDirections.Any(d => (c + d).InBounds(map) && map.GetThingOfDefAt(c + d, ResourceBank.ThingDefOf.WallShipAirlockBeam)?.Rotation.FacingCell == -d);
		}

		//restores a wrecked or foamed wall or door
		public static void Restore(Map map, IntVec3 c, ThingDef def)
		{
			if (def == EP_DefOf.Autodoor && !ShipFloor.At(map, c)) //hull brings its own floor
				ShipFloor.Restore(map, c);
			Place(map, c, def);
			Place(map, c, ThingDefOf.HiddenConduit);
			if (def == ThingDefOf.GravshipHull)
				Place(map, c, EP_DefOf.HiddenShipHeatConduit);
			FleckMaker.ThrowMetaPuffs(CellRect.SingleCell(c), map);
		}

		private static void Place(Map map, IntVec3 c, ThingDef def)
		{
			if (map.GetThingOfDefAt(c, def) != null)
				return;
			ThingDef stuff = MaterialFor(map, c, def);
			if (DebugSettings.godMode)
			{
				Thing part = ThingMaker.MakeThing(def, stuff);
				part.SetFactionDirect(Faction.OfPlayer);
				GenSpawn.Spawn(part, c, map);
			}
			else
				GenConstruct.PlaceBlueprintForBuild(def, c, map, Rot4.North, Faction.OfPlayer, stuff);
		}

		//walls and doors are made of the same as the nearest hull, everything else of what the player has chosen in the build menu
		public static ThingDef MaterialFor(Map map, IntVec3 c, ThingDef def)
		{
			if (!def.MadeFromStuff)
				return null;
			if (def == ThingDefOf.GravshipHull || def.IsDoor)
			{
				foreach (IntVec3 v in GenRadial.RadialCellsAround(c, 12f, false))
				{
					Building wall = v.InBounds(map) ? v.GetEdifice(map) : null;
					if (wall?.def == ThingDefOf.GravshipHull && wall.Stuff != null && wall.Stuff.stuffProps.CanMake(def))
						return wall.Stuff;
				}
			}
			return BuildCopyCommandUtility.FindAllowedDesignator(def)?.StuffDef ?? GenStuff.DefaultStuffFor(def);
		}
	}
}
