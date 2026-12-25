using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	//thrusters of gravships have to face the same way as the other engines. The area behind them is drawn by their own place worker
	class PlaceWorker_ShipThruster : PlaceWorker_ShipEngine
	{
		public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
		{
		}
	}
}
