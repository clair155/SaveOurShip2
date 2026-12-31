using RimWorld.Planet;
using RimWorld;
using System;
using UnityEngine;
using Verse;
using System.Collections.Generic;
using Verse.Sound;
using System.Diagnostics;
using System.Text;
using System.Linq;
using HarmonyLib;
using Vehicles;

namespace SaveOurShip2
{
	public class WorldObjectOrbitingShip : MapParent
	{
		public WorldObject_FastTileGetter fastTileGetter = new WorldObject_FastTileGetter();
		private string nameInt;
		public string Name
		{
			get
			{
				return nameInt;
			}
			set
			{
				nameInt = value;
			}
		}
		public override string Label
		{
			get
			{
				if (nameInt == null)
				{
					return base.Label;
				}
				return nameInt;
			}
		}

		ShipMapComp mapComp => Map?.GetComponent<ShipMapComp>() ?? null;
		//used for orbit transition only
		public override Vector3 DrawPos
		{
			get
			{
				return drawPos;
			}
		}
		public override Vector3 WorldCameraPosition => DrawPos;
		//distance from the ship to the camera that draws the planet behind its map, the planet gets smaller on the way up
		public float CameraHeight
		{
			get
			{
				bool hovering = mapComp?.Hovering ?? false;
				if (mapComp?.ShipMapState != ShipMapState.inTransit)
					return hovering ? 100f : 1000f;
				float climbed = Mathf.InverseLerp(0f, Vector3.Distance(groundPos, hovering ? hoverPos : spacePos), Vector3.Distance(groundPos, drawPos));
				return hovering ? 50f + 50f * climbed : 100f + 900f * climbed;
			}
		}
		//tile of the surface below the ship
		private PlanetTile groundTile = PlanetTile.Invalid;
		private Vector3 groundTilePos; //where the ship was when the tile was looked up
		public PlanetTile GroundTile
		{
			get
			{
				if (!groundTile.Valid || (drawPos - groundTilePos).sqrMagnitude > 1f)
				{
					PlanetLayer surface = Find.WorldGrid.Surface;
					float bestDistance = float.MaxValue;
					for (int i = 0; i < surface.TilesCount; i++)
					{
						float distance = (surface.GetTileCenter(i) - drawPos).sqrMagnitude;
						if (distance < bestDistance)
						{
							bestDistance = distance;
							groundTile = surface.Tiles[i].tile;
						}
					}
					groundTilePos = drawPos;
				}
				return groundTile;
			}
		}
		public Vector3 drawPos;
		public Vector3 loadedDrawPos = Vector3.zero;
		public Vector3 originDrawPos = Vector3.zero;
		public Vector3 targetDrawPos = Vector3.zero;
		public Vector3 groundPos = Vector3.zero;
		public Vector3 hoverPos = Vector3.zero;
		public Vector3 spacePos = Vector3.zero;

		//used in orbit
		public static Vector3 vecPolar = new Vector3(0, 1, 0);
		public static readonly Vector2 North = new Vector2(0, 1);
		public static readonly Vector2 South = new Vector2(0, -1);
		public static readonly Vector2 West = new Vector2(1, 0);
		public static readonly Vector2 East = new Vector2(-1, 0);
		public Vector2 direction = Vector2.zero; //E/W, N/S
		public bool movingDrawPos = false; //moving in orbit or in transit
		public int outputLevel = 1; //engine output when moving, 0 to 2, each level is 10 times faster
		private float radius = ShipInteriorMod2.spaceRadius; //altitude ~100-150
		private float phi = 0; //N/S orbital
		private float theta = -3; //E/W orbital on radius
		public void NextOutputLevel()
		{
			outputLevel = outputLevel >= 2 ? 0 : outputLevel + 1;
		}
		public const float SlowDownDistance = 3f;
		public bool InSlowDown => mapComp != null && ShipDestination.LandingPos(mapComp) != null && Vector3.Distance(targetDrawPos, drawPos) <= SlowDownDistance; //close to landing
		public void SetNominalPos(bool hover)
		{
			Radius = hover ? ShipInteriorMod2.hoverRadius : ShipInteriorMod2.spaceRadius;
		}
		public void StartMoving(Vector2 dir)
		{
			if (!movingDrawPos)
			{
				foreach (SpaceShipCache ship in mapComp.ShipsOnMap.Values.Where(s => s.Faction == Faction.OfPlayer))
					ShipInteriorMod2.CloseHull(ship.Buildings);
			}
			direction = dir;
			mapComp.EnginesOn = true;
			movingDrawPos = true;
			NoWalkOffMovingShip.CallBack(Map);
		}
		public void StopMoving()
		{
			direction = Vector2.zero;
			mapComp.MapFullStop();
			movingDrawPos = false;
		}
		public float Radius
		{
			get { return radius; }
			set
			{
				radius = value;
				OrbitSet();
			}
		}
		public float Phi
		{
			get { return phi; }
			set
			{
				phi = value;
				OrbitSet();
			}
		}
		public float Theta
		{
			get { return theta; }
			set
			{
				theta = value;
				OrbitSet();
			}
		}
		public void OrbitSet() //recalc on change only
		{
			drawPos = WorldObjectMath.GetPos(phi, theta, radius);
		}
		//get ground and orbit pos on the orbit angles, or right below and above pos, ship is at pos
		public void GetGroundSpacePos(Vector3 pos, bool atPos = false)
		{
			if (atPos)
				WorldObjectMath.GetSphericalFromCartesian(pos, out phi, out theta, out _);
			groundPos = WorldObjectMath.GetPos(phi, theta, ShipInteriorMod2.groundRadius);
			hoverPos = WorldObjectMath.GetPos(phi, theta, ShipInteriorMod2.hoverRadius);
			spacePos = WorldObjectMath.GetPos(phi, theta, ShipInteriorMod2.spaceRadius);
			radius = ShipInteriorMod2.spaceRadius;
			drawPos = pos;
		}
		public override void SpawnSetup()
		{
			if (drawPos == Vector3.zero || !movingDrawPos) //keep pos of a loaded ship in transit
				OrbitSet();

			base.SpawnSetup();
		}

		protected override void Tick()
		{
			base.Tick();
			//in transit the ship is moved by its ShipMapComp
			if (!movingDrawPos || mapComp == null || mapComp.ShipMapState == ShipMapState.inTransit)
				return;

			float speed = ShipInteriorMod2.ShipMoveSpeed(mapComp, outputLevel);
			theta += speed * direction.x;
			// In case theta ahieved very large/small values before limit fix,
			// adjust it by 2*PI rather than clamp in other not to lose value.
			if (theta > Mathf.PI * 2)
			{
				theta -= Mathf.PI * 2;
			}
			if (theta < -Mathf.PI * 2)
			{
				theta += Mathf.PI * 2;
			}
			phi = Mathf.Clamp(phi + speed * direction.y, -Mathf.PI / 2f, Mathf.PI / 2f);
			OrbitSet();

			if (Find.TickManager.TicksGame % 60 == 0)
			{
				if (mapComp.ShipMapState != ShipMapState.nominal || !mapComp.EnginesOn || !mapComp.AnyShipCanMove())
				{
					StopMoving();
					return;
				}
				foreach (TravellingTransporters obj in Find.WorldObjects.TravellingTransporters)
				{
					int initialTile = obj.initialTile;
					if (initialTile == Tile || obj.destinationTile == Tile)
					{
						StopMoving();
						return;
					}
				}
			}
		}

		public override void ExposeData()
		{
			base.ExposeData();
			WorldObjectMath.SerializeTheta(ref theta, false);
			Scribe_Values.Look<float>(ref phi, "phi", 0, false);
			Scribe_Values.Look<float>(ref radius, "radius", ShipInteriorMod2.spaceRadius, false);
			Scribe_Values.Look<int>(ref outputLevel, "outputLevel", 1, false);
			Scribe_Values.Look<bool>(ref movingDrawPos, "movingDrawPos", false, false);
			Scribe_Values.Look<Vector2>(ref direction, "direction", Vector2.zero, false);
			Scribe_Values.Look<string>(ref nameInt, "nameInt", null, false);
			Scribe_Values.Look<Vector3>(ref drawPos, "drawPos", Vector3.zero, false);
			if (Scribe.mode == LoadSaveMode.LoadingVars)
				loadedDrawPos = drawPos;
			Scribe_Values.Look<Vector3>(ref originDrawPos, "originDrawPos", Vector3.zero, false);
			Scribe_Values.Look<Vector3>(ref targetDrawPos, "targetDrawPos", Vector3.zero, false);
			Scribe_Values.Look<Vector3>(ref groundPos, "groundPos", Vector3.zero, false);
			Scribe_Values.Look<Vector3>(ref hoverPos, "hoverPos", Vector3.zero, false);
			Scribe_Values.Look<Vector3>(ref spacePos, "spacePos", Vector3.zero, false);
		}

		public override void Print(LayerSubMesh subMesh)
		{
			float averageTileSize = Find.WorldGrid.AverageTileSize;
			WorldRendererUtility.PrintQuadTangentialToPlanet(DrawPos, 1.7f * averageTileSize, 0.015f, subMesh, false, 0f, true);
		}

		public override IEnumerable<Gizmo> GetGizmos()
		{
			foreach (Gizmo g in base.GetGizmos())
			{
				yield return g;
			}
			if (HasMap)
			{
				yield return new Command_Action
				{
					defaultLabel = TranslatorFormattedStringExtensions.Translate("CommandShowMap"), // Core\GameplayCommands.xml
					defaultDesc = TranslatorFormattedStringExtensions.Translate("CommandShowMapDesc"), // Core\GameplayCommands.xml
					icon = ShowMapCommand,
					hotKey = KeyBindingDefOf.Misc1,
					action = delegate
					{
						Current.Game.CurrentMap = Map;
						if (!CameraJumper.TryHideWorld())
						{
							SoundDefOf.TabClose.PlayOneShotOnCamera(null);
						}
					}
				};
				if (def.canBePlayerHome)
				{
					yield return new Command_Action
					{
						defaultLabel = TranslatorFormattedStringExtensions.Translate("SoS.AbandonHome"),
						defaultDesc = TranslatorFormattedStringExtensions.Translate("SoS.AbandonHomeDesc"),
						icon = ContentFinder<Texture2D>.Get("UI/ShipAbandon_Icon", true),
						action = delegate
						{
							if (ShipInteriorMod2.FindFirstShipInTransit() != null)
							{
								Messages.Message("SoS.CantAbandonHomeReason".Translate(), MessageTypeDefOf.NegativeEvent);
								return;
							}

							Map map = this.Map;
							if (map == null)
							{
								Destroy();
								SoundDefOf.Tick_High.PlayOneShotOnCamera();
								return;
							}

							foreach (TravellingTransporters obj in Find.WorldObjects.TravellingTransporters)
							{
								int initialTile = (int)Traverse.Create(obj).Field("initialTile").GetValue();
								if (initialTile == this.Tile || obj.destinationTile == this.Tile)
								{
									Messages.Message(TranslatorFormattedStringExtensions.Translate("SoS.ScuttleShipPods"), this, MessageTypeDefOf.NeutralEvent);
									return;
								}
							}
							StringBuilder stringBuilder = new StringBuilder();
							IEnumerable<Pawn> source = map.mapPawns.PawnsInFaction(Faction.OfPlayer).Where(pawn => !pawn.InContainerEnclosed || (pawn.ParentHolder is Thing && ((Thing)pawn.ParentHolder).def != ResourceBank.ThingDefOf.Ship_CryptosleepCasket));
							if (source.Any())
							{
								StringBuilder stringBuilder2 = new StringBuilder();
								foreach (Pawn item in source.OrderByDescending((Pawn x) => x.IsColonist))
								{
									if (stringBuilder2.Length > 0)
									{
										stringBuilder2.AppendLine();
									}
									stringBuilder2.Append("	" + item.LabelCap);
								}
								stringBuilder.Append(TranslatorFormattedStringExtensions.Translate("ConfirmAbandonHomeWithColonyPawns", stringBuilder2)); // Core\Dialogs_Various.xml
							}
							PawnDiedOrDownedThoughtsUtility.BuildMoodThoughtsListString(
								source, PawnDiedOrDownedThoughtsKind.Died, stringBuilder, null,
								"\n\n" + TranslatorFormattedStringExtensions.Translate("ConfirmAbandonHomeNegativeThoughts_Everyone"), // Core\Dialogs_Various.xml
								"ConfirmAbandonHomeNegativeThoughts");
							if (stringBuilder.Length == 0)
							{
								Destroy();
								SoundDefOf.Tick_High.PlayOneShotOnCamera();
							}
							else
							{
								Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(stringBuilder.ToString(), delegate
								{
									Destroy();
								}));
							}
						},
						disabled = ShipInteriorMod2.FindFirstShipInTransit() != null,
						disabledReason = "SoS.CantAbandonHomeReason".Translate()
					};
					if (Prefs.DevMode)
					{
						yield return new Command_Action
						{
							action = delegate ()
							{
								StopMoving();
								Vector3 tileCenterPos = this.Map.Tile.Layer.Origin + Find.WorldGrid.GetTileCenter(this.Map.Tile);
								WorldObjectMath.GetSphericalFromCartesian(tileCenterPos, out phi, out theta, out radius);
								radius = WorldObjectMath.defaultRadius;
							},
							defaultLabel = TranslatorFormattedStringExtensions.Translate("SoS.Dev.ShipPositionReset"),
							defaultDesc = TranslatorFormattedStringExtensions.Translate("SoS.Dev.ShipPositionResetDesc"),
						};

						yield return new Command_Action
						{
							action = delegate ()
							{
								float shortestDistance = float.MaxValue;
								PlanetTile newTile = PlanetTile.Invalid;

								PlanetLayer layer = this.Map.Tile.Layer;
								foreach (Tile t in layer.Tiles)
								{
									PlanetTile tile = t.tile;
									if (!Find.World.worldObjects.AnyWorldObjectAt(tile) && TileFinder.IsValidTileForNewSettlement(tile))
									{
										float distance = Vector3.Distance(Find.WorldGrid.GetTileCenter(tile), DrawPos);
										if (shortestDistance > distance)
										{
											newTile = tile;
											shortestDistance = distance;
										}
									}
								}
								if (newTile.Valid)
								{
									this.Tile = newTile;
								}
;
							},
							defaultLabel = TranslatorFormattedStringExtensions.Translate("SoS.UpdateShipTile"),
							defaultDesc = TranslatorFormattedStringExtensions.Translate("SoS.UpdateShipTileDesc"),
						};
					}
				}
				if (mapComp.ShipMapState == ShipMapState.isGraveyard && !mapComp.IsGraveOriginInCombat && mapComp.ShipMapState != ShipMapState.burnUpSet)
				{
					yield return new Command_Action
					{
						action = delegate
						{
							StringBuilder sb = new StringBuilder();
							sb.Append(TranslatorFormattedStringExtensions.Translate("SoS.LeaveGraveyardConfirmation1"));
							sb.Append(" ");
							// #bb8fo4 color commonly used in XML text highlihts
							sb.Append(Label.Colorize(new Color(0.733f, 0.561f, 0.016f)));
							sb.Append(" ");
							int colonistCount = mapComp.map.mapPawns.ColonistCount;
							int buildingCount = mapComp.map.listerBuildings.allBuildingsColonist.Count + mapComp.map.listerBuildings.allBuildingsNonColonist.Count;
							sb.Append(TranslatorFormattedStringExtensions.Translate("SoS.LeaveGraveyardConfirmation2", buildingCount));
							if (colonistCount > 0)
							{
								sb.Append("\n\n");
								sb.Append(TranslatorFormattedStringExtensions.Translate("SoS.LeaveGraveyardConfirmationColonistsParagraph", colonistCount));
							}
							Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(sb.ToString(), delegate
							{
								mapComp.ShipMapState = ShipMapState.burnUpSet;
							}));
						},
						defaultLabel = TranslatorFormattedStringExtensions.Translate("SoS.LeaveGraveyard"),
						defaultDesc = TranslatorFormattedStringExtensions.Translate("SoS.LeaveGraveyardDesc"),
						hotKey = KeyBindingDefOf.Misc5,
						icon = ContentFinder<Texture2D>.Get("UI/ShipAbandon_Icon", true)
					};
				}
				if (Prefs.DevMode && mapComp.ShipMapState != ShipMapState.burnUpSet)
				{
					yield return new Command_Action
					{
						defaultLabel = TranslatorFormattedStringExtensions.Translate("SoS.Dev.RemoveShip"),
						defaultDesc = TranslatorFormattedStringExtensions.Translate("SoS.Dev.RemoveShipDesc"),
						action = delegate
						{
							mapComp.ShipMapState = ShipMapState.burnUpSet;
						}
					};
					yield return new Command_Action
					{
						action = delegate ()
						{
							float shortestDistance = float.MaxValue;
							PlanetTile newTile = PlanetTile.Invalid;

							PlanetLayer layer = this.Map.Tile.Layer;
							foreach (Tile t in layer.Tiles)
							{
								PlanetTile tile = t.tile;
								if (!Find.World.worldObjects.AnyWorldObjectAt(tile) && TileFinder.IsValidTileForNewSettlement(tile))
								{
									float distance = Vector3.Distance(Find.WorldGrid.GetTileCenter(tile), DrawPos);
									if (shortestDistance > distance)
									{
										newTile = tile;
										shortestDistance = distance;
									}
								}
							}
							if (newTile.Valid)
							{
								this.Tile = newTile;
							}
;
						},
						defaultLabel = "SoS.UpdateShipTile".Translate(),
						defaultDesc = "SoS.UpdateShipTileDesc".Translate()
					};
				}
			}
		}
		public override string GetInspectString()
		{
			StringBuilder stringBuilder = new StringBuilder();
			string inspectString = base.GetInspectString();
			if (!inspectString.NullOrEmpty())
			{
				stringBuilder.AppendLine(inspectString);
			}
			if (Prefs.DevMode)
			{
				stringBuilder.AppendLine(TranslatorFormattedStringExtensions.Translate("SoS.Dev.OrbitingShipInfo", mapComp.ShipMapState.ToString(),
					drawPos.magnitude.ToString("F1"), radius, theta.ToString("F2"), phi.ToString("F2"), DrawPos.ToString(), originDrawPos.ToString(), targetDrawPos.ToString()));
			}
			return stringBuilder.ToString().TrimEndNewlines();
		}
		public override void Destroy()
		{
			if (mapComp != null && mapComp.ShipMapState == ShipMapState.inCombat)
				mapComp.EndBattle(Map, false);
			if (Map != null && Map.mapPawns.AnyColonistSpawned)
			{
				Find.GameEnder.CheckOrUpdateGameOver();
			}
			base.Destroy();
			//base.Abandon();
		}

		public override MapGeneratorDef MapGeneratorDef
		{
			get
			{
				return def.mapGenerator ?? DefDatabase<MapGeneratorDef>.GetNamed("EmptySpaceMap");
			}
		}

		public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Caravan caravan)
		{
			return new List<FloatMenuOption>();
		}

		[DebuggerHidden]
		public override IEnumerable<FloatMenuOption> GetTransportersFloatMenuOptions(IEnumerable<IThingHolder> pods, Action<PlanetTile, TransportersArrivalAction> launchAction)
		{
			return new List<FloatMenuOption>();
		}

		// Do not allow sending Odyssey shuttle to enemy ship, bypassing PD
		public override IEnumerable<FloatMenuOption> GetShuttleFloatMenuOptions(IEnumerable<IThingHolder> pods, Action<PlanetTile, TransportersArrivalAction> launchAction)
		{
			if (HasMap && mapComp.ShipMapState == ShipMapState.inCombat && Map != ShipInteriorMod2.FindPlayerShipMap())
				return new List<FloatMenuOption> { new FloatMenuOption("SoS.CantLaunchToEnemyMap".Translate(), null) };
			return base.GetShuttleFloatMenuOptions(pods, launchAction);
		}

		public override bool ShouldRemoveMapNow(out bool alsoRemoveWorldObject) //on tick check to remove
		{
			if (mapComp.ShipMapState == ShipMapState.burnUpSet)
			{
				//td recheck all of this after VF, generally pods need origin to exist till they land
				foreach (TravellingTransporters obj in Find.WorldObjects.TravellingTransporters)
				{
					int initialTile = obj.initialTile;
					if (initialTile == Tile) //dont remove if pods in flight from this WO
					{
						alsoRemoveWorldObject = false;
						return false;
					}
					else if (obj.destinationTile == Tile) //divert from this WO to initial //td might not work
					{
						obj.destinationTile = initialTile;
						alsoRemoveWorldObject = false;
						return false;
					}
				}

				// Kill vehicles first, in order to avoid reservation issues when killing both normal pawns and vehicles using one pass
				List<VehiclePawn> vehiclesToKill = new List<VehiclePawn>();
				foreach (Thing t in Map.spawnedThings)
				{
					if (t is VehiclePawn v)
					{
						vehiclesToKill.Add(v);
					}
				}
				foreach (VehiclePawn v in vehiclesToKill)
				{
					v.Kill(new DamageInfo(DamageDefOf.Bomb, 99999));
				}

				//kill off pawns to prevent reappearance, tell player
				List<Pawn> toKill = new List<Pawn>();
				foreach (Thing t in Map.spawnedThings)
				{
					if (t is Pawn p)
						toKill.Add(p);
				}
				foreach (Pawn p in toKill)
				{
					p.Kill(new DamageInfo(DamageDefOf.Bomb, 99999));
				}
				if (toKill.Any(p => p.Faction == Faction.OfPlayer))
				{
					string letterString = TranslatorFormattedStringExtensions.Translate("SoS.PawnsLostReEntry") + "\n\n";
					foreach (Pawn deadPawn in toKill.Where(p => p.Faction == Faction.OfPlayer))
						letterString += deadPawn.LabelShort + "\n";
					Find.LetterStack.ReceiveLetter(TranslatorFormattedStringExtensions.Translate("SoS.PawnsLostReEntryDesc"), letterString,
						LetterDefOf.NegativeEvent);
				}

				alsoRemoveWorldObject = true;
				return true;
			}
			alsoRemoveWorldObject = false;
			return false;
		}
	}
}
