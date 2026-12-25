using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using VEF.Things;

namespace SaveOurShip2
{
	//a VEF fire that disassembles anything with hit points, even what does not burn. It ends when nothing is left
	public class MechaniteFire : CustomFire
	{
		int lastDamageTick = Find.TickManager.TicksGame;

		protected override void Tick()
		{
			base.Tick();
			if (Find.TickManager.TicksGame > lastDamageTick + 600)
				Destroy();
		}

		protected override void DoComplexCalcs()
		{
			bool inDoorway = false;
			FlammableList.Clear();
			if (parent != null)
				FlammableList.Add(parent);
			else
			{
				foreach (Thing thing in Position.GetThingList(Map))
				{
					if (thing is Building_Door)
						inDoorway = true;
					if (thing.def.useHitPoints)
						FlammableList.Add(thing);
				}
			}
			if (FlammableList.Count == 0 && Position.GetTerrain(Map).extinguishesFire)
			{
				Destroy();
				return;
			}
			if (parent == null && ShipFloor.At(Map, Position) && Rand.Chance(1f / (FlammableList.Count + 1))) //the floor is one more target
			{
				IntVec3 position = Position;
				Map map = Map;
				ShipFloor.TakeDamage(map, position, Def.fireDamageDef, Def.damageBase + Def.damagePerFireSize * fireSize);
				lastDamageTick = Find.TickManager.TicksGame;
				if (!ShipFloor.At(map, position))
					GenExplosion.DoExplosion(position, map, 1.9f, Def.fireDamageDef, null);
			}
			else if (FlammableList.TryRandomElement(out Thing target))
			{
				IntVec3 position = Position;
				Map map = Map;
				DoFireDamage(target);
				if (target.Destroyed)
					GenExplosion.DoExplosion(position, map, 1.9f, Def.fireDamageDef, null);
			}
			if (!Spawned)
				return;

			GenTemperature.PushHeat(Position, Map, fireSize * Def.heatPerFireSize * (inDoorway ? HeatFactorWhenDoorPresent : 1f));
			if (Rand.Value < 0.4f)
				WeatherBuildupUtility.AddSnowRadial(Position, Map, fireSize * Def.snowClearRadiusPerFireSize, -fireSize * Def.snowClearDepthPerFireSize);
			fireSize = Mathf.Min(fireSize + Def.fireBaseGrowth, Def.maxFireSize);
			if (Map.weatherManager.RainRate > 0.01f && VulnerableToRain())
				TakeDamage(new DamageInfo(Def.extinguishDamageDef, RainExtinguishDamage));
		}

		protected override void DoFireDamage(Thing targ)
		{
			if (!(targ is Pawn) && targ.def.useHitPoints && targ.HitPoints < Def.damageBase + Def.damagePerFireSize * fireSize && Rand.Chance(0.3f))
				targ.Destroy(DestroyMode.Deconstruct);
			else
				base.DoFireDamage(targ);
			lastDamageTick = Find.TickManager.TicksGame;
		}

		protected override void TrySpread()
		{
			if (Rand.Chance(Def.chanceForNonAdjacentSpread))
			{
				IntVec3 target = Position + GenRadial.ManualRadialPattern[Rand.RangeInclusive(10, 20)];
				if (target.InBounds(Map) && GenSight.LineOfSight(Position, target, Map, CellRect.SingleCell(Position), CellRect.SingleCell(target)))
					SpawnSpark(target);
				return;
			}
			IntVec3 cell = Position + GenRadial.ManualRadialPattern[Rand.RangeInclusive(1, 8)];
			if (!cell.InBounds(Map))
				return;
			MechaniteFire other = cell.GetFirstThing<MechaniteFire>(Map);
			if (other != null)
				other.fireSize += 0.1f;
			else
				CustomFireUtility.TryStartCustomFireIn(cell, Map, Rand.Range(0.1f, 0.2f), instigator, Def);
		}
	}
}
