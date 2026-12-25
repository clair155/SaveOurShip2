using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace SaveOurShip2
{
	//The ship designs are written with the old parts of SOS2. Ships that are made from them get the parts of gravships:
	//gravship hull and autodoors in place of ship hull and airlocks, with hidden conduits for the power and heat that the old parts lead, and clamps that hang on the wall.
	//RimWorld draws the slope between two walls of gravship hull itself, so the corner pieces are left out.
	//Vents, solar generators and all parts of mechanoids and archotechs have no counterpart and stay as they are.
	//The water systems are left out if Dubs Bad Hygiene is not there, they only use power without it.
	public static class ShipDesignParts
	{
		private static readonly HashSet<ThingDef> corners = new HashSet<ThingDef>
		{
			ResourceBank.ThingDefOf.Ship_Corner_OneOne, ResourceBank.ThingDefOf.Ship_Corner_OneOneFlip,
			ResourceBank.ThingDefOf.Ship_Corner_OneTwo, ResourceBank.ThingDefOf.Ship_Corner_OneTwoFlip,
			ResourceBank.ThingDefOf.Ship_Corner_OneThree, ResourceBank.ThingDefOf.Ship_Corner_OneThreeFlip
		};

		private static readonly bool water = ModLister.HasActiveModWithName("Dubs Bad Hygiene");

		private static ShipDef lastDesign;
		private static List<ShipShape> lastParts;

		//parts of a new ship. All hull of a wreck is wrecked, the old parts are replaced by the wrecked ones there
		public static List<ShipShape> For(ShipDef design, int wreckLevel = 0)
		{
			if (wreckLevel > 2)
				return design.parts;
			if (design != lastDesign)
			{
				lastParts = Convert(design.parts);
				lastDesign = design;
			}
			return lastParts;
		}

		private static List<ShipShape> Convert(List<ShipShape> parts)
		{
			HashSet<IntVec3> plated = new HashSet<IntVec3>(); //cells with plain floor
			HashSet<IntVec3> floor = new HashSet<IntVec3>(); //cells of the ship without the corners
			HashSet<IntVec3> built = new HashSet<IntVec3>(); //cells with anything on the floor
			HashSet<IntVec3> closed = new HashSet<IntVec3>(); //walls and doors
			HashSet<IntVec3> lines = new HashSet<IntVec3>(); //cells that lead power
			HashSet<IntVec3> pipes = new HashSet<IntVec3>(); //cells that lead heat
			foreach (ShipShape shape in parts)
			{
				ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(shape.shapeOrDef);
				if (def?.building == null)
					continue;
				CompProps_ShipCachePart part = def.GetCompProperties<CompProps_ShipCachePart>();
				foreach (IntVec3 c in GenAdj.OccupiedRect(new IntVec3(shape.x, 0, shape.z), shape.rot, def.size))
				{
					if (part?.AnyPart == true && !corners.Contains(def))
						floor.Add(c);
					if (part?.Plating == true)
						plated.Add(c);
					else
						built.Add(c);
					if (def.IsDoor || (def.Fillage == FillCategory.Full && def.passability == Traversability.Impassable))
						closed.Add(c);
					if (def.building.isPowerConduit)
						lines.Add(c);
					if (def.altitudeLayer == AltitudeLayer.Conduits && def.HasComp(typeof(CompShipHeat)))
						pipes.Add(c);
				}
			}

			List<ShipShape> result = new List<ShipShape>(parts.Count * 2);
			HashSet<IntVec3> walls = new HashSet<IntVec3>();
			List<ShipShape> leftOut = new List<ShipShape>();
			void Add(ShipShape shape, IntVec3 c, ThingDef def, bool stuff = false, Rot4 rot = default)
			{
				result.Add(new ShipShape { shapeOrDef = def.defName, x = c.x, z = c.z, rot = rot, stuff = stuff ? ThingDefOf.Plasteel.defName : null, colorDef = stuff ? shape.colorDef : null });
			}
			void AddFloor(ShipShape shape, IntVec3 c)
			{
				if (plated.Add(c))
					Add(shape, c, ResourceBank.ThingDefOf.ShipHullTile);
			}
			void AddLine(ShipShape shape, IntVec3 c)
			{
				if (lines.Add(c))
					Add(shape, c, ThingDefOf.HiddenConduit);
			}
			void AddWall(ShipShape shape, IntVec3 c, bool conduits)
			{
				AddFloor(shape, c);
				if (walls.Add(c))
					Add(shape, c, ThingDefOf.GravshipHull, true);
				if (!conduits)
					return;
				AddLine(shape, c);
				if (pipes.Add(c))
					Add(shape, c, EP_DefOf.HiddenShipHeatConduit);
			}
			foreach (ShipShape shape in parts)
			{
				ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(shape.shapeOrDef);
				IntVec3 c = new IntVec3(shape.x, 0, shape.z);
				if (def == null)
					result.Add(shape);
				else if (def == ResourceBank.ThingDefOf.Ship_Beam || def == ResourceBank.ThingDefOf.Ship_Beam_Unpowered)
					AddWall(shape, c, def == ResourceBank.ThingDefOf.Ship_Beam);
				else if (def == ResourceBank.ThingDefOf.ShipAirlock)
				{
					AddFloor(shape, c);
					Add(shape, c, EP_DefOf.Autodoor, true);
					AddLine(shape, c);
				}
				else if (def == ResourceBank.ThingDefOf.ShipAirlockBeam && !built.Contains(c - shape.rot.FacingCell))
				{
					AddWall(shape, c, true);
					Add(shape, c - shape.rot.FacingCell, ResourceBank.ThingDefOf.WallShipAirlockBeam, rot: shape.rot);
				}
				else if (corners.Contains(def))
				{
					//some of them close a room
					foreach (IntVec3 v in GenAdj.OccupiedRect(c, shape.rot, def.size))
					{
						if (GenAdj.CardinalDirections.Any(d => floor.Contains(v + d) && !closed.Contains(v + d)))
							AddWall(shape, v, false);
					}
					leftOut.Add(shape);
				}
				else if (water || !def.defName.StartsWith("Ship_LifeSupport"))
					result.Add(shape);
			}

			//others are all that holds two parts of a ship together
			floor.UnionWith(walls);
			List<HashSet<IntVec3>> groups = Groups(floor);
			foreach (ShipShape shape in leftOut)
			{
				List<IntVec3> cells = GenAdj.OccupiedRect(new IntVec3(shape.x, 0, shape.z), shape.rot, ThingDef.Named(shape.shapeOrDef).size).ToList();
				List<HashSet<IntVec3>> joined = groups.Where(g => cells.Any(v => g.Contains(v) || GenAdj.CardinalDirections.Any(d => g.Contains(v + d)))).ToList();
				if (joined.Count < 2)
					continue;
				foreach (IntVec3 v in cells)
				{
					AddWall(shape, v, false);
					joined[0].Add(v);
				}
				foreach (HashSet<IntVec3> g in joined.Skip(1))
				{
					joined[0].UnionWith(g);
					groups.Remove(g);
				}
			}
			return result;
		}

		private static List<HashSet<IntVec3>> Groups(HashSet<IntVec3> cells)
		{
			List<HashSet<IntVec3>> groups = new List<HashSet<IntVec3>>();
			HashSet<IntVec3> left = new HashSet<IntVec3>(cells);
			while (left.Count > 0)
			{
				HashSet<IntVec3> group = new HashSet<IntVec3>();
				Queue<IntVec3> open = new Queue<IntVec3>();
				open.Enqueue(left.First());
				left.Remove(open.Peek());
				while (open.Count > 0)
				{
					IntVec3 c = open.Dequeue();
					group.Add(c);
					foreach (IntVec3 d in GenAdj.CardinalDirections)
					{
						if (left.Remove(c + d))
							open.Enqueue(c + d);
					}
				}
				groups.Add(group);
			}
			return groups;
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
				Place(map, c, ResourceBank.ThingDefOf.ShipHullTile);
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
