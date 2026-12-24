using RimWorld;
using Verse;

namespace SaveOurShip2
{
	[DefOf]
	public class EP_DefOf
	{
		[MayRequireOdyssey]
		public static ThingDef PilotConsole;
		[MayRequire("vanillaexpanded.gravship")]
		public static ThingDef VGE_PilotCockpit;
		[MayRequire("vanillaexpanded.gravship")]
		public static ThingDef VGE_PilotBridge;
		[MayRequire("vanillaexpanded.gravship")]
		public static ThingDef VGE_CopilotConsole;
		[MayRequire("vanillaexpanded.gravship")]
		public static ThingDef VGE_Astrofuel;
		[MayRequire("vanillaexpanded.gravship")]
		public static ThingDef VGE_HiddenAstrofuelPipe;
		[MayRequire("vanillaexpanded.gravship")]
		public static ThingDef VGE_AuxiliaryAstrofuelTank;
		[MayRequire("vanillaexpanded.gravship")]
		public static DamageDef VGE_AstrofireDamage;
		[MayRequire("vanillaexpanded.gravship")]
		public static PreceptDef VGE_GravjumperLaunch;
		[MayRequire("vanillaexpanded.gravship")]
		public static PreceptDef VGE_GravhulkLaunch;

		static EP_DefOf()
		{
			DefOfHelper.EnsureInitializedInCtor(typeof(EP_DefOf));
		}
	}
}
