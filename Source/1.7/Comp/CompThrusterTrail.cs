using System.Collections.Generic;
using System.Linq;
using PipeSystem;
using RimWorld;
using UnityEngine;
using VanillaGravshipExpanded;
using Verse;

namespace SaveOurShip2
{
	//The thrusters of gravships are engines of a ship too. They have no switch, no tank and need no power: astrofuel comes from the tanks of the pipe net,
	//and the electric thrusters of Vanilla Gravship Expanded chapter 2 have a battery
	[StaticConstructorOnStartup]
	public class CompThrusterTrail : CompEngineTrail
	{
		private const float EnergyPerFuel = 20f; //a full battery flies as far as this much astrofuel
		private static readonly int FlameColor = Shader.PropertyToID("_Color2");
		private static readonly MaterialPropertyBlock FlameBlock = new MaterialPropertyBlock();

		private CompResourceThruster pipe;
		private IGravshipFuelProvider battery;

		public override bool BurnsAstrofuel => pipe != null;
		public override float TankFuel => battery == null ? 0f : battery.CurrentFuel(null) / EnergyPerFuel;
		public override float TankCapacity => battery == null ? 0f : battery.MaxFuel(null) / EnergyPerFuel;
		public override PipeNet FuelNet => pipe?.PipeNet;
		public override bool ReadyForLaunch => CanFire();

		public override bool CanFire()
		{
			if (thruster.Blocked || thruster.Breakdownable.BrokenDown)
				return false;
			return battery != null ? battery.CurrentFuel(null) > 0f : pipe?.PipeNet != null && pipe.PipeNet.CurrentStored() > 1f; //pipe.HasFuel is only set by the next tick, too late right after loading
		}
		public override bool CanFire(Rot4 rot)
		{
			return rot == parent.Rotation && CanFire();
		}
		public override void UseTank(float part)
		{
			battery?.ConsumeFuelAmount(null, part * battery.CurrentFuel(null));
		}
		protected override bool Burn()
		{
			if (!CanFire())
				return false;
			if (battery != null)
				battery.ConsumeFuelAmount(null, FuelUse * EnergyPerFuel);
			else
				pipe.PipeNet.DrawAmongStorage(FuelUse);
			return true;
		}
		public override void PostSpawnSetup(bool respawningAfterLoad)
		{
			base.PostSpawnSetup(respawningAfterLoad);
			pipe = parent.GetComp<CompResourceThruster>();
			battery = thruster as IGravshipFuelProvider;
		}
		//the area that has to be free
		protected override HashSet<IntVec3> FindExhaustArea()
		{
			List<IntVec3> cells = new List<IntVec3>();
			thruster.Props.GetExclusionZone(parent.Position, parent.Rotation, ref cells);
			return cells.Where(c => c.InBounds(parent.Map)).ToHashSet();
		}
		//the flame of a gravship that takes off
		public override void PostDraw()
		{
			if (!active)
				return;
			CompProperties_GravshipThruster props = thruster.Props;
			float size = parent.def.size.x * props.flameSize;
			Vector3 pos = parent.TrueCenter() - parent.Rotation.AsIntVec3.ToVector3() * (parent.def.size.z + size) * 0.5f + parent.Rotation.AsQuat * props.flameOffsetsPerDirection[parent.Rotation.AsInt];
			pos.y = parent.DrawPos.y + 1f;
			Color color = Color.white * Mathf.Lerp(0.75f, 1f, Mathf.PerlinNoise1D(Find.TickManager.TicksGame * 0.1f + parent.thingIDNumber % 1000));
			color.a = 1f;
			FlameBlock.Clear();
			FlameBlock.SetColor(FlameColor, color);
			foreach (ShaderParameter parameter in props.flameShaderParameters)
				parameter.Apply(FlameBlock);
			GenDraw.DrawQuad(MaterialPool.MatFrom(new MaterialRequest(props.FlameShaderType.Shader) { renderQueue = 3201 }), pos, parent.Rotation.AsQuat, size, FlameBlock);
		}
	}
}
