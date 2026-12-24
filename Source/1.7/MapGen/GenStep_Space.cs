using RimWorld;
using Verse;

namespace SaveOurShip2
{
	public class GenStep_Space : GenStep
	{
		public override int SeedPart => 196743;

		public override void Generate(Map map, GenStepParams parms)
		{
			foreach (IntVec3 cell in map.AllCells)
			{
				map.terrainGrid.SetTerrain(cell, TerrainDefOf.Space);
			}
		}
	}
}
