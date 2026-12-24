using System;
using UnityEngine;
using Verse;
using RimWorld;
using System.Collections.Generic;
using RimWorld.BaseGen;
using PipeSystem;

namespace SaveOurShip2
{
	public class SymbolResolver_Ship_Pregen_New : SymbolResolver
	{
		private struct SpawnDescriptor
		{
			public IntVec3 offset;
			public Rot4 rot;

			public SpawnDescriptor(IntVec3 offset, Rot4 rot)
			{
				this.offset = offset;
				this.rot = rot;
			}
		}

		public override void Resolve(ResolveParams rp)
		{
			List<Building> cores = new List<Building>();
			HashSet<PipeNet> filledPipeNets = new HashSet<PipeNet>();
			try { ShipInteriorMod2.GenerateShip(DefDatabase<ShipDef>.GetNamed("CharlonWhitestone"), BaseGen.globalSettings.map, null, Faction.OfPlayer, null, out cores, false, true); } catch (Exception e) { Log.Error(e.ToString()); }
			foreach(Thing thing in BaseGen.globalSettings.map.listerThings.ThingsInGroup(ThingRequestGroup.Refuelable))
			{
				((ThingWithComps)thing).TryGetComp<CompRefuelable>().Refuel(9999);
				CompRefillWithPipes pipeComp = thing.TryGetComp<CompRefillWithPipes>();
				if (pipeComp != null && filledPipeNets.Add(pipeComp.PipeNet))
				{
					foreach (CompResourceStorage storage in pipeComp.PipeNet.storages)
						storage.AddResource(9999);
				}
			}
			cores.FirstOrFallback().TryGetComp<CompBuildingConsciousness>().AIName = "Charlon Whitestone";
		}
	}
}
