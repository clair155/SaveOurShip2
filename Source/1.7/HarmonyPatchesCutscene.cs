using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	//takeoff and landing scenes of ships that are bigger than the game expects

	//The game zooms out until the whole height of the ship is on the screen, and the camera rises with the zoom. It can only see 65.5 down,
	//so from about 100 cells (north to south) on first the ground, then the buildings and at last the ship itself were gone
	[HarmonyPatch(typeof(CameraDriver), "ApplyPositionToGameObject")]
	public static class KeepGroundInSight
	{
		private const float MaxHeight = 65f; //the height at the widest normal zoom

		public static void Postfix(CameraDriver __instance)
		{
			if (__instance.gameObject == null) //the game checks this too, the call can come after a scene change
				return;
			Camera camera = __instance.MyCamera;
			if (camera == null)
				return;
			Vector3 position = camera.transform.position;
			if (position.y <= MaxHeight)
				return;
			position.y = MaxHeight; //the camera is orthographic, the height changes nothing in the picture
			camera.transform.position = position;
		}
	}

	//The picture of the ground under a landing ship used the bounds of the last ship picture, map sections and things outside of the view were missing in it
	[HarmonyPatch(typeof(GravshipCapturer), "BeginTerrainRender")]
	public static class DrawWholeLandingArea
	{
		public static void Prefix(CellRect landingBounds)
		{
			GravshipCapturer.GravshipCaptureBounds = landingBounds;
		}
	}
}
