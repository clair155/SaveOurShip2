using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Verse;
using Verse.AI;
using RimWorld;
using UnityEngine;
using Vehicles;
using static HarmonyLib.Code;
using RimWorld.Planet;
using PipeSystem;

namespace SaveOurShip2
{
	public partial class SpaceShipCache
	{
		//td no function on ship parts if no bridge (tur,eng,sen)
		//functionality:
		//post load or after ship spawn: rebuild cache
		//shipmove: if moved vec - offset/rot area, if diff map rem from curr, add to target

		//on shipPart added
		//possible merge: ooc - add all parts to this ship / ic - same but shrink destroyedarea

		//on shipPart removed
		//possible split: ooc - check for bridge, ic - detach, ooc - RebuildCache for each dcon bridge, -1 to rest

		//other buildings: +-for count, mass if on shipPart

		public HashSet<IntVec3> Area = new HashSet<IntVec3>(); //shipParts add to area, removed in despawn, detach
		public HashSet<IntVec3> AreaDestroyed = new HashSet<IntVec3>(); //total area destroyed in combat
		public HashSet<Building> Parts = new HashSet<Building>(); //shipParts only
		public HashSet<Building> Buildings = new HashSet<Building>(); //all on ship parts, even partially
																	  //for rebuild after battle, reset before combat, rebuild gizmo
		public HashSet<Tuple<ThingDef, IntVec3, Rot4>> BuildingsDestroyed = new HashSet<Tuple<ThingDef, IntVec3, Rot4>>(); //without a def: floor
		//foam gens will try and fill this
		public HashSet<Tuple<bool, IntVec3, int>> BuildingsToFoam = new HashSet<Tuple<bool, IntVec3, int>>();
		public HashSet<Building> BuildingsNonRot = new HashSet<Building>();
		public List<CompEngineTrail> Engines = new List<CompEngineTrail>();
		public List<CompRCSThruster> RCSs = new List<CompRCSThruster>();
		public List<CompShipHeatPurge> HeatPurges = new List<CompShipHeatPurge>();
		public List<CompShipHeatShield> Shields = new List<CompShipHeatShield>();
		public List<CompCryptoLaunchable> Pods = new List<CompCryptoLaunchable>();
		public List<Building_ShipBridge> Bridges = new List<Building_ShipBridge>();
		public List<Building_ShipBridge> AICores = new List<Building_ShipBridge>();
		public HashSet<Building_ShipTurret> Turrets = new HashSet<Building_ShipTurret>();
		public List<CompShipBay> Bays = new List<CompShipBay>();
		public List<Building_ShipSensor> Sensors = new List<Building_ShipSensor>();
		public List<CompHullFoamDistributor> FoamDistributors = new List<CompHullFoamDistributor>();
		public List<ThingComp> LifeSupports = new List<ThingComp>(); //oxygen pumps. VGE gives them its own comp
		private Map map;
		public Map Map
		{
			get { return map; }
			set
			{
				map = value;
				if (map == null)
					mapComp = null;
				else
					mapComp = map.GetComponent<ShipMapComp>();
			}
		}
		public ShipMapComp mapComp;
		public Building_ShipBridge Core; //main bridge
		public HashSet<Building_GravEngine> GravEngines = new HashSet<Building_GravEngine>(); //only one can launch, the temporary one is here for a tick after a move
		public Building_GravEngine GravEngine => Core?.TryGetComp<CompGravshipFacility>()?.engine ?? GravEngines.FirstOrDefault(); //moves the ship
		public int Index = -1;
		private string name;
		public string Name
		{
			set
			{
				foreach (Building_ShipBridge b in Bridges)
					b.ShipName = value;
				name = value;
			}
			get
			{
				Building_GravEngine engine = GravEngine;
				return engine != null && !engine.nameHidden ? engine.RenamableLabel : name; //the name of the gravship
			}
		}
		public Faction Faction => GetFaction();
		Faction GetFaction()
		{
			if (Parts.NullOrEmpty()) //nothing but floor
				return Map?.ParentFaction ?? Faction.OfPlayer;
			if (Parts.Any(b => !b.TryGetComp<CompShipCachePart>().Props.Plating))
				return Parts.First(b => !b.TryGetComp<CompShipCachePart>().Props.Plating).Faction;
			else
				return Parts.FirstOrDefault().Faction;
		}
		public void Capture(Faction fac)
		{
			foreach (Building building in Buildings)
			{
				if (building.def.CanHaveFaction)
					building.SetFaction(fac);
			}
			foreach (VehiclePawn shuttle in map.listerThings.GetThingsOfType<VehiclePawn>())
			{
				if (shuttle.Faction != fac && Area.Contains(shuttle.Position))
				{
					shuttle.DisembarkAll();
					shuttle.ignition.Drafted = false;
					shuttle.SetFaction(fac);
				}
			}
		}
		//threat
		public int BuildingCount = 0;
		public int BuildingCountAtCombatStart = 0;
		public int ThreatRaw = 0;
		public int Threat => ThreatRaw + Mass / 100;
		public float ThreatCurrent; //updates on ActualThreatPerSegment
		public float[] ThreatPerSegment = new[] { 1f, 1f, 1f, 1f };
		public float[] ActualThreatPerSegment()
		{
			ThreatCurrent = 0;
			float[] actualThreatPerSegment = (float[])ThreatPerSegment.Clone();
			foreach (var turret in Turrets)
			{
				int threat = turret.heatComp.Props.threat;
				if (!turret.IsThreat)
				{
					if (turret.heatComp.Props.maxRange > 150) //long
					{
						actualThreatPerSegment[0] -= threat / 6f;
						actualThreatPerSegment[1] -= threat / 4f;
						actualThreatPerSegment[2] -= threat / 2f;
						actualThreatPerSegment[3] -= threat;
					}
					else if (turret.heatComp.Props.maxRange > 100) //med
					{
						actualThreatPerSegment[0] -= threat / 4f;
						actualThreatPerSegment[1] -= threat / 2f;
						actualThreatPerSegment[2] -= threat;
					}
					else if (turret.heatComp.Props.maxRange > 50) //short
					{
						actualThreatPerSegment[0] -= threat / 2f;
						actualThreatPerSegment[1] -= threat;
					}
					else //cqc
						actualThreatPerSegment[0] -= threat;
				}
				else //turrets that can fire
				{
					ThreatCurrent += threat;
				}
			}
			return actualThreatPerSegment;
		}
		//movement
		public int Mass = 0;
		public int EngineMass = 0;
		public int MassSum => Mass + EngineMass;
		public float MassActual => Mathf.Pow(MassSum, 1.2f) / 14;
		private int fuelOptimizerCount = 0;
		public int EffectiveFuelOptimizerCount
		{
			get
			{
				return Mathf.Min(fuelOptimizerCount, 2);
			}
		}
		public float MassTakeoff
		{
			get
			{
				const float gravEnineMassMultiplier = 0.4f;
				return !GravEngines.NullOrEmpty() ? MassActual * gravEnineMassMultiplier : MassActual;
			}
		}
		//what the engines and their tanks can hold
		public float MaxTakeoff => Engines.Sum(e => e.TankCapacity) + TanksOf(Engines).Sum(t => t.StorageCapacity);
		public float ThrustRaw = 0;
		// Thrust to weight of the engines that are burning now
		public float CurrentThrustRatio => ThrustToWeight(Engines.Where(e => e.active && e.CanFire()).Sum(e => e.PreciseThrust));
		// Thrust to weight with every engine burning
		public float MaxThrustRatio => ThrustToWeight(Engines.Sum(e => e.PreciseThrust));
		private float ThrustToWeight(float thrustRaw)
		{
			return thrustRaw * TWRMath.TWRSmallMultiplier * TWRMath.TWRLargeMultiplier / Mathf.Pow(MassSum, 1.2f);
		}
		public float PerFuelUse
		{
			get
			{
				float maxThrustRatio = MaxThrustRatio;
				if (!(maxThrustRatio > 0f)) //also NaN, when nothing has mass
					return 0f;
				return Engines.Sum(e => e.PodFueled ? e.Props.fuelUse * 2 : e.Props.fuelUse) / maxThrustRatio;
			}
		}
		//the way most of the thrust goes, thrusters of a gravship can face different ways
		public int Rot => Engines.GroupBy(e => e.parent.Rotation.AsInt).MaxBy(g => g.Sum(e => e.PreciseThrust)).Key;
		public bool IsWreck => Core == null; //not a real ship
		public bool IsStuck => IsWreck || Bridges.All(b => b.TacCon) || Engines.NullOrEmpty(); //ship but cant move on its own
																							   // A cache for persistent UI to avoid intorducing extra data structures
		public string cachedTooltip;
		public bool CanFire() //ship has any engine that can fire
		{
			if (IsStuck)
				return false;
			if (Engines.Any(e => e.CanFire()))
				return true;
			return false;
		}
		public bool CanMove() //ship can move if it can fire and is aligned to map rot
		{
			if (IsStuck)
				return false;
			if (Engines.Any(e => e.CanFire(new Rot4(mapComp.EngineRot))))
				return true;
			return false;
		}
		public bool IsStuckAndNotAssisted() //is the stuck ship docked to a ship that can move
		{
			if (IsStuck)
			{
				if (mapComp.Docked.Any())
				{
					foreach (int i in DockedTo())
					{
						var ship = mapComp.ShipsOnMap[i];
						if (ship.CanMove())
							return false;
					}
				}
				return true;
			}
			return false;
		}

		public float ThrustToWeight() //actual combat t/w, calcs in docked
		{
			if (mapComp.Docked.NullOrEmpty())
			{
				//Log.Message(Index + " - 1 - " + EnginePower() / Mathf.Pow(BuildingCount, 1.1f));
				return EnginePower() / Mathf.Pow(MassSum, 1.2f); //Mathf.Pow(BuildingCount, 1.1f);
			}

			float p = EnginePower();
			int c = MassSum;
			foreach (int i in DockedTo())
			{
				var ship = mapComp.ShipsOnMap[i];
				p += ship.EnginePower();
				c += ship.MassSum;
			}
			//Log.Message(Index + " - 2 - " + p / Mathf.Pow(c, 1.1f));
			return p / Mathf.Pow(c, 1.2f);
		}
		public float EnginePower()
		{
			if (IsStuck)
				return 0;
			float enginePower = 0;
			foreach (var engine in Engines)
			{
				if (engine.CanFire(new Rot4(mapComp.EngineRot)))
				{
					enginePower += engine.PreciseThrust;
				}
			}
			return enginePower;
		}
		public HashSet<int> DockedTo() //all other ships docked to this
		{
			HashSet<int> dockedTo = new HashSet<int>();
			foreach (Building_ShipAirlock b in mapComp.Docked.Where(d => d.dockedTo != null))
			{
				int i = mapComp.ShipIndexOnVec(b.Position);
				int i2 = mapComp.ShipIndexOnVec(b.dockedTo.Position);
				if (i < 0 || i2 < 0)
					continue;
				if (i == Index && i2 != Index) //dock on this, get docked
				{
					dockedTo.Add(i2);
				}
				if (i2 == Index && i != Index) //reverse
				{
					dockedTo.Add(i);
				}
			}
			return dockedTo;
		}
		public void MoveAtThrustToWeight(float thrust)
		{
			thrust *= Mathf.Pow(MassSum, 1.2f);
			List<CompEngineTrail> list = new List<CompEngineTrail>();
			list = Engines.Where(e => e.CanFire(new Rot4(mapComp.EngineRot))).OrderBy(e => e.PreciseThrust).ThenBy(e => e.Props.energy).ThenBy(e => e.Props.reactionless).ToList();
			float accumulatedThrust = 0;
			foreach (CompEngineTrail engine in list)
			{
				//Log.Message(Index + " " + engine);
				accumulatedThrust += engine.PreciseThrust;
				engine.On();
				if (accumulatedThrust > thrust)
					return;
			}
		}
		public void EnginesOff()
		{
			foreach (var engine in Engines)
			{
				engine.Off();
			}
		}
		//shipmove
		public byte ForceRePower = 0; //0 - no, 1 - same map, 2 - different map
		public void ForceRePowerOnTick()
		{
			if (Core?.PowerComp?.PowerNet == null)
			{
				ForceRePower = 0;
				return;
			}

			//Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " ForceRePower mode: " + ForceRePower);

			try
			{
				if (ForceRePower == 2) //reconnect
				{
					List<CompPower> pComps = new List<CompPower>();
					foreach (CompPower p in Core.PowerComp.PowerNet.connectors)
					{
						pComps.Add(p);
					}
					foreach (CompPower p in pComps)
					{
						p.TryManualReconnect();
					}
				}
				//repower
				foreach (CompPowerTrader p in Core.PowerComp.PowerNet.powerComps)
				{
					if (!p.PowerOn && FlickUtility.WantsToBeOn(p.parent) && !p.parent.IsBrokenDown())
					{
						PowerNet.partsWantingPowerOn.Add(p);
					}
				}
				foreach (CompPowerTrader p in PowerNet.partsWantingPowerOn)
				{
					p.PowerOn = true;
				}
			}
			catch (Exception e)
			{
				Log.Warning("SOS2: " + e);
			}
			ForceRePower = 0;
		}
		//fly to the target map or to a tile without a map, the landing place is picked on arrival
		public void TryApproachingToMap(float fuelPercentNeeded, Map targetMap, PlanetTile? targetTile = null)
		{
			string failReason = MoveFailReason(fuelPercentNeeded, true);
			if (!failReason.NullOrEmpty())
			{
				Messages.Message(failReason, Core, MessageTypeDefOf.NeutralEvent);
				return;
			}
			if (ShipInteriorMod2.OtherShipOnItsWay())
				return;
			Map originMap = Map;
			ShipMapComp transitComp = mapComp;
			Vector3 originDrawPos = originMap.Parent.DrawPos;
			PlanetTile originTile = originMap.Tile;
			bool originIsSpace = originMap.IsSOS2Space();
			//anything else on the map stays behind, so the ship needs its own transit map
			if (NeedsTransitMap)
			{
				WorldObjectOrbitingShip transit = (WorldObjectOrbitingShip)WorldObjectMaker.MakeWorldObject(ResourceBank.WorldObjectDefOf.WreckSpace);
				transit.SetFaction(Faction.OfPlayer);
				transit.Tile = ShipInteriorMod2.FindWorldTile();
				Find.WorldObjects.Add(transit);
				Map transitMap = MapGenerator.GenerateMap(originMap.Size, transit, transit.MapGeneratorDef);
				transit.drawPos = originDrawPos;
				transit.outputLevel = ShipDestination.OutputLevel(originMap);
				transitMap.fogGrid.ClearAllFog();
				transitComp = transitMap.GetComponent<ShipMapComp>();
				ShipInteriorMod2.PlaceShip(this, transitMap, CenterShipOnMap(transitMap));
			}
			foreach (SpaceShipCache ship in transitComp.ShipsOnMap.Values) //without the parts that stayed behind
				ShipInteriorMod2.CloseHull(ship.Buildings);
			WorldObjectOrbitingShip transitParent = (WorldObjectOrbitingShip)transitComp.map.Parent;
			transitComp.MoveToMap = targetMap;
			transitComp.MoveToTile = targetTile ?? targetMap.Tile;
			transitParent.originDrawPos = originDrawPos;
			transitParent.targetDrawPos = targetMap?.Parent.DrawPos ?? ShipDestination.PosOf(transitComp.MoveToTile);
			transitComp.Heading = originIsSpace ? -1 : 1;
			transitComp.Takeoff = !originIsSpace;
			transitComp.BurnTimer = Find.TickManager.TicksGame;
			transitComp.PrevTile = originTile;
			transitComp.Approaching = true;
			transitComp.LandingRitualOffered = false;
			transitComp.StartTransit();
			Building_ShipBridge root = transitComp.MapRootListAll.FirstOrDefault();
			if (root != null)
				CameraJumper.TryJump(root.Position, transitComp.map);
		}
		public bool HasPilotRCSAndFuel(float fuelPercentNeeded, bool atmospheric)
		{
			if (!HasMannedBridge() || !HasRCS() || FuelNeeded(atmospheric) < MassActual * fuelPercentNeeded || VGECompat.InAnomaly(Map))
				return false;
			return true;
		}
		public string MoveFailReason(float fuelPercentNeeded, bool atmospheric = false)
		{
			if (!HasMannedBridge())
			{
				return TranslatorFormattedStringExtensions.Translate("SoS.MoveFailPilot");
			}
			float fuelNeeded = MassActual;
			if (!HasRCS())
			{
				return TranslatorFormattedStringExtensions.Translate("SoS.MoveFailRCS");
			}
			fuelNeeded *= fuelPercentNeeded;
			if (FuelNeeded(atmospheric) < fuelNeeded)
			{
				return TranslatorFormattedStringExtensions.Translate("SoS.MoveFailFuel", fuelNeeded);
			}
			if (VGECompat.InAnomaly(Map))
			{
				return "VGE_CannotLaunchGravAnomaly".Translate().CapitalizeFirst();
			}
			return "";
		}
		public bool HasMannedBridge()
		{
			bool hasPilot = false;
			foreach (Building_ShipBridge bridge in Bridges) //first bridge with pilot/AI
			{
				if (!hasPilot && bridge.powerComp.PowerOn)
				{
					if (bridge.mannableComp == null || (bridge.mannableComp != null && bridge.mannableComp.MannedNow))
					{
						hasPilot = true;
						return true;
					}
				}
			}
			return false;
		}
		public bool HasRCS(float fuelNeeded = 0)
		{
			if (Engines.Any(e => e.Props.reactionless))
				return true;
			if (MassActual <= 2000 && Engines.Any(e => e.CanFire()))
				return true;
			return RCSs.Count > 0;
		}
		public float FuelNeeded(bool atmospheric)
		{
			return FuelStored(Engines.Where(e => !e.Props.energy && (!atmospheric || e.Props.takeOff) && CanUse(e)));
		}
		//thrusters know if they are blocked or broken down. They never work without a grav engine, but captured ships have none and can be brought home
		private bool CanUse(CompEngineTrail engine)
		{
			CompGravshipThruster thruster = engine.parent.TryGetComp<CompGravshipThruster>();
			if (thruster == null)
				return false;
			return GravEngines.Count > 0 ? thruster.CanBeActive : !thruster.Blocked && engine.CanFire();
		}
		//the tanks that refill these engines. The pipes can also lead to tanks on the ground or on a docked ship, these do not fly with the engines
		private static List<CompResourceStorage> TanksOf(IEnumerable<CompEngineTrail> engines)
		{
			return engines.Where(e => e.FuelNet != null).Select(e => (e.ship, net: e.FuelNet)).Distinct()
				.SelectMany(p => p.net.storages.Where(t => p.ship.Area.Contains(t.parent.Position))).ToList();
		}
		//fuel in the engines and in their tanks
		public static float FuelStored(IEnumerable<CompEngineTrail> engines)
		{
			return engines.Sum(e => e.TankFuel) + TanksOf(engines).Sum(t => t.AmountStored);
		}
		//take fuel from the engines and their tanks, from each in proportion to what it has
		public static void ConsumeFuel(IEnumerable<CompEngineTrail> engines, float amount)
		{
			List<CompEngineTrail> usedEngines = engines.ToList();
			float fuel = FuelStored(usedEngines);
			if (fuel <= 0f || amount <= 0f)
				return;
			float part = Mathf.Min(1f, amount / fuel);
			foreach (CompEngineTrail engine in usedEngines)
			{
				engine.UseTank(part);
			}
			foreach (CompResourceStorage tank in TanksOf(usedEngines))
			{
				tank.DrawResource(part * tank.AmountStored);
			}
		}
		public void CreateShipSketch(Map targetMap, byte rotb = 0, float fuelPaidByTarget = 0)
		{
			IntVec3 lowestCorner = LowestCorner(rotb, Map);
			Sketch sketch = new Sketch();
			Sketch sketchConflict = new Sketch();
			Sketch sketchExtender = new Sketch();
			IntVec3 rot = IntVec3.Zero;
			HashSet<IntVec3> areaAdj = new HashSet<IntVec3>();
			HashSet<IntVec3> areaAdjConflict = new HashSet<IntVec3>();
			HashSet<IntVec3> areaAdjExtender = new HashSet<IntVec3>();
			foreach (IntVec3 pos in Area) //adjust area
			{
				if (rotb == 1)
				{
					rot.x = targetMap.Size.x - pos.z;
					rot.z = pos.x;
					areaAdj.Add(rot - lowestCorner);
				}
				else if (rotb == 2)
				{
					rot.x = targetMap.Size.x - pos.x;
					rot.z = targetMap.Size.z - pos.z;
					areaAdj.Add(rot - lowestCorner);
				}
				else
					areaAdj.Add(pos - lowestCorner);
			}
			foreach (Building b in Buildings.OfType<Building_ShipAirlock>().Where(a => a.Outerdoor()))
			{
				IntVec3 pos = b.Position;
				if (rotb == 1)
				{
					rot.x = targetMap.Size.x - pos.z;
					rot.z = pos.x;
					areaAdjExtender.Add(rot - lowestCorner);
				}
				else if (rotb == 2)
				{
					rot.x = targetMap.Size.x - pos.x;
					rot.z = targetMap.Size.z - pos.z;
					areaAdjExtender.Add(rot - lowestCorner);
				}
				else
					areaAdjExtender.Add(pos - lowestCorner);
			}
			if (Faction != Faction.OfPlayer)
			{
				foreach (IntVec3 pos in areaAdj)
				{
					foreach (IntVec3 vec in GenAdj.CellsAdjacentCardinal(pos, Rot4.North, IntVec2.One).Where(v => !areaAdj.Contains(v)))
					{
						areaAdjConflict.Add(vec);
					}
				}
				foreach (IntVec3 pos in areaAdjConflict)
				{
					sketchConflict.AddThing(ResourceBank.ThingDefOf.Ship_FakeBeam, pos, Rot4.North);
					areaAdj.Remove(pos);
				}
			}
			foreach (IntVec3 pos in areaAdjExtender)
			{
				sketchExtender.AddThing(ResourceBank.ThingDefOf.Ship_FakeBeam, pos, Rot4.North);
				areaAdj.Remove(pos);
			}
			foreach (IntVec3 pos in areaAdj)
			{
				sketch.AddThing(ResourceBank.ThingDefOf.Ship_FakeBeam, pos, Rot4.North);
			}
			MinifiedThingShipMove fakeMover = (MinifiedThingShipMove)new ShipMoveBlueprint(sketch, sketchConflict, sketchExtender).TryMakeMinified();
			if (IsWreck)
			{
				fakeMover.shipRoot = Buildings.FirstOrDefault();
				fakeMover.wreck = this;
			}
			else
				fakeMover.shipRoot = Core;
			fakeMover.shipRotNum = rotb;
			fakeMover.bottomLeftPos = lowestCorner;
			ShipInteriorMod2.shipOriginMap = Map;
			fakeMover.targetMap = targetMap;
			fakeMover.fuelPaidByTarget = fuelPaidByTarget;
			fakeMover.Position = targetMap.Center;
			fakeMover.SpawnSetup(targetMap, false);
			List<object> selected = new List<object>();
			foreach (object ob in Find.Selector.SelectedObjects)
				selected.Add(ob);

			foreach (object ob in selected)
				Find.Selector.Deselect(ob);

			Current.Game.CurrentMap = targetMap;
			Find.Selector.Select(fakeMover);
			InstallationDesignatorDatabase.DesignatorFor(ResourceBank.ThingDefOf.ShipMoveBlueprint).ProcessInput(null);
		}
		public IntVec3 LowestCorner(byte rotb, Map map)
		{
			IntVec3 lowestCorner = new IntVec3(int.MaxValue, 0, int.MaxValue);
			foreach (IntVec3 v in Area)
			{
				if (v.x < lowestCorner.x)
					lowestCorner.x = v.x;
				if (v.z < lowestCorner.z)
					lowestCorner.z = v.z;
			}
			if (rotb == 1)
			{
				int temp = lowestCorner.x;
				lowestCorner.x = map.Size.z - lowestCorner.z;
				lowestCorner.z = temp;
			}
			else if (rotb == 2)
			{
				lowestCorner.x = map.Size.x - lowestCorner.x;
				lowestCorner.z = map.Size.z - lowestCorner.z;
			}
			return lowestCorner;
		}
		public IntVec3 MaximumCorner()
		{
			IntVec3 maxCorner = IntVec3.Zero;
			foreach (IntVec3 v in Area)
			{
				if (v.x > maxCorner.x)
					maxCorner.x = v.x;
				if (v.z > maxCorner.z)
					maxCorner.z = v.z;
			}
			return maxCorner;
		}
		public IntVec3 Size(out IntVec3 min)
		{
			min = new IntVec3(int.MaxValue, 0, int.MaxValue);
			IntVec3 max = IntVec3.Zero;
			foreach (IntVec3 v in Area)
			{
				if (v.x < min.x)
					min.x = v.x;
				else if (v.x > max.x)
					max.x = v.x;
				if (v.z < min.z)
					min.z = v.z;
				else if (v.z > max.z)
					max.z = v.z;
			}
			IntVec3 size = new IntVec3(max.x - min.x, 0, max.z - min.z);
			Log.Message("Ship size: " + size);
			return size;
		}

		public IntVec3 Center()
		{
			return MaximumCorner() - Size(out var minCorner) / 2;
		}

		public IntVec3 CenterShipOnMap(Map target = null) //returns the shift from the current place
		{
			IntVec3 min;
			IntVec3 size = Size(out min);
			IntVec3 mapSize = (target ?? Map).Size;
			IntVec3 adj = new IntVec3(mapSize.x / 2, 0, mapSize.z / 2) - new IntVec3(size.x / 2, 0, size.z / 2);
			//Log.Message("Ship adj: " + adj);
			//Log.Message("Ship pos: " + min);
			//Log.Message("Ship center: " + (adj - min));
			return adj - min + new IntVec3(-1, 0, 0);
		}
		public IEnumerable<Building> OuterNonShipWalls()
		{
			foreach (Building b in Buildings.Where(b => !Parts.Contains(b) && b.def.passability == Traversability.Impassable && (b.def.Size.x == 1 || b.def.Size.z == 1)))
			{
				bool air = false;
				bool vac = false;
				foreach (IntVec3 v in GenAdj.CellsAdjacentCardinal(b.Position, Rot4.North, IntVec2.One))
				{
					Room room = v.GetRoom(Map);
					if (room == null)
						continue;
					if (room.TouchesMapEdge)
						vac = true;
					else if (room.ProperRoom && room.OpenRoofCount == 0)
						air = true;

					if (air && vac)
					{
						yield return b;
						break;
					}
				}
			}
		}
		public HashSet<IntVec3> OuterCells()
		{
			HashSet<IntVec3> cells = new HashSet<IntVec3>();
			foreach (IntVec3 vec in Area)
			{
				foreach (IntVec3 v in GenAdj.CellsAdjacentCardinal(vec, Rot4.North, IntVec2.One).Where(v => !Area.Contains(v)))
				{
					Room room = v.GetRoom(Map);
					if (room != null && room.TouchesMapEdge)
						cells.Add(vec);
				}
			}
			return cells;
		}
		public HashSet<IntVec3> BorderCells()
		{
			HashSet<IntVec3> cells = new HashSet<IntVec3>();
			foreach (IntVec3 vec in Area)
			{
				foreach (IntVec3 v in GenAdj.CellsAdjacentCardinal(vec, Rot4.North, IntVec2.One).Where(v => !Area.Contains(v)))
				{
					Room room = v.GetRoom(Map);
					if (room != null && room.TouchesMapEdge)
						cells.Add(v);
				}
			}
			return cells;
		}

		public void FoamFill()
		{
			//td needs to start from an attached part and fill outward
			foreach (var b in BuildingsDestroyed.Where(d => d.Item1 == null || (d.Item1.building.shipPart && d.Item1.Size.x == 1 && d.Item1.Size.z == 1)))
			{
				var props = b.Item1?.GetCompProperties<CompProps_ShipCachePart>();
				bool plating = props == null || props.Plating;
				bool hull = props != null && props.Hull;
				if ((plating && ShipFloor.At(Map, b.Item2)) || (plating && b.Item2.GetThingList(Map).Any(t => t.TryGetComp<CompShipCachePart>()?.Props.Plating ?? false))
					|| (hull && b.Item2.GetThingList(Map).Any(t => t.TryGetComp<CompShipCachePart>()?.Props.Hull ?? false)))
				{
					continue;
				}
				foreach (CompHullFoamDistributor dist in FoamDistributors.Where(d => d.fuelComp.Fuel > 0 && d.powerComp.PowerOn))
				{
					dist.fuelComp.ConsumeFuel(1);
					Thing replacer;
					if (hull)
						replacer = ThingMaker.MakeThing(ResourceBank.ThingDefOf.HullFoamWall);
					else
						replacer = ThingMaker.MakeThing(ResourceBank.ThingDefOf.ShipHullfoamTile);

					replacer.SetFaction(Faction);
					GenPlace.TryPlaceThing(replacer, b.Item2, Map, ThingPlaceMode.Direct);
					break;
				}
			}
		}

		public float WeBeCrashing = 0;
		public void CrashShip()
		{
			int explosionCount = 0;
			int damgedPawnCount = 0;
			foreach (IntVec3 c in OuterCells())
			{
				if (Rand.Chance(WeBeCrashing / 2))
				{
					GenExplosion.DoExplosion(c, Map, Rand.Range(3.9f, 7.9f), DamageDefOf.Bomb, null, 500);
					++explosionCount;
				}
			}
			foreach (IntVec3 c in Area)
			{
				if (Rand.Chance(WeBeCrashing / 4))
				{
					GenExplosion.DoExplosion(c, Map, Rand.Range(1.9f, 4.9f), DamageDefOf.Bomb, null, 50);
					++explosionCount;
				}
			}
			//pawns
			foreach (Pawn p in PawnsOnShip())
			{
				int chance = Rand.RangeInclusive(1, 3);
				if (Rand.Chance(WeBeCrashing) && chance == 1)
				{
					HealthUtility.DamageLegsUntilIncapableOfMoving(p);
					++damgedPawnCount;
				}
				else if (Rand.Chance(WeBeCrashing) && chance == 2)
				{
					HealthUtility.DamageUntilDowned(p);
					++damgedPawnCount;
				}
			}
			Log.Message($"Ship crash happened, explosions: {explosionCount}, damaged pawns: {damgedPawnCount}");
			WeBeCrashing = 0;
		}
		public bool FellToGround = false; //landed without a working engine, the damage comes on the next tick when the ship is in place
		//breaks the hull in a few places, about a tenth of the ship. CrashShip is for wrecks and leaves almost nothing
		private void FallDamage()
		{
			FellToGround = false;
			foreach (IntVec3 c in OuterCells())
			{
				if (Rand.Chance(0.1f))
					GenExplosion.DoExplosion(c, Map, Rand.Range(1.9f, 3.9f), DamageDefOf.Bomb, null, 100);
			}
		}
		//AI
		public void PurgeCheck()
		{
			if (!HeatPurges.Any(purge => purge.purging)) //heatpurge - only toggle when not purging
			{
				var myNet = Core.heatComp.myNet;
				if (HeatPurges.Any(purge => purge.fuelComp.FuelPercentOfMax > 0.2f) && Core != null && myNet != null && myNet.RatioInNetwork > 0.7f) //start purge
				{
					foreach (CompShipHeatPurge purge in HeatPurges)
					{
						purge.StartPurge();
					}
				}
				else
				{
					if (Shields.Any(shield => shield.shutDown)) //repower shields
					{
						foreach (var shield in Shields)
						{
							if (shield.flickComp == null)
								continue;
							shield.flickComp.SwitchIsOn = true;
						}
					}
					if (myNet != null && myNet.RatioInNetwork > 0.85f && !myNet.venting)
						myNet.StartVent();
				}
			}
		}
		public List<Pawn> PawnsOnShip(Faction fac = null)
		{
			if (fac == null)
			{
				return map.mapPawns.AllPawns.Where(p => Area.Contains(p.Position)).ToList();
			}
			return map.mapPawns.AllPawns.Where(p => p.Faction == fac && Area.Contains(p.Position)).ToList();
		}
		public List<Pawn> ShuttlesOnShip(Faction fac = null)
		{
			if (fac == null)
			{
				return map.mapPawns.AllPawns.Where(p => Area.Contains(p.Position) && p is VehiclePawn).ToList();
			}
			return map.mapPawns.AllPawns.Where(p => p.Faction == fac && Area.Contains(p.Position) && p is VehiclePawn).ToList();
		}
		//cache
		public bool PathDirty = true; //unused //td
		public int LastSafePath = -1; //in combat the lowest path -1 that sufered damage
		public List<HashSet<IntVec3>> DetachedShipAreas = new List<HashSet<IntVec3>>();
		public void RebuildCache(Building origin, int mergeToIndex, HashSet<IntVec3> exclude = null) //full rebuild, on load, merge
		{
			if (origin == null || origin.Destroyed)
			{
				Log.Error(map + " SOS2 ship recache: tried merging to null or destroyed origin");
				return;
			}
			RebuildCache(origin.Map, origin.OccupiedRect(), origin as Building_ShipBridge, mergeToIndex, exclude);
		}
		public void RebuildCache(Map onMap, IEnumerable<IntVec3> origin, Building_ShipBridge core, int mergeToIndex, HashSet<IntVec3> exclude = null) //can be nothing but floor
		{
			Map = onMap;
			Index = mergeToIndex;
			rebuildingCache = true;
			int path = -1;
			if (core != null)
			{
				Core = core;
				name = core.ShipName;
				Core.ShipIndex = Index;
				path = 0;
			}

			HashSet<IntVec3> cellsTodo = new HashSet<IntVec3>();
			HashSet<IntVec3> cellsDone = new HashSet<IntVec3>();
			if (exclude != null)
				cellsDone.AddRange(exclude);
			cellsTodo.AddRange(origin);

			//find cells cardinal to all prev.pos, exclude prev.pos, if found part, set corePath to i, shipIndex to core.shipIndex, set corePath
			while (cellsTodo.Count > 0)
			{
				List<IntVec3> current = cellsTodo.ToList();
				foreach (IntVec3 vec in current) //do all of the current corePath
				{
					mapComp.MapShipCells[vec] = new Tuple<int, int>(Index, path); //add new vec, index, corepath
					EnsureSubstructure(vec);
					foreach (Thing t in vec.GetThingList(Map))
					{
						if (t is Building b)
						{
							AddToCache(b);
						}
					}
					AddFloor(vec);
					cellsTodo.Remove(vec);
					cellsDone.Add(vec);
				}
				foreach (IntVec3 vec in current) //find next set cardinal to all cellsDone, exclude cellsDone
				{
					cellsTodo.AddRange(GenAdj.CellsAdjacentCardinal(vec, Rot4.North, IntVec2.One).Where(v => !cellsDone.Contains(v) && mapComp.MapShipCells.ContainsKey(v)));
				}
				if (path > -1)
					path++;
				//Log.Message("parts at i: "+ current.Count + "/" + i);
			}
			LastSafePath = path;
			PathDirty = false;
			rebuildingCache = false;
			RelinkFacilities();
			if (path == -1 && !IsWreck) //started from another part, the bridge was found later
				RebuildCorePath();
			Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Rebuilt cache, Parts: " + Parts.Count + " Buildings: " + Buildings.Count + " Bridges: " + Bridges.Count + " Area: " + Area.Count + " Core: " + Core + " Name: " + Name + " path max: " + LastSafePath);
		}

		//the ship needs substructure to be moved as a gravship, saves from before that have other floors
		private void EnsureSubstructure(IntVec3 vec)
		{
			if (mapComp.MapExtenderCells.Contains(vec)) //a docking tube does not move with the ship
				return;
			TerrainGrid grid = Map.terrainGrid;
			int index = Map.cellIndices.CellToIndex(vec);
			TerrainDef foundation = grid.foundationGrid[index];
			bool oldFloor = grid.topGrid[index] == ResourceBank.TerrainDefOf.FakeFloorInsideShip;
			if (foundation == ResourceBank.TerrainDefOf.FakeFloorInsideShip)
			{
				grid.foundationGrid[index] = null;
				foundation = null;
				oldFloor = true;
			}
			if (foundation != null)
				return;
			TerrainDef floor = grid.TerrainAt(index);
			if (oldFloor || floor == ResourceBank.TerrainDefOf.FakeFloorInsideShipMech || floor == ResourceBank.TerrainDefOf.FakeFloorInsideShipArchotech ||
				floor == ResourceBank.TerrainDefOf.FakeFloorInsideShipFoam || floor == ResourceBank.TerrainDefOf.ShipWreckageTerrain ||
				vec.GetThingList(Map).Any(t => t.def.building != null && t.def.building.shipPart && (t.TryGetComp<CompShipCachePart>()?.Props.AnyPart ?? false))) //a player floor hides the old one
			{
				grid.foundationGrid[index] = TerrainDefOf.Substructure; //directly, there can be a floor on top
				if (grid.topGrid[index] == ResourceBank.TerrainDefOf.FakeFloorInsideShip && grid.underGrid[index] != null)
					grid.RemoveTopLayer(vec, false);
				Map.substructureGrid?.MarkDirty();
				Map.mapDrawer.MapMeshDirty(vec, MapMeshFlagDefOf.Terrain);
			}
		}

		//many parts are added: the core path is made and facilities (they depend on the connected substructure) are linked once at the end
		public bool rebuildingCache = false;
		public void RelinkFacilities()
		{
			if (!rebuildingCache)
				ShipInteriorMod2.RelinkAllFacilities(this);
		}

		const int platingWeightMultiplier = 1;
		private int GetWeight(Building b)
		{
			if (b.IsClearableFreeBuilding || b.def.altitudeLayer == AltitudeLayer.Conduits)
			{
				return 0;
			}
			const int normalWeightMultiplier = 3;
			const int attachmentWeightMultiplier = 1;
			int weightMultiplier = normalWeightMultiplier;
			if (b.def.building.isAttachment)
			{
				weightMultiplier = attachmentWeightMultiplier;
			}
			return b.def.Size.x * b.def.Size.z * weightMultiplier;
		}
		// TODO: This is quite low and subject to be increased. Effective CR of singe amplifier is about 25,
		// because it increases 100 CR spinal weapon base damage by 1/4.
		const int amplifierThreat = 10;
		private static ThingComp OxygenPusher(Building b)
		{
			return (ThingComp)b.GetComp<CompOxygenPusher>() ?? b.GetComp<VanillaGravshipExpanded.CompResourceTrader_OxygenPusher>();
		}
		//a part without floor connects cells for the grav engine
		private void PartChanged(Building b)
		{
			if (b.OccupiedRect().Any(c => c.InBounds(Map) && !AddPartsWithoutFloor.HasFloor(c, Map)))
				mapComp.floorVersion++;
		}
		public void AddToCache(Building b)
		{
			if (Buildings.Add(b))
			{
				BuildingCount++;
				if (b.def.rotatable == false && b.def.size.x != b.def.size.z)
				{
					BuildingsNonRot.Add(b);
				}
				var part = b.TryGetComp<CompShipCachePart>();
				if (part != null)
				{
					if (b.def.building.shipPart)
					{
						Parts.Add(b);
						foreach (IntVec3 v in GenAdj.CellsOccupiedBy(b))
						{
							Area.Add(v);
							AreaDestroyed.Remove(v);
						}
						PartChanged(b);
						if (part.Props.isPlating)
						{
							Mass += platingWeightMultiplier;
							RelinkFacilities();
							return;
						}
						if (b.TryGetComp<CompEngineTrail>(out var engineTrail))
						{
							engineTrail.ship = this;
							ThrustRaw += engineTrail.PreciseThrust;
							EngineMass += engineTrail.Mass;
							Engines.Add(engineTrail);
						}
						if (b.TryGetComp<CompRCSThruster>() != null)
							RCSs.Add(b.GetComp<CompRCSThruster>());
					}
					else
					{
						if (b.TryGetComp<CompCryptoLaunchable>() != null)
							Pods.Add(b.GetComp<CompCryptoLaunchable>());
						if (b.TryGetComp<CompShipBay>() != null)
							Bays.Add(b.GetComp<CompShipBay>());
						if (b is Building_ShipBridge bridge && bridge.terminate == false)
						{
							Bridges.Add(bridge);
							if (bridge.mannableComp == null)
								AICores.Add(bridge);
							if (IsWreck) //bridge placed on wreck, repath
							{
								Core = bridge;
								if (name == null)
									name = bridge.ShipName;
								if (!rebuildingCache) //else there are cells left to add, it is done after them
									RebuildCorePath();
							}
							bridge.ShipIndex = Index;
							bridge.ShipName = Name;
						}
						if (b is Building_ShipSensor sensor)
							Sensors.Add(sensor);
						if (b.TryGetComp<CompHullFoamDistributor>() != null)
							FoamDistributors.Add(b.GetComp<CompHullFoamDistributor>());
					}
				}
				if (OxygenPusher(b) is ThingComp lifeSupport)
					LifeSupports.Add(lifeSupport);
				var heatComp = b.TryGetComp<CompShipHeat>();
				if (heatComp != null)
				{
					ThreatRaw += heatComp.Props.threat;
					Building_ShipTurret turret = null;
					if (b is Building_ShipTurret)
					{
						turret = b as Building_ShipTurret;
					}
					else if (ModIntegration.IsCEEnabled() && ShipHeatNet.IsCompatibleCETurret(b))
					{
						turret = ShipHeatNet.CESafeCastToTurret(b);
					}
					if (turret != null)
					{
						Turrets.Add(turret);
						if (turret.spinalComp != null)
							turret.SpinalRecalc();

						int threat = heatComp.Props.threat;
						if (heatComp.Props.maxRange > 150) //long
						{
							ThreatPerSegment[0] += threat / 6f;
							ThreatPerSegment[1] += threat / 4f;
							ThreatPerSegment[2] += threat / 2f;
							ThreatPerSegment[3] += threat;
						}
						else if (heatComp.Props.maxRange > 100) //med
						{
							ThreatPerSegment[0] += threat / 4f;
							ThreatPerSegment[1] += threat / 2f;
							ThreatPerSegment[2] += threat;
						}
						else if (heatComp.Props.maxRange > 50) //short
						{
							ThreatPerSegment[0] += threat / 2f;
							ThreatPerSegment[1] += threat;
						}
						else //cqc
							ThreatPerSegment[0] += threat;
					}
					else if (heatComp is CompShipHeatPurge purge)
					{
						HeatPurges.Add(purge);
					}
					else if (heatComp is CompShipHeatShield shield)
						Shields.Add(shield);
				}
				else if (b.def == ResourceBank.ThingDefOf.ShipSpinalAmplifier)
					ThreatRaw += amplifierThreat;
				// Exclude sleeping spots etc
				Mass += GetWeight(b);
				if (b is Building_GravEngine gravEngine)
				{
					GravEngines.Add(gravEngine);
					RelinkFacilities();
				}
				if (b.def == ResourceBank.ThingDefOf.FuelOptimizer)
				{
					fuelOptimizerCount++;
				}
			}
		}
		public void RemoveFromCache(Building b, DestroyMode mode)
		{
			if (Buildings.Remove(b))
			{
				BuildingCount--;
				if (mapComp.ShipMapState == ShipMapState.inCombat && !IsWreck && b.def.blueprintDef != null && (mode == DestroyMode.KillFinalize || mode == DestroyMode.KillFinalizeLeavingsOnly))
				{
					BuildingsDestroyed.Add(new Tuple<ThingDef, IntVec3, Rot4>(b.def, b.Position, b.Rotation));
				}
				if (BuildingsNonRot.Contains(b))
				{
					BuildingsNonRot.Remove(b);
				}
				var part = b.TryGetComp<CompShipCachePart>();
				if (part != null)
				{
					if (b.def.building.shipPart)
					{
						Parts.Remove(b);
						PartChanged(b);
						if (part.Props.isPlating)
						{
							Mass -= platingWeightMultiplier;
							RelinkFacilities();
							return;
						}
						if (b.TryGetComp<CompEngineTrail>(out var engineTrail))
						{
							ThrustRaw -= engineTrail.PreciseThrust;
							EngineMass -= engineTrail.Mass;
							Engines.Remove(engineTrail);
						}
						if (b.TryGetComp<CompRCSThruster>() != null)
							RCSs.Remove(b.GetComp<CompRCSThruster>());
					}
					else
					{
						if (b.TryGetComp<CompCryptoLaunchable>() != null)
							Pods.Remove(b.GetComp<CompCryptoLaunchable>());
						if (b.TryGetComp<CompShipBay>() != null)
							Bays.Remove(b.GetComp<CompShipBay>());
						if (b is Building_ShipBridge bridge)
						{
							Bridges.Remove(bridge);
							if (bridge.mannableComp == null)
								AICores.Remove(bridge);
							if (bridge == Core)
								ReplaceCore();
							//bridge.ShipIndex = -1;
							//bridge.ShipName = "destroyed ship";
						}
						if (b is Building_ShipSensor sensor)
							Sensors.Remove(sensor);
						if (b.TryGetComp<CompHullFoamDistributor>() != null)
							FoamDistributors.Remove(b.GetComp<CompHullFoamDistributor>());
					}
				}
				if (OxygenPusher(b) is ThingComp lifeSupport)
					LifeSupports.Remove(lifeSupport);
				var heatComp = b.TryGetComp<CompShipHeat>();
				if (heatComp != null)
				{
					ThreatRaw -= heatComp.Props.threat;
					if (b is Building_ShipTurret turret)
					{
						Turrets.Remove(turret);
						int threat = heatComp.Props.threat;
						if (heatComp.Props.maxRange > 150) //long
						{
							ThreatPerSegment[0] -= threat / 6f;
							ThreatPerSegment[1] -= threat / 4f;
							ThreatPerSegment[2] -= threat / 2f;
							ThreatPerSegment[3] -= threat;
						}
						else if (heatComp.Props.maxRange > 100) //med
						{
							ThreatPerSegment[0] -= threat / 4f;
							ThreatPerSegment[1] -= threat / 2f;
							ThreatPerSegment[2] -= threat;
						}
						else if (heatComp.Props.maxRange > 50) //short
						{
							ThreatPerSegment[0] -= threat / 2f;
							ThreatPerSegment[1] -= threat;
						}
						else //cqc
							ThreatPerSegment[0] -= threat;
					}
					else if (heatComp is CompShipHeatPurge purge)
					{
						HeatPurges.Remove(purge);
					}
					else if (heatComp is CompShipHeatShield shield)
						Shields.Remove(shield);
				}
				else if (b.def == ResourceBank.ThingDefOf.ShipSpinalAmplifier)
					ThreatRaw -= amplifierThreat;
				Mass -= GetWeight(b);
				if (b is Building_GravEngine gravEngine)
				{
					Name = Name; //stays without the engine
					GravEngines.Remove(gravEngine);
					if (gravEngine.Map == Map) //not when the ship left without it
						gravEngine.AffectedByFacilities.UnlinkAll(); //parts keep the first engine they find, they are free for another one now
					RelinkFacilities();
				}
				if (b.def == ResourceBank.ThingDefOf.FuelOptimizer)
				{
					fuelOptimizerCount--;
				}
			}
		}
		public bool ReplaceCore() //before despawn try find replacer for core
		{
			List<Building_ShipBridge> bridges = Bridges.Where(b => b != Core && !b.Destroyed).ToList();
			if (bridges.Any())
			{
				//core died but replacer exists
				Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " ReplaceCore: Replaced primary bridge.");

				Core = BestCoreReplacer(bridges);
				ResetCorePath();
				RebuildCorePath();
				MaxInvalidCorePath();
				return true;
			}

			Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " ReplaceCore: Has 0 cores remaining.");
			Core = null;
			ResetCorePath();
			return false;
		}
		private Building_ShipBridge BestCoreReplacer(List<Building_ShipBridge> bridges)
		{
			//non core, non destroyed bridge closeset to engines
			if (Engines.NullOrEmpty() || bridges.Count() == 1)
				return bridges.First();
			IntVec3 closest = Map.Size;
			Building_ShipBridge best = null;
			foreach (Building_ShipBridge b in bridges)
			{
				if (closest.LengthManhattan > (b.Position - Engines.First().parent.Position).LengthManhattan)
					best = b;
			}
			return best;
		}
		public void ResetCorePath()
		{
			LastSafePath = -1;
			foreach (IntVec3 vec in Area)
			{
				mapComp.MapShipCells[vec] = new Tuple<int, int>(Index, -1);
			}
		}
		public void MaxInvalidCorePath()
		{
			foreach (IntVec3 vec in Area)
			{
				if (mapComp.MapShipCells[vec].Item2 == -1)
					mapComp.MapShipCells[vec] = new Tuple<int, int>(Index, int.MaxValue);
			}
		}
		public void RebuildCorePath() //run before combat if PathDirty and in combat after bridge replaced
		{
			var cellsTodo = new HashSet<IntVec3>();
			var cellsDone = new HashSet<IntVec3>();
			cellsTodo.AddRange(Core.OccupiedRect());
			int mergeToIndex = Index; //not from the cell of the bridge, in a merge that can still have the index of the old ship

			//find parts cardinal to all prev.pos, exclude prev.pos
			int path = 0;
			while (cellsTodo.Count > 0)
			{
				List<IntVec3> current = cellsTodo.ToList();
				foreach (IntVec3 vec in current) //do all of the current corePath
				{
					if (Area.Contains(vec)) //the floor under the core can be shot away
						mapComp.MapShipCells[vec] = new Tuple<int, int>(mergeToIndex, path);
					cellsTodo.Remove(vec);
					cellsDone.Add(vec);
				}
				foreach (IntVec3 vec in current) //find next set cardinal to all cellsDone, exclude cellsDone
				{
					cellsTodo.AddRange(GenAdj.CellsAdjacentCardinal(vec, Rot4.North, IntVec2.One).Where(v => !cellsDone.Contains(v) && Area.Contains(v)));
				}
				path++;
			}
			LastSafePath = path;
			PathDirty = false;
			Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Rebuilt corePath at " + Core.Position + " path max: " + LastSafePath);
		}
		//detach
		public void Tick()
		{
			foreach (HashSet<IntVec3> area in DetachedShipAreas)
			{
				FloatAndDestroy(area);
			}
			DetachedShipAreas.Clear();
			if (ForceRePower > 0)
			{
				ForceRePowerOnTick();
				if (WeBeCrashing > 0) //bad juju
				{
					CrashShip();
				}
			}
			else if (FellToGround)
				FallDamage();
			//if wreck, move to grave
			else if (IsWreck && mapComp.ShipMapState == ShipMapState.inCombat && mapComp.MapEnginePower != 0)
			{
				mapComp.ShipsToMove.Add(Index);
			}
			if (GravEngines.Count > 0)
				RemoveTempGravEngine();
		}
		//ships without a grav engine get a temporary one to be moved as a gravship, it is gone once the ship is placed
		private void RemoveTempGravEngine()
		{
			if (ShipInteriorMod2.MoveShipFlag || WorldComponent_GravshipController.CutsceneInProgress)
				return;
			Building_GravEngine tempEngine = GravEngines.FirstOrDefault(e => e.def == ResourceBank.ThingDefOf.TempGravEngine);
			if (tempEngine != null)
			{
				tempEngine.DeSpawn();
				GravEngines.Remove(tempEngine);
			}
		}
		public void SlowTick()
		{
			//fill lowest path vec/sec/foamdist
			if (!IsWreck && (BuildingsToFoam.Any() && FoamDistributors.Any()))
			{
				foreach (CompHullFoamDistributor dist in FoamDistributors.Where(d => d.fuelComp.Fuel > 0 && d.powerComp.PowerOn))
				{
					// Re-check that still have something to patch after previous iteration
					if (BuildingsToFoam.Any())
					{
						Tuple<bool, IntVec3, int> toReplace = BuildingsToFoam.OrderBy(t => t.Item3).First();

						Thing replacer = ThingMaker.MakeThing(toReplace.Item1 ? ResourceBank.ThingDefOf.HullFoamWall : ResourceBank.ThingDefOf.ShipHullfoamTile);

						replacer.SetFaction(Faction);
						if (GenPlace.TryPlaceThing(replacer, toReplace.Item2, map, ThingPlaceMode.Direct))
						{
							BuildingsToFoam.Remove(toReplace);
							dist.fuelComp.ConsumeFuel(1);
						}
					}
				}
			}
		}
		public void CheckForDetach(List<IntVec3> areaDestroyed)
		{
			if (areaDestroyed.Count == 1) //simple solutions for 1x1 detach:
			{
				//0 cells attached to areaDestroyed: remove this ship from cache on mapcomp
				//1: no detach
				List<IntVec3> adjCells = GenAdj.CellsAdjacentCardinal(areaDestroyed.First(), Rot4.North, IntVec2.One).Where(v => Area.Contains(v)).ToList();
				if (adjCells.Count < 2)
					return;
			}
			//now it gets complicated and slower
			//start cells can be any amount and arrangement
			//find cells around
			//for each try to path back to 0 or LastSafePath - 1, if not possible detach each set separately

			//int pathTo = int.MaxValue; //lowest path in startCells
			//IntVec3 first = IntVec3.Invalid; //path to this cell
			HashSet<IntVec3> startCells = new HashSet<IntVec3>(); //cells areaDestroyed
			foreach (IntVec3 vec in areaDestroyed) //find first still attached cell around detach area
			{
				foreach (IntVec3 v in GenAdj.CellsAdjacentCardinal(vec, Rot4.North, IntVec2.One).Where(v => !areaDestroyed.Contains(v) && Area.Contains(v)))// && mapComp.MapShipCells[v].Item2 != 0))
				{
					startCells.Add(v);
					/*int vecPath = mapComp.MapShipCells[v].Item2;
					if (vecPath < pathTo)
					{
						pathTo = vecPath;
						first = v;
					}*/
				}
			}
			if (ModSettings_SoS.debugMode)
			{
				string str2 = "SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " CheckForDetach: Pathing to path: " + (LastSafePath - 1) + " with " + startCells.Count + " cells: ";
				foreach (IntVec3 vec in startCells)
					str2 += vec;
				Log.Warning(str2);
				str2 = "";
			}

			HashSet<IntVec3> cellsDone = new HashSet<IntVec3>(); //cells that were checked
			foreach (IntVec3 setStartCell in startCells)
			{
				if (!mapComp.MapShipCells.ContainsKey(setStartCell)) //cell might have been removed already
					continue;

				if (mapComp.MapShipCells[setStartCell].Item2 < LastSafePath) //cell is safe if below LastSafePath
				{
					cellsDone.Add(setStartCell);
					continue;
				}
				if (cellsDone.Contains(setStartCell)) //skip already checked cells
				{
					continue;
				}
				bool detach = true;
				HashSet<IntVec3> cellsDoneInSet = new HashSet<IntVec3>(); //if detach these form new ship else add to attached
				List<IntVec3> cellsToCheckInSet = new List<IntVec3> { setStartCell };
				while (cellsToCheckInSet.Any())
				{
					IntVec3 current = cellsToCheckInSet.First();
					cellsToCheckInSet.Remove(current);
					if (cellsDoneInSet.Add(current)) //extend search range
					{
						foreach (IntVec3 v in GenAdj.CellsAdjacentCardinal(current, Rot4.North, IntVec2.One).Where(v => Area.Contains(v) && !areaDestroyed.Contains(v))) //skip non ship, destroyed tiles
						{
							//if part with lower corePath found or next to an already attached and checked this set is attached
							if (cellsDone.Contains(v) || mapComp.MapShipCells[v].Item2 < LastSafePath)
							{
								detach = false;
								break;
							}
							cellsToCheckInSet.Add(v);
						}
					}
					if (!detach)
						break;
				}
				cellsDone.AddRange(cellsDoneInSet);
				if (cellsDoneInSet.Count == Area.Count)
				{
					Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Ship was detached from bridge. Area = DetachedArea, aborting detach.");
					return;
				}
				if (detach)
				{
					if (ModSettings_SoS.debugMode)
					{
						string str = "SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Could not path to: " + (LastSafePath - 1) + " Detaching " + cellsDoneInSet.Count + " cells: ";
						foreach (IntVec3 vec in cellsDoneInSet)
							str += vec;
						Log.Warning(str);
						//Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
					}
					Detach(cellsDoneInSet);
				}
			}
		}
		public void Detach(HashSet<IntVec3> detachArea) //if bridge found detach as new ship else as wreck
		{
			Building newCore = null;
			DestroyMode mode = DestroyMode.Vanish;
			if (mapComp.ShipMapState == ShipMapState.inCombat)
				mode = DestroyMode.KillFinalize;

			bool rebuilding = rebuildingCache;
			rebuildingCache = true;
			foreach (IntVec3 vec in detachArea) //clear area, remove buildings, try to find bridge on detached
			{
				foreach (Thing t in vec.GetThingList(Map))
				{
					if (t is Building b)
					{
						if (b is Building_ShipBridge bridge && bridge.terminate == false)
							newCore = bridge;
						RemoveFromCache(b, mode);
					}
				}
				RemoveFloor(vec, mode == DestroyMode.KillFinalize);
				Area.Remove(vec);
				mapComp.MapShipCells[vec] = new Tuple<int, int>(-1, -1);
			}
			rebuildingCache = rebuilding;
			RelinkFacilities();
			BuildingsToFoam.RemoveWhere(t => detachArea.Contains(t.Item2)); //a wall was shot away, but its floor was still there
			if (newCore == null) //wreck
			{
				if ((mapComp.ShipMapState == ShipMapState.inCombat && !mapComp.ShipCombatOrigin && detachArea.Count < 100) || mapComp.ShipMapState == ShipMapState.inTransit) //float wrecks except in case the last bridge was destroyed
				{
					DetachedShipAreas.Add(detachArea);
					ShipInteriorMod2.MoveShipFlag = true;
					foreach (IntVec3 vec in detachArea)
					{
						mapComp.MapShipCells.Remove(vec);
					}
					ShipInteriorMod2.MoveShipFlag = false;
					//remove this ship if nothing remains
					if (!Area.Any())
					{
						Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Area was empty, removing ship");
						mapComp.ShipsOnMap.Remove(Index);
					}
					return;
				}
			}
			if (ModSettings_SoS.debugMode)
				Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Detach new ship/wreck with: " + newCore);
			/*if (mapComp.ShipsOnMap.ContainsKey(newCore.thingIDNumber))
			{
				int newKey = mapComp.ShipsOnMap.Keys.Max() + 1000;
				Log.Warning("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Detach error, shipID " + newCore.thingIDNumber + " already exits! Using fallback index: " + newKey + ", pausing game. Recheck ship area with infestation overlay. If not correct - save and reload!");
				//Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
				newCore.thingIDNumber = newKey;
			}*/
			//make new ship

			int mergeToIndex = newCore != null ? ShipInteriorMod2.WorldComp.AddNewShip(mapComp.ShipsOnMap, newCore) : ShipInteriorMod2.WorldComp.AddNewShip(mapComp.ShipsOnMap, Map, detachArea.First());
			if (mapComp.ShipMapState == ShipMapState.inCombat)
			{
				if (mapComp.HasShipMapAI)
					mapComp.hasAnyPartDetached = true;
				mapComp.ShipsToMove.Add(mergeToIndex);
			}
			//remove this ship if nothing remains
			if (!Area.Any())
			{
				//Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
				Log.Warning("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Area is empty!");
				//mapComp.ShipsOnMapNew.Remove(Index);
			}
		}
		private void FloatAndDestroy(HashSet<IntVec3> detachArea)
		{
			//float wreck and destroy
			ShipInteriorMod2.MoveShipFlag = true;
			HashSet<Thing> toDestroy = new HashSet<Thing>();
			HashSet<Thing> toReplace = new HashSet<Thing>();
			HashSet<Pawn> toKill = new HashSet<Pawn>();
			List<IntVec3> floor = detachArea.Where(vec => ShipFloor.At(Map, vec)).ToList();
			int minX = int.MaxValue;
			int maxX = int.MinValue;
			int minZ = int.MaxValue;
			int maxZ = int.MinValue;

			foreach (IntVec3 vec in detachArea)
			{
				AreaDestroyed.Add(vec);
				//Log.Message("Detaching location " + at);
				foreach (Thing t in vec.GetThingList(Map).Where(t => t.def.destroyable && !t.Destroyed))
				{
					if (t is Pawn p)
					{
						if (p.Faction != Faction.OfPlayer && Rand.Chance(0.75f))
						{
							toKill.Add(p);
							toDestroy.Add(t);
						}
					}
					else if (!(t is Blueprint))
						toDestroy.Add(t);
					if (t is Building b && b.def.building.shipPart)
					{
						toReplace.Add(b);
					}
				}
				if (vec.x < minX)
					minX = vec.x;
				if (vec.x > maxX)
					maxX = vec.x;
				if (vec.z < minZ)
					minZ = vec.z;
				if (vec.z > maxZ)
					maxZ = vec.z;
			}
			if (toReplace.Any() || floor.Any()) //any shipPart, make a floating wreck
			{
				DetachedShipPart part = (DetachedShipPart)ThingMaker.MakeThing(ResourceBank.ThingDefOf.DetachedShipPart);
				part.Position = new IntVec3(minX, 0, minZ);
				part.xSize = maxX - minX + 1;
				part.zSize = maxZ - minZ + 1;
				part.wreckage = new byte[part.xSize, part.zSize];
				foreach (IntVec3 vec in floor)
					part.wreckage[vec.x - minX, vec.z - minZ] = 2;
				foreach (Thing t in toReplace)
				{
					var comp = t.TryGetComp<CompShipCachePart>();
					if (comp.Props.isHull)
						part.wreckage[t.Position.x - minX, t.Position.z - minZ] = 1;
					else if (comp.Props.isPlating)
						part.wreckage[t.Position.x - minX, t.Position.z - minZ] = 2;
				}
				Log.Message("SOS2: ".Colorize(Color.cyan) + map + " Ship ".Colorize(Color.green) + Index + " Spawning floating part at: " + part.Position);
				part.SpawnSetup(Map, false);
			}
			foreach (Pawn p in toKill)
			{
				p.Kill(new DamageInfo(DamageDefOf.Bomb, 100f));
			}
			foreach (Thing t in toDestroy)
			{
				if (t.def.destroyable && !t.Destroyed)
				{
					try
					{
						t.Destroy(DestroyMode.Vanish);
					}
					catch (Exception e)
					{
						var sb = new StringBuilder();
						sb.AppendFormat("Wrecking Error on {0}: {1}\n", t.def.label, e.Message);
						sb.AppendLine(e.StackTrace);
						Log.Warning(sb.ToString());
					}
				}
			}
			foreach (IntVec3 c in detachArea)
			{
				ShipFloor.Strip(Map, c);
				Map.roofGrid.SetRoof(c, null);
			}
			ShipInteriorMod2.MoveShipFlag = false;
		}

		public bool Powered()
		{
			return Core != null && !IsWreck && (Core.PowerComp.PowerNet.HasActivePowerSource || Core.PowerComp.PowerNet.CurrentStoredEnergy() >= 1000);
		}

		public void StartBoardingShuttles(ref List<VehiclePawn> shuttlesWantingBoarders)
		{
			List<VehiclePawn> shuttles = new List<VehiclePawn>();
			List<CompShipBay> bays = new List<CompShipBay>();
			IEnumerable<Pawn> pawnsToBoard = PawnsOnShip(Faction).Where(
				pawn => !(pawn is VehiclePawn) && (pawn.CurJob == null || pawn.CurJob.def != ResourceBank.JobDefOf.ManShipBridge) && pawn.kindDef.combatPower > 40);
			if (!pawnsToBoard.Any())
			{
				return;
			}
			foreach (VehiclePawn vehicle in ShuttlesOnShip(Faction))
			{
#pragma warning disable CS0618
				if (ShipInteriorMod2.IsShuttle(vehicle) && (vehicle.CompUpgradeTree == null || !ShipInteriorMod2.ShuttleIsArmed(vehicle)) && vehicle.GetNextAvailableHandler(pawnsToBoard.First(), HandlingType.Movement) != null)
#pragma warning restore CS0618
				{
					if (ShipInteriorMod2.IsPod(vehicle) || !ModSettings_SoS.shipMapPhysics)
						shuttles.Add(vehicle);
					else //for non pods, check if there is room to land
					{
						foreach (CompShipBay bay in mapComp.TargetMapComp.Bays)
						{
							if (!bays.Contains(bay) && bay.CanFitShuttleSize(vehicle) != IntVec3.Zero)
							{
								shuttles.Add(vehicle);
								bays.Add(bay);
							}
						}
					}
				}
			}
			List<VehiclePawn> shuttlesToBeFilled = new List<VehiclePawn>(shuttles);
			Log.Message("[SoS2] Planning boarding missions. Found " + shuttlesToBeFilled.Count + " boarding-ready shuttles and " + pawnsToBoard.Count() + " potential boarders.");
			foreach (Pawn p in pawnsToBoard)
			{
				if (shuttlesToBeFilled.Count > 0 && p.mindState.duty != null)
				{
					p.mindState.duty.transportersGroup = 1;
					VehiclePawn myShuttle = shuttlesToBeFilled.Where(shuttle => p.CanReserveAndReach(shuttle, PathEndMode.Touch, Danger.Deadly)).RandomElement();
					if (myShuttle != null && myShuttle.GetNextAvailableHandler(p, HandlingType.Movement) != null)
					{
						myShuttle.PromptToBoardVehicle(p, myShuttle.GetNextAvailableHandler(p, HandlingType.Movement));
						if (myShuttle.GetNextAvailableHandler(p, HandlingType.Movement) == null)
							shuttlesToBeFilled.Remove(myShuttle);
						if (!shuttlesWantingBoarders.Contains(myShuttle))
							shuttlesWantingBoarders.Add(myShuttle);
						Log.Message("[SoS2] Assigning " + p + " to boarding shuttle");
					}
				}
				Log.Message("[SoS2] " + shuttlesWantingBoarders.Count + " shuttles assigned boarders, " + shuttlesToBeFilled.Count + " shuttles unfilled.");
			}
		}
		public string GetLabel()
		{
			if (Core != null)
			{
				return Name;
			}
			return "SoS.Ship.WreckName".Translate();
		}
		// Getter converting ship cache to list of things, which is the alert format used.
		// TODO: When needed, could upgrade (at the cost of some performance) to getting central building rather than first, but now that isn't a priority.
		public List<Thing> GetCulpritsForAlert()
		{
			List<Thing> result = new List<Thing>();
			if (Core != null)
			{
				result.Add(Core);
			}
			else if (!Buildings.NullOrEmpty())
			{
				result.Add(Buildings.First());
			}
			return result;
		}
	}
}