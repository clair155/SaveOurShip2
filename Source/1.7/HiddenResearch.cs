using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace SaveOurShip2
{
	//Research whose buildings and suits were replaced by the ones of Odyssey. It is hidden as long as nothing needs it, another mod may still use it
	public class HiddenIfUseless : DefModExtension
	{
	}

	[StaticConstructorOnStartup]
	public static class HiddenResearch
	{
		private static readonly HashSet<ResearchProjectDef> projects;

		static HiddenResearch()
		{
			List<ResearchProjectDef> all = DefDatabase<ResearchProjectDef>.AllDefsListForReading;
			projects = all.Where(p => p.HasModExtension<HiddenIfUseless>() && !p.UnlockedDefs.Any(CanBeMade)
				&& !all.Any(other => other.prerequisites.NotNullAndContains(p) || other.hiddenPrerequisites.NotNullAndContains(p))).ToHashSet();
			foreach (ResearchProjectDef project in projects)
				project.tab = null; //hidden projects are "unknown" in the research window, without a tab they are not there at all
		}

		//buildings that are not in the build menu still name their research
		private static bool CanBeMade(Def def)
		{
			return !(def is ThingDef thing) || thing.category != ThingCategory.Building || thing.BuildableByPlayer;
		}

		public static bool Contains(ResearchProjectDef project)
		{
			return projects.Contains(project);
		}

		//an old save can be in the middle of one
		public static void StopCurrentProject()
		{
			ResearchProjectDef current = Find.ResearchManager.GetProject();
			if (current != null && projects.Contains(current))
				Find.ResearchManager.StopProject(current);
		}
	}

	[HarmonyPatch(typeof(ResearchProjectDef), nameof(ResearchProjectDef.IsHidden), MethodType.Getter)]
	public static class HideUselessResearch
	{
		public static void Postfix(ResearchProjectDef __instance, ref bool __result)
		{
			__result = __result || HiddenResearch.Contains(__instance);
		}
	}
}
