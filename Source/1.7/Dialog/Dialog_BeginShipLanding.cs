using RimWorld;
using UnityEngine;
using Verse;

namespace SaveOurShip2
{
	//the dialog of the launch ritual with the texts for a landing. Everyone is on the ship already, so there is no question about who has to board or leave
	public class Dialog_BeginShipLanding : Dialog_BeginGravshipLaunch
	{
		private readonly Building_ShipBridge bridge;

		public Dialog_BeginShipLanding(Dialog_BeginGravshipLaunch launch) : base(launch.ritualLabel, launch.ritual, launch.target, launch.map, launch.action, launch.organizer, launch.obligation, launch.filter, launch.okButtonText)
		{
			bridge = (Building_ShipBridge)launch.target.Thing;
			forceVisitorsToLeave = false;
			boardColonyAnimals = false;
			boardColonyMechs = false;
		}

		public override TaggedString HeaderLabel => "SoS.LandingRitual".Translate();
		public override TaggedString DescriptionLabel => "SoS.LandingRitualDesc".Translate(bridge.Ship.Name, bridge.mapComp.MoveToMap?.Parent.LabelCap ?? "");
		public override TaggedString OkButtonLabel => "SoS.LandingRitualBegin".Translate();
		public override Texture2D Icon => ContentFinder<Texture2D>.Get("UI/Land_Ship");

		//without the checkboxes of the launch dialog
		public override void DoRightColumn(ref RectDivider layout)
		{
			DrawTargetLocation(layout.NewRow(TargetIconSize, VerticalJustification.Bottom, 28f));
			DoRoleSelection(ref layout);
			DrawQualityFactors(layout.NewCol(402f));
		}
	}
}
