using UnityEngine;
using Verse;
using VEF.Things;

namespace SaveOurShip2
{
	public class Projectile_MechaniteSpark : CustomFireSpark
	{
		protected override void Impact(Thing hitThing, bool blockedByShield = false)
		{
			MechaniteFire fire = Position.GetFirstThing<MechaniteFire>(Map);
			if (fire != null)
				fire.fireSize = Mathf.Min(fire.fireSize + 0.2f, fire.Def.maxFireSize);
			base.Impact(hitThing, blockedByShield); //starts a new one if there is none
		}
	}
}
