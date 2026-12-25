using System.Linq;
using RimWorld;
using RimWorld.QuestGen;
using Verse;

namespace SaveOurShip2
{
	//The sensors of a ship find the same places as the orbital scanner of Odyssey: asteroids, platforms, wrecks and satellites
	public static class OdysseySites
	{
		//same as CompOrbitalScanner.LocateSignal
		public static bool TryFind(Map map)
		{
			float points = StorytellerUtility.DefaultThreatPointsNow(map);
			string discoveryMethod = "SoS.DiscoveredBySensors".Translate();
			Slate slate = new Slate();
			slate.Set("points", points);
			slate.Set("discoveryMethod", discoveryMethod);
			if (!QuestUtility.GetGiverQuests(QuestGiverTag.OrbitalScanner).Where(q => q.CanRun(slate, map))
				.TryRandomElementByWeight(q => NaturalRandomQuestChooser.GetNaturalRandomSelectionWeight(q, points, Find.World.StoryState), out QuestScriptDef found))
				return false;
			Quest quest = QuestUtility.GenerateQuestAndMakeAvailable(found, slate);
			if (!quest.hidden && found.sendAvailableLetter)
				QuestUtility.SendLetterQuestAvailable(quest, discoveryMethod);
			return true;
		}
	}
}
