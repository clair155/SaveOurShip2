using RimWorld;
using Verse;

namespace SaveOurShip2
{
	//space can not be walked on, so the vanilla step finds no place in it. The fog is lifted from the start spot
	public class GenStep_FindPlayerStartSpotSpace : GenStep
	{
		public override int SeedPart => 1187186631;

		public override void Generate(Map map, GenStepParams parms)
		{
			if (map.wasSpawnedViaGravShipLanding)
				return;
			map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
			if (MapGenerator.PlayerStartSpotValid)
				return;
			IntVec3 center = map.Center;
			IntVec3 best = center;
			int bestDistance = int.MaxValue;
			foreach (IntVec3 cell in map.AllCells)
			{
				int distance = cell.DistanceToSquared(center);
				if (distance < bestDistance && cell.GetEdifice(map) == null && !cell.Roofed(map))
				{
					best = cell;
					bestDistance = distance;
				}
			}
			MapGenerator.PlayerStartSpot = best;
		}
	}
}
