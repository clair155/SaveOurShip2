using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	public static class BuildIcon
	{
		//The command gets the picture that a building or a floor has in the architect menu. Ships are made of metal, so steel comes before the default material
		public static Command_Action WithIconOf(this Command_Action command, BuildableDef def)
		{
			ThingDef stuff = null;
			if (def.MadeFromStuff)
				stuff = GenStuff.AllowedStuffsFor(def).Contains(ThingDefOf.Steel) ? ThingDefOf.Steel : GenStuff.DefaultStuffFor(def);
			Texture2D icon = def.GetUIIconForStuff(stuff);
			command.icon = icon;
			command.iconAngle = def.uiIconAngle;
			command.iconOffset = def.uiIconOffset;
			command.defaultIconColor = stuff != null ? def.GetColorForStuff(stuff) : def.uiIconColor;
			if (def is ThingDef thing)
			{
				Vector2 size = thing.graphicData.drawSize;
				command.iconProportions = thing.defaultPlacingRot.IsHorizontal ? size.Rotated() : size;
				command.iconDrawScale = GenUI.IconDrawScale(thing);
			}
			else if (def is TerrainDef { cropIcon: true })
				command.iconTexCoords = Widgets.CroppedTerrainTextureRect(icon);
			return command;
		}
	}
}
