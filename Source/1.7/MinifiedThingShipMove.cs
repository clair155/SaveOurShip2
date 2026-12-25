using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using Verse;
using RimWorld;
using RimWorld.Planet;

namespace SaveOurShip2
{
	class MinifiedThingShipMove : MinifiedThing
	{
		public Building shipRoot;
		public SpaceShipCache wreck; //can be nothing but floor, then it has no root
		public IntVec3 bottomLeftPos;
		public byte shipRotNum;
		public bool includeRock = false;
		public Map targetMap = null;
		public float fuelPaidByTarget = 0;
		public Faction fac = null;

		protected override void Tick()
		{
			base.Tick();
			if (Find.Selector.SelectedObjects.Count > 1 || !Find.Selector.SelectedObjects.Contains(this))
			{
				if (InstallBlueprintUtility.ExistingBlueprintFor(this) != null)
				{
					//move to target map, claim moved ships for player
					if (fuelPaidByTarget > 0) //moved with bay, paid by target map
					{
						Log.Message("SOS2 fuelPaidByTarget: " + fuelPaidByTarget);
						var targetMapComp = targetMap.GetComponent<ShipMapComp>();
						List<CompEngineTrail> engines = new List<CompEngineTrail>();
						foreach (SpaceShipCache ship in targetMapComp.ShipsOnMap.Values)
						{
							if (ship.CanFire() && ship.HasMannedBridge() && ship.HasRCS())
							{
								engines.AddRange(ship.Engines.Where(e => e.Props.fuelUse > 0));
							}
						}
						SpaceShipCache.ConsumeFuel(engines, fuelPaidByTarget);
					}
					ShipInteriorMod2.MoveShip(shipRoot ?? ShipFloor.TempRoot(wreck), targetMap, InstallBlueprintUtility.ExistingBlueprintFor(this).Position - bottomLeftPos, fac, shipRotNum, includeRock);
				}
				if (!Destroyed)
					Destroy(DestroyMode.Vanish);
			}
		}

		protected override void DrawAt(Vector3 drawLoc, bool flip = false)
		{
			if (Graphic is Graphic_Single)
			{
				Graphic.Draw(drawLoc, Rot4.North, this, 0f);
				return;
			}
			Graphic.Draw(drawLoc, Rot4.South, this, 0f);
		}
	}
}
