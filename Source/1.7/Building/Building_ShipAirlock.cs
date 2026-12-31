using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using Verse.Sound;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Vehicles;

namespace SaveOurShip2
{
	public class Building_ShipAirlock : Building_Door
	{
		// Very similar to base door function, overiding to avoid dealing with
		// Harmony patches to base door function.
		public override bool ExchangeVacuum => Open;

		List<Building> extenders = new List<Building>();

		public ShipMapComp mapComp;
		public CompUnfold unfoldComp;
		public bool hacked = false;
		public bool failed = false;
		public bool docked = false;
		private bool isOuterdoorCached = false;
		private int outerdoorCheckTick = -GenDate.TicksPerYear;
		public Building dockedTo;
		public Building First;
		public Building Second;
		public int firstRot = -1; //doors dont have normal rot so this is used for extender gfx
		int dist = 0;
		int startTick = 0;

		public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn pawn)
		{
			List<FloatMenuOption> options = new List<FloatMenuOption>();
			foreach (FloatMenuOption op in base.GetFloatMenuOptions(pawn))
				options.Add(op);
			if (Map != null && Map.Parent != null && Map.Parent.def == ResourceBank.WorldObjectDefOf.SiteSpace) //To prevent cheesing the starship bow quest
				return options;
			if (Faction != Faction.OfPlayer && IsShipDoor)
			{
				if (!hacked && !failed && !pawn.skills.GetSkill(SkillDefOf.Intellectual).TotallyDisabled && pawn.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation) > 0)
				{
					options.Add(new FloatMenuOption("SoSHackAirlock".Translate(), delegate { Job hackAirlock = new Job(ResourceBank.JobDefOf.HackAirlock, this); pawn.jobs.TryTakeOrderedJob(hackAirlock); }));
				}
				if (!hacked && !pawn.skills.GetSkill(SkillDefOf.Construction).TotallyDisabled && pawn.health.capacities.GetLevel(PawnCapacityDefOf.Manipulation) > 0)
				{
					options.Add(new FloatMenuOption("SoSBreachAirlock".Translate(), delegate { Job breachAirlock = new Job(ResourceBank.JobDefOf.BreachAirlock, this); pawn.jobs.TryTakeOrderedJob(breachAirlock); }));
				}
			}
			return options;
		}
		//autodoors of the game are airlocks too, the ones of bases on the ground can not be hacked or breached
		private bool IsShipDoor => Map.IsSOS2Space() || mapComp.ShipIndexOnVec(Position) != -1;
		//hacked - chance to open and set to neutral
		public void HackMe(Pawn pawn)
		{
			if (Rand.Chance(0.045f * pawn.skills.GetSkill(SkillDefOf.Intellectual).levelInt + 0.05f))
			{
				hacked = true;
				pawn.skills.GetSkill(SkillDefOf.Intellectual).Learn(200);
				SetFaction(Faction.OfAncients);
				DoorOpen();
				def.building.soundDoorOpenManual.PlayOneShot(new TargetInfo(base.Position, base.Map, false));
				if (pawn.Faction == Faction.OfPlayer)
					Messages.Message(TranslatorFormattedStringExtensions.Translate("SoS.AirlockHacked"), this, MessageTypeDefOf.PositiveEvent);
			}
			else
			{
				failed = true;
				pawn.skills.GetSkill(SkillDefOf.Intellectual).Learn(100);
				if (pawn.Faction == Faction.OfPlayer)
					Messages.Message(TranslatorFormattedStringExtensions.Translate("SoS.AirlockHackFailed"), this, MessageTypeDefOf.NegativeEvent);
			}
		}
		//breached - will open and stay open
		public void BreachMe(Pawn pawn)
		{
			hacked = true;
			if (!pawn.RaceProps.IsMechanoid)
				pawn.skills.GetSkill(SkillDefOf.Construction).Learn(200);
			DoorOpen();
			Traverse.Create(this).Field("holdOpenInt").SetValue(true);
			def.building.soundDoorOpenManual.PlayOneShot(new TargetInfo(base.Position, base.Map, false));
			if (pawn.Faction == Faction.OfPlayer)
				Messages.Message(TranslatorFormattedStringExtensions.Translate("SoS.AirlockBreached"), this, MessageTypeDefOf.PositiveEvent);
			TakeDamage(new DamageInfo(DamageDefOf.Cut, 200));
		}
		public override bool PawnCanOpen(Pawn p)
		{
			if (p.RaceProps.FenceBlocked && p.RaceProps.Roamer && p.CurJobDef != JobDefOf.FollowRoper) return false;
			//enemy pawns can pass through their doors if outside or with EVA when player is present
			if (p.Map.IsSOS2Space() && p.Faction != Faction.OfPlayer && Outerdoor() && p.CurJobDef != ResourceBank.JobDefOf.FleeVacuum && !mapComp.CanLeaveShip(p))
				return false;
			Lord lord = p.GetLord();
			return base.PawnCanOpen(p) && ((lord != null && lord.LordJob != null && lord.LordJob.CanOpenAnyDoor(p)) || WildManUtility.WildManShouldReachOutsideNow(p) || base.Faction == null || (p.guest != null && p.guest.Released) || GenAI.MachinesLike(base.Faction, p));
		}
		public bool Outerdoor()
		{
			//paths are searched by other threads, only the main thread can look at rooms without errors
			if (Find.TickManager.TicksGame - outerdoorCheckTick < 360 || !UnityData.IsInMainThread)
			{
				return isOuterdoorCached;
			}
			outerdoorCheckTick = Find.TickManager.TicksGame;
			bool outerdoor = false;
			foreach (IntVec3 pos in GenAdj.CellsAdjacentCardinal(this))
			{
				Room room = pos.GetRoom(Map);
				if (room != null && (room.OpenRoofCount > 0 || room.TouchesMapEdge))
				{
					outerdoor = true;
					break;
				}
			}
			isOuterdoorCached = outerdoor;
			return isOuterdoorCached;
		}
		public override string GetInspectString()
		{
			StringBuilder stringBuilder = new StringBuilder(base.GetInspectString());
			if (Prefs.DevMode)
			{
				if (this.Outerdoor())
				{
					stringBuilder.AppendLine("outerdoor");
				}
				else
				{
					stringBuilder.AppendLine("innerdoor");
				}
			}
			return stringBuilder.ToString().TrimEndNewlines();
		}

		public override void ExposeData()
		{
			base.ExposeData();
			Scribe_Values.Look<bool>(ref hacked, "hacked", false);
			Scribe_Values.Look<bool>(ref failed, "failed", false);
			Scribe_Values.Look<bool>(ref docked, "docked", false);
			Scribe_References.Look<Building>(ref dockedTo, "dockedTo");
			Scribe_Values.Look<int>(ref dist, "dist", 0);
			Scribe_Values.Look<int>(ref startTick, "startTick", 0);
			Scribe_Values.Look<int>(ref firstRot, "firstRot", -1);
			Scribe_Collections.Look<Building>(ref extenders, "extenders", LookMode.Reference);
		}
		public override void SpawnSetup(Map map, bool respawningAfterLoad)
		{
			// Ship move can change innerdoor to outerdoor by moving said door away from docking clamp
			outerdoorCheckTick = -GenDate.TicksPerYear;
			mapComp = map.GetComponent<ShipMapComp>();
			unfoldComp = this.TryGetComp<CompUnfold>();
			base.SpawnSetup(map, respawningAfterLoad);
		}

		//docking - doors dont have proper rot
		public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
		{
			base.Destroy(mode);
		}
		public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
		{

			if (docked)
			{
				DeSpawnDock();
			}
			mapComp.Docked.Remove(this);
			dockedTo = null;
			base.DeSpawn(mode);
		}
		protected override void Tick()
		{
			base.Tick();
			int ticks = Find.TickManager.TicksGame;
			//create area after animation
			if (startTick > 0 && ticks > startTick)
			{
				startTick = 0;
				if (mapComp.ShipMapState != ShipMapState.inCombat && !ShipMoves && CanDock())
				{
					SpawnDock();
				}
				else
					unfoldComp.Target = 0f;
			}
			if ((ticks & 0x3F) == 0 && this.Map.IsSOS2Space()) //for the other threads
				Outerdoor();
			//Glow when opened
			if ((ticks & 0xF) == 0 && this.Map.IsSOS2Space() && ticksSinceOpen > 0 && Outerdoor())
				Map.flecks.CreateFleck(FleckMaker.GetDataStatic(DrawPos, Map, FleckDefOf.LightningGlow, 3));
		}
		public override IEnumerable<Gizmo> GetGizmos()
		{
			foreach (Gizmo g in base.GetGizmos())
			{
				yield return g;
			}
			if (Faction == Faction.OfPlayer && (Outerdoor() || docked) && HasDocking())
			{
				bool canDock = CanDock();
				Command_Toggle toggleDock = new Command_Toggle
				{
					toggleAction = delegate
					{
						if (!docked && canDock)
						{
							float d = dist * 0.3334f;
							startTick = Find.TickManager.TicksGame + (int)(200 * d);
							unfoldComp.Target = d;
						}
						else
						{
							DeSpawnDock();
						}
					},
					defaultLabel = TranslatorFormattedStringExtensions.Translate("SoS.ToggleDock"),
					defaultDesc = TranslatorFormattedStringExtensions.Translate("SoS.ToggleDockDesc"),
					isActive = () => docked
				};
				if (docked)
					toggleDock.icon = ContentFinder<Texture2D>.Get("UI/DockingOn");
				else
					toggleDock.icon = ContentFinder<Texture2D>.Get("UI/DockingOff");

				if (startTick > 0 || !powerComp.PowerOn || !canDock || ShipMoves)
				{
					toggleDock.Disable();
				}
				yield return toggleDock;
			}
		}
		public bool HasDocking() //check if airlock has docking clamps: on both sides of the door, facing away from it
		{
			for (int i = 0; i < 4; i++)
			{
				IntVec3 side = GenAdj.CardinalDirections[(i + 1) % 4];
				IntVec3 outside = Position + GenAdj.CardinalDirections[i];
				//wall clamps hang outside, the old clamps are a part of the hull
				Building first = DockingClamp(outside + side, i) ?? DockingClamp(Position + side, i);
				Building second = DockingClamp(outside - side, i) ?? DockingClamp(Position - side, i);
				if (first == null || second == null)
					continue;
				First = first;
				firstRot = First.Rotation.AsInt;
				Second = second;
				First.TryGetComp<CompDockExtender>().dockParent = this;
				Second.TryGetComp<CompDockExtender>().dockParent = this;
				return true;
			}
			First = null;
			Second = null;
			firstRot = -1;
			return false;
		}
		private Building DockingClamp(IntVec3 cell, int direction)
		{
			if (!cell.InBounds(Map))
				return null;
			foreach (Thing thing in cell.GetThingList(Map))
			{
				if (thing is Building building && building.Rotation.AsInt == (direction + 2) % 4 && building.TryGetComp<CompDockExtender>()?.Props.extender == true)
					return building;
			}
			return null;
		}
		private IntVec3 DockCell(int distance, int lane) //lane 0 is in front of the door, 1 and -1 are in front of the clamps
		{
			int direction = (firstRot + 2) % 4;
			return Position + GenAdj.CardinalDirections[direction] * (distance + 1) + GenAdj.CardinalDirections[(direction + 1) % 4] * lane;
		}
		private bool DockCellFree(IntVec3 cell)
		{
			return cell.InBounds(Map) && !cell.GetThingList(Map).Any(t => t.def != ResourceBank.ThingDefOf.WallShipAirlockBeam);
		}
		private bool ShipMoves => mapComp.mapParent?.movingDrawPos ?? false; //a docking tube would stay behind
		public bool CanDock() //check if all clear, set dist
		{
			if (docked)
				return true;
			if (First == null || First.Destroyed || Second == null || Second.Destroyed)
			{
				unfoldComp.Target = 0.0f;
				ResetDock();
				return false;
			}
			for (dist = 0; dist < 3; dist++)
			{
				if (!DockCellFree(DockCell(dist, 1)) || !DockCellFree(DockCell(dist, 0)) || !DockCellFree(DockCell(dist, -1)))
					return dist > 0;
			}
			return true;
		}
		public void SpawnDock()
		{
			IntVec3 rot = GenAdj.CardinalDirections[First.Rotation.AsByte];
			//place floor and roof, extend
			for (int i = 0; i < dist; i++)
			{
				for (int lane = 1; lane >= -1; lane--)
				{
					Thing thing = ThingMaker.MakeThing(ResourceBank.ThingDefOf.ShipAirlockBeamTile);
					GenSpawn.Spawn(thing, DockCell(i, lane), Map);
					thing.TryGetComp<CompDockExtender>().dockParent = this;
					extenders.Add(thing as Building);
				}
			}
			//register dock - ship part or extender at dist LR
			if (DockCell(dist, 1).InBounds(Map) && DockCell(dist, -1).InBounds(Map))
			{
				foreach (Thing t in DockCell(dist, 1).GetThingList(Map))
				{
					if (t.TryGetComp<CompShipCachePart>() != null) //connect to ship part //td check if edifice?
					{
						foreach (Thing t2 in DockCell(dist, -1).GetThingList(Map))
						{
							if (t2.TryGetComp<CompShipCachePart>() != null)
							{
								dockedTo = t as Building;
								mapComp.Docked.Add(this);
								break;
							}
						}
						break;
					}
					else if (t.TryGetComp<CompDockExtender>() != null) //to extender //td check for cheese
					{
						foreach (Thing t2 in DockCell(dist, -1).GetThingList(Map))
						{
							var c2 = t2.TryGetComp<CompDockExtender>();
							if (c2 != null)
							{
								dockedTo = c2.dockParent;
								mapComp.Docked.Add(this);
								break;
							}
						}
						break;
					}
				}
			}
			//set temp
			Room room = (Position - rot).GetRoom(Map);
			if (room != null && !room.UsesOutdoorTemperature)
				room.Temperature = (Position + rot).GetRoom(Map).Temperature;
			docked = true;
		}
		private void DeSpawnDockImpl(bool force)
		{
            if (unfoldComp == null)
                Log.Error("UnfoldComp was null when despawning dock");
            if (mapComp == null)
                Log.Error("ShipMapComp was null when despawning dock");
            if (extenders is null)
                Log.Error($"Extenders collection is null when despawning dock");
            else if (extenders.Contains(null))
                Log.Error("Extenders has a null building in its collection; this may trip up foreach loop during despawning dock");
            unfoldComp.Target = 0.0f;
            if (mapComp.Docked.Contains(this)) //was docked to ship
            {
                dockedTo = null;
                mapComp.Docked.Remove(this);
                if (!mapComp.AnyShipCanMove()) //if any ship got stuck and stop move
                {
                    mapComp.MapFullStop();
                }
            }
            if (extenders.Any())
            {
                if (extenders.Count > 3)
                {
                    FleckMaker.ThrowDustPuff(extenders[extenders.Count - 1].Position, Map, 1f);
                    FleckMaker.ThrowDustPuff(extenders[extenders.Count - 3].Position, Map, 1f);
                }
                List<Building> toDestroy = new List<Building>();
                foreach (Building building in extenders.Where(b => b != null && !b.Destroyed))
                {
                    if (!force)
                    {
                        var comp = building.TryGetComp<CompDockExtender>();
                        if (comp != null)
                            comp.removedByDock = true;
                    }
                    toDestroy.Add(building);
                }
                foreach (Building building in toDestroy)
                {
                    if (building != null && !building.Destroyed)
                        building.Destroy();
                }
                extenders.Clear();
            }
            docked = false;
        }

        public void DeSpawnDock(bool force = false)
		{
			try
			{
				DeSpawnDockImpl(force);
			}
			catch(Exception ex)
			{
				Log.Error("Error despawning ship docking part for the airlock: " + ex.Message);
				// Ideal fix would be to refactor code for docked parts location so that it can be called se[parately
				// then ckeck docd area for bugged docked parts and remove them in this failsafe.
				docked = false;
                extenders.Clear();
            }
		}
		public void ResetDock()
		{
			First = null;
			Second = null;
			firstRot = -1;
			unfoldComp.extension = 0.0f;
		}
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            base.DrawAt(drawLoc, flip);
			Comps_PostDraw();
        }
    }
}
