using HarmonyLib;
using RimWorld;
using System;
using System.Xml;
using Verse;

namespace SaveOurShip2
{
	//---- saves from SOS2 without gravships and from the fork before 2.9

	//the mechanite fire had its own assembly, the consoles and doors of other mods were no ship parts
	[HarmonyPatch(typeof(BackCompatibility), "GetBackCompatibleType")]
	public static class OldClasses
	{
		public static void Prefix(ref string providedClassName, XmlNode node)
		{
			switch (providedClassName)
			{
				case "SOS2Fire.MechaniteFire":
					providedClassName = typeof(MechaniteFire).FullName;
					break;
				case "SOS2Fire.MechaniteSpark":
					providedClassName = typeof(Projectile_MechaniteSpark).FullName;
					break;
				case "Building":
				case "Building_Door":
					string defName = node?["def"]?.InnerText;
					Type thingClass = defName == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(defName)?.thingClass;
					if (thingClass == typeof(Building_ShipBridge) || thingClass == typeof(Building_ShipAirlock))
						providedClassName = thingClass.FullName;
					break;
			}
		}
	}

	//the space suits were replaced by the vacsuits of Odyssey
	[HarmonyPatch(typeof(BackCompatibility), "BackCompatibleDefName")]
	public static class OldSpaceSuits
	{
		public static void Prefix(Type defType, ref string defName, bool forDefInjections)
		{
			if (forDefInjections || defType != typeof(ThingDef) || defName == null || !defName.StartsWith("Apparel_SpaceSuit", StringComparison.Ordinal) || DefDatabase<ThingDef>.GetNamedSilentFail(defName) != null)
				return;
			bool helmet = defName.StartsWith("Apparel_SpaceSuitHelmet", StringComparison.Ordinal);
			string prestige = helmet ? "VGE_Apparel_VacsuitHelmet_Prestige" : "VGE_Apparel_Vacsuit_Prestige";
			if (defName.EndsWith("Prestige", StringComparison.Ordinal) && DefDatabase<ThingDef>.GetNamedSilentFail(prestige) != null)
				defName = prestige;
			else if (helmet)
				defName = "Apparel_VacsuitHelmet";
			else
				defName = defName == "Apparel_SpaceSuitBodyChild" ? "Apparel_VacsuitChildren" : "Apparel_Vacsuit";
		}
	}

	//nothing can be built on the old space terrain, the ships need the one of Odyssey
	[HarmonyPatch(typeof(TerrainGrid), "ExposeData")]
	public static class OldSpaceTerrain
	{
		public static void Postfix(TerrainGrid __instance)
		{
			TerrainDef oldSpace = DefDatabase<TerrainDef>.GetNamedSilentFail("EmptySpace");
			if (Scribe.mode != LoadSaveMode.LoadingVars || oldSpace == null || TerrainDefOf.Space == null)
				return;
			for (int i = 0; i < __instance.topGrid.Length; i++)
			{
				if (__instance.topGrid[i] == oldSpace)
					__instance.topGrid[i] = TerrainDefOf.Space;
				if (__instance.underGrid[i] == oldSpace)
					__instance.underGrid[i] = TerrainDefOf.Space;
			}
		}
	}

	//space maps were no vacuum maps and had no vacuum in the save, without this all rooms lose their air
	[HarmonyPatch(typeof(TemperatureVacuumSaveLoad), "ApplyLoadedDataToRegions")]
	public static class OldAir
	{
		public static void Prefix(TemperatureVacuumSaveLoad __instance, out bool __state)
		{
			__state = __instance.tempGrid != null && !__instance.inVacuum; //only with data from a save
		}
		public static void Postfix(TemperatureVacuumSaveLoad __instance, bool __state)
		{
			if (!__state || !__instance.map.IsSOS2Space())
				return;
			foreach (Room room in __instance.map.regionGrid.AllRooms)
			{
				if (!room.ExposedToSpace)
					room.Vacuum = 0f;
			}
		}
	}
}
