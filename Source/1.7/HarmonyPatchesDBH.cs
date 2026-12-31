using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Verse;

namespace SaveOurShip2
{
	//Dubs Bad Hygiene gives water pipes to parts of SOS2 by their names. A part that does not exist any more
	//stopped its whole setup there: life support without water, no water use for hydroponics and coolers
	public static class HarmonyPatchesDBH
	{
		//has to run before the defs are resolved, too early for the other patches
		public static void Apply()
		{
			MethodInfo link = AccessTools.Method("DubsBadHygiene.DefExtensions:SOSLink");
			MethodInfo givePipe = AccessTools.Method("DubsBadHygiene.DefExtensions:GivePipe");
			if (link == null || givePipe == null)
				return;
			Harmony harmony = new Harmony("ShipInteriorMod2.DBH");
			harmony.Patch(link, transpiler: new HarmonyMethod(typeof(HarmonyPatchesDBH), nameof(FindQuietly)));
			harmony.Patch(givePipe, prefix: new HarmonyMethod(typeof(HarmonyPatchesDBH), nameof(OnlyExisting)));
		}

		public static IEnumerable<CodeInstruction> FindQuietly(IEnumerable<CodeInstruction> instructions)
		{
			MethodInfo named = AccessTools.Method(typeof(ThingDef), nameof(ThingDef.Named));
			foreach (CodeInstruction instruction in instructions)
			{
				if (instruction.Calls(named))
				{
					instruction.opcode = OpCodes.Call;
					instruction.operand = AccessTools.Method(typeof(HarmonyPatchesDBH), nameof(Find));
				}
				yield return instruction;
			}
		}

		public static ThingDef Find(string defName)
		{
			return DefDatabase<ThingDef>.GetNamedSilentFail(defName);
		}

		public static bool OnlyExisting(ThingDef item)
		{
			return item != null;
		}
	}
}
