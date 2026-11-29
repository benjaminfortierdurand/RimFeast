using RimWorld;
using Verse;
using Verse.AI;

namespace RimFeast.AI
{
	public class JobGiver_SitAtFeast : ThinkNode_JobGiver
	{
		protected override Job TryGiveJob(Pawn pawn)
		{
			PawnDuty duty = pawn.mindState.duty;
			if (duty == null) return null;
			IntVec3 spot = duty.focus.Cell;
			if (!spot.IsValid || pawn.Map == null) return null;

			Thing focus = spot.GetFirstBuilding(pawn.Map);
			if (focus == null) return null;

			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(spot, pawn.Map);
			if (!FeastSeats.TryGetSeat(pawn, out IntVec3 seat, area, false))
			{
				// deja sur une chaise de la salle: on y reste. sans cela, chaque fois qu'on lui disait de s'asseoir, il visait
				// la chaise libre la plus proche du marqueur, et quand toute la salle le faisait en meme temps (les voeux
				// d'une grande noce) les invites echangeaient leurs places
				Building here = pawn.Position.GetEdifice(pawn.Map);
				bool vows = GameComponent_FeastState.Get()?.VowsUnderway(pawn.Map) ?? false;
				Thing chair = here != null && here.def.building != null && here.def.building.isSittable
					&& area.Contains(pawn.Position) && !here.IsForbidden(pawn) && !FeastSeats.ClaimedByOther(here, pawn)
					// deux pions peuvent se tenir sur la meme case: la chaise sous ses pieds est peut-etre celle d'un autre,
					// deja assis dessus. sans ce test il la demandait quand meme et le jeu refusait la reservation
					&& FeastSeats.FreeCellOn(here, pawn, out _)
					? here
					: FindChair(pawn, spot, area, vows);
				if (chair == null) return null;
				if (!FeastSeats.FreeCellOn(chair, pawn, out seat))
					seat = chair.Position;
			}

			Job job = JobMaker.MakeJob(RimFeastDefOf.RimFeast_SitAtFeastJob, focus, seat);
			Thing drink = Rand.Chance(0.4f) ? FindDrink(pawn, area) : null;
			if (drink != null)
			{
				job.targetC = drink;
				job.count = 1;
			}
			return job;
		}

		// d'ordinaire la premiere chaise libre a une table en partant du marqueur: la table se remplit par sa tete.
		// nearPawn (les voeux d'une grande noce): la plus proche de celui qui cherche, pour ne pas traverser la salle
		private static Thing FindChair(Pawn pawn, IntVec3 spot, FeastUtility.FeastArea area, bool nearPawn = false)
		{
			Thing loose = null;
			Thing claimed = null;
			Thing best = null;
			float bestDist = float.MaxValue;
			int cells = GenRadial.NumCellsInRadius(area.Reach());
			for (int i = 0; i < cells; i++)
			{
				IntVec3 c = spot + GenRadial.RadialPattern[i];
				if (!c.InBounds(pawn.Map)) continue;

				Building edifice = c.GetEdifice(pawn.Map);
				if (edifice == null || edifice.def.building == null || !edifice.def.building.isSittable) continue;
				if (!area.Contains(c)) continue;
				if (edifice.IsForbidden(pawn)) continue;
				if (!FeastSeats.FreeCellOn(edifice, pawn, out _)) continue;
				if (FeastSeats.ClaimedByOther(edifice, pawn))
				{
					if (claimed == null) claimed = edifice;
					continue;
				}

				if (BesideTable(edifice))
				{
					if (!nearPawn) return edifice;
					float dist = c.DistanceToSquared(pawn.Position);
					if (dist >= bestDist) continue;
					bestDist = dist;
					best = edifice;
					continue;
				}
				if (loose == null) loose = edifice;
			}
			return best ?? loose ?? claimed;
		}

		private static bool BesideTable(Building chair)
		{
			foreach (IntVec3 c in GenAdj.CellsAdjacentCardinal(chair))
			{
				if (!c.InBounds(chair.Map)) continue;
				Building b = c.GetEdifice(chair.Map);
				if (b != null && b.def.surfaceType == SurfaceType.Eat) return true;
			}
			return false;
		}

		private static Thing FindDrink(Pawn pawn, FeastUtility.FeastArea area)
		{
			if (pawn.DevelopmentalStage.Juvenile()) return null;
			if (pawn.IsTeetotaler()) return null;
			if (FeastUtility.DrunkennessOf(pawn) >= FeastUtility.DrinkLimitFor(pawn)) return null;
			return GenClosest.ClosestThingReachable(pawn.Position, pawn.Map,
				ThingRequest.ForGroup(ThingRequestGroup.Drug), PathEndMode.OnCell,
				TraverseParms.For(pawn), 14f,
				x => x.IngestibleNow && x.def.IsDrug
					&& x.def.ingestible != null && x.def.ingestible.drugCategory == DrugCategory.Social
					&& FeastUtility.CanDrink(pawn, x)
					&& !x.IsForbidden(pawn) && area.Contains(x.Position) && pawn.CanReserve(x));
		}
	}
}
