using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using Verse;
using RimWorld;

namespace SaveOurShip2
{
	public class PlaceWorker_MoveShip : PlaceWorker
	{
		public override void DrawGhost(ThingDef def, IntVec3 loc, Rot4 rot, Color ghostCol, Thing thing = null)
		{
			if (thing is ShipMoveBlueprint ship)
			{
				ship.DrawGhost(loc);
			}
		}

		public override AcceptanceReport AllowsPlacing(BuildableDef def, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore = null, Thing thing = null)
		{
			if (thing is ShipMoveBlueprint ship)
			{
				try
				{
					ShipMapComp mapComp = map.GetComponent<ShipMapComp>();
					AcceptanceReport result = true;
					IEnumerable<SketchEntity> entities;
					if (ship.extenderSketch != null)
						entities = ship.shipSketch.Entities.Concat(ship.extenderSketch?.Entities);
					else
						entities = ship.shipSketch.Entities;
					foreach (SketchEntity current in entities)
					{
						IntVec3 vec = loc + current.pos;
						if (!vec.InBounds(map))
						{
							result = false;
							break;
						}
						//same rules as for a landing gravship, but nothing is cleared away for a ship that is moved by a salvage bay
						if (!Designator_MoveGravship.IsValidCell(vec, map) || vec.Roofed(map) || mapComp.MapShipCells.ContainsKey(vec)
							|| vec.GetThingList(map).Any(t => t is Building b && (b.def.passability == Traversability.Impassable || b is Building_SteamGeyser)))
						{
							current.DrawGhost(vec, ShipMoveBlueprint.BlockedColor);
							result = false;
						}
					}
					if (ship.conflictSketch != null && !ship.conflictSketch.Entities.NullOrEmpty())
					{
						foreach (SketchEntity current in ship.conflictSketch.Entities) //no buildings allowed in this
						{
							IntVec3 vec = loc + current.pos;
							if (!vec.InBounds(map))
							{
								result = false;
								break;
							}
							if (vec.GetFirstBuilding(map) != null || ShipFloor.At(map, vec))
							{
								result = false;
								break;
							}
						}
					}
					return result;
				}
				catch (Exception ex)
				{
					Log.ErrorOnce($"SoS 2: error placing ship move blueprint. Exception: { ex.Message } Trace: {ex.StackTrace}", 42171823);
					return false;
				}
			}
			return true;
		}
	}
}
