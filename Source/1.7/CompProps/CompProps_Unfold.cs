using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using Verse;
using RimWorld;

namespace SaveOurShip2
{
	public class CompProps_Unfold : CompProperties
	{
		public float extendRate;
		public float retractRate;
		public int retractTime;
		public IntVec3 extendDirection;
		public float startOffset;
		public float length;
		public float width=1;
		[NoTranslate]
		public string graphicPath;
		public string graphicPathAlt;
		[Unsaved]
		public Material unfoldGraphic;
		public Material unfoldGraphicAlt;

		public CompProps_Unfold()
		{
			this.compClass = typeof(CompUnfold);
		}

		public override void ResolveReferences(ThingDef parentDef)
		{
			base.ResolveReferences(parentDef);
			LongEventHandler.ExecuteWhenFinished((Action)(() => this.unfoldGraphic = MaterialPool.MatFrom(this.graphicPath)));
			LongEventHandler.ExecuteWhenFinished((Action)(() => this.unfoldGraphicAlt = MaterialPool.MatFrom(this.graphicPathAlt)));
		}
	}
}
