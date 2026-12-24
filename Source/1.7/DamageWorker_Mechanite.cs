using System.Collections.Generic;
using RimWorld;
using Verse;
using VEF.Things;

namespace SaveOurShip2
{
	class DamageWorker_Mechanite : DamageWorker_AddInjury
	{
		private static CustomFireDef FireDef => (CustomFireDef)ResourceBank.ThingDefOf.MechaniteFire;

		public override DamageResult Apply(DamageInfo dinfo, Thing victim)
		{
			Pawn pawn = victim as Pawn;
			if (pawn != null && pawn.Faction == Faction.OfPlayer)
				Find.TickManager.slower.SignalForceNormalSpeedShort();
			Map map = victim.Map;
			DamageResult result = base.Apply(dinfo, victim);
			if (map == null)
				return result;
			if (!result.deflected && !dinfo.InstantPermanentInjury && Rand.Chance(CustomFireUtility.ChanceToAttachCustomFireFromEvent(victim, FireDef)))
				victim.TryAttachCustomFire(Rand.Range(0.15f, 0.25f), dinfo.Instigator, FireDef);
			if (victim.Destroyed && pawn == null)
			{
				foreach (IntVec3 cell in victim.OccupiedRect())
				{
					FilthMaker.TryMakeFilth(cell, map, ThingDefOf.Filth_Ash);
				}
			}
			return result;
		}

		public override void ExplosionAffectCell(Explosion explosion, IntVec3 c, List<Thing> damagedThings, List<Thing> ignoredThings, bool canThrowMotes)
		{
			base.ExplosionAffectCell(explosion, c, damagedThings, ignoredThings, canThrowMotes);
			if (Rand.Chance(0.5f))
				CustomFireUtility.TryStartCustomFireIn(c, explosion.Map, FireDef.maxFireSize, explosion.instigator, FireDef);
		}
	}
}
