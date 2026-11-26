using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimFeast.Jobs
{
	// le cortege de la grande noce: chaque fiance va au fond de la salle, y attend l'autre, puis tous deux remontent au pas
	// jusqu'au marqueur et s'y font face. A = l'autre fiance, B = la case de depart, C = la case d'arrivee
	public class JobDriver_Aisle : JobDriver
	{
		private const TargetIndex PartnerInd = TargetIndex.A;
		private const TargetIndex StartInd = TargetIndex.B;
		private const TargetIndex EndInd = TargetIndex.C;
		private const int WaitMax = 1500;
		private const int StandTicks = 300;
		private const int ClearTicks = 300;

		private bool atStart;
		private bool called;
		private bool arrived;
		private int waitFrom = -1;
		private int arrivedTick = -1;

		public bool Arrived => arrived;

		// en marche dans l'allee: c'est le moment ou la salle lance des petales
		private bool onTheWay;

		public bool Walking => onTheWay && !arrived;

		private Pawn Partner => job.GetTarget(PartnerInd).Pawn;

		private JobDriver_Aisle Theirs => Partner?.jobs?.curDriver as JobDriver_Aisle;

		public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

		public override void ExposeData()
		{
			base.ExposeData();
			Scribe_Values.Look(ref atStart, "atStart");
			Scribe_Values.Look(ref called, "called");
			Scribe_Values.Look(ref onTheWay, "onTheWay");
			Scribe_Values.Look(ref arrived, "arrived");
			Scribe_Values.Look(ref waitFrom, "waitFrom", -1);
			Scribe_Values.Look(ref arrivedTick, "arrivedTick", -1);
		}

		private void FacePartner()
		{
			Pawn other = Partner;
			if (other != null && other.Spawned && other.Position != pawn.Position)
				pawn.rotationTracker.FaceCell(other.Position);
		}

		protected override IEnumerable<Toil> MakeNewToils()
		{
			this.FailOn(() => Partner == null || Partner.Dead || !Partner.Spawned || Partner.Downed
				|| Partner.InMentalState);
			yield return Toils_Goto.GotoCell(StartInd, PathEndMode.OnCell);

			// on attend l'autre au fond de la salle. s'il ne vient pas, on remonte seul
			Toil wait = ToilMaker.MakeToil("AisleWait");
			wait.initAction = delegate
			{
				atStart = true;
				waitFrom = Find.TickManager.TicksGame;
				pawn.pather.StopDead();
			};
			wait.tickIntervalAction = delegate(int delta)
			{
				FacePartner();
				JobDriver_Aisle theirs = Theirs;
				if ((theirs != null && theirs.atStart) || Find.TickManager.TicksGame - waitFrom > WaitMax)
					ReadyForNextToil();
			};
			wait.handlingFacing = true;
			wait.defaultCompleteMode = ToilCompleteMode.Never;
			yield return wait;

			// tous deux prets, tournes vers le marqueur: le temps que la salle se leve et que l'allee se vide
			Toil ready = ToilMaker.MakeToil("AisleReady");
			ready.initAction = delegate
			{
				// un seul des deux previent la salle
				JobDriver_Aisle theirs = Theirs;
				bool first = theirs == null || !theirs.called;
				called = true;
				pawn.pather.StopDead();
				IntVec3 end = job.GetTarget(EndInd).Cell;
				if (end != pawn.Position) pawn.rotationTracker.FaceCell(end);
				if (first) GameComponent_FeastState.Get()?.Notify_AisleBegins(pawn, Partner);
			};
			ready.handlingFacing = true;
			ready.defaultCompleteMode = ToilCompleteMode.Delay;
			ready.defaultDuration = ClearTicks;
			yield return ready;

			Toil walk = Toils_Goto.GotoCell(EndInd, PathEndMode.OnCell);
			walk.AddPreInitAction(delegate
			{
				job.locomotionUrgency = LocomotionUrgency.Walk;
				onTheWay = true;
			});
			yield return walk;

			// devant le marqueur, face a face: jusqu'aux voeux, puis jusqu'a la premiere danse (qui remplace cette tache)
			Toil stand = ToilMaker.MakeToil("AisleStand");
			stand.initAction = delegate
			{
				arrived = true;
				arrivedTick = Find.TickManager.TicksGame;
				pawn.pather.StopDead();
				GameComponent_FeastState.Get()?.Notify_AtAltar(pawn);
			};
			stand.tickIntervalAction = delegate(int delta)
			{
				FacePartner();
				if (Find.TickManager.TicksGame - arrivedTick < StandTicks) return;
				GameComponent_FeastState comp = GameComponent_FeastState.Get();
				if (comp == null || !comp.KeepAtAltar(pawn)) ReadyForNextToil();
			};
			stand.handlingFacing = true;
			stand.defaultCompleteMode = ToilCompleteMode.Never;
			yield return stand;
		}
	}

	// la salle regarde les maries. pendant le cortege chacun reste a sa place et se tourne vers eux, a la premiere danse
	// on vient faire cercle. A = celui qu'on regarde, B = la case ou se tenir
	public class JobDriver_WatchCouple : JobDriver
	{
		private const TargetIndex WhoInd = TargetIndex.A;
		private const TargetIndex CellInd = TargetIndex.B;

		public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

		private bool StillOn
		{
			get
			{
				Pawn who = job.GetTarget(WhoInd).Pawn;
				if (who == null || !who.Spawned || who.Map != pawn.Map) return false;
				// le cortege, la premiere danse, le discours, et celui qui s'apprete a lancer le bouquet
				JobDef cur = who.CurJobDef;
				return who.jobs?.curDriver is JobDriver_Aisle || cur == RimFeastDefOf.RimFeast_DanceJob
					|| cur == JobDefOf.GiveSpeech || cur == JobDefOf.Wait;
			}
		}

		protected override IEnumerable<Toil> MakeNewToils()
		{
			yield return Toils_Goto.GotoCell(CellInd, PathEndMode.OnCell);

			Toil watch = ToilMaker.MakeToil("WatchCouple");
			watch.initAction = delegate { pawn.pather.StopDead(); };
			watch.tickIntervalAction = delegate(int delta)
			{
				Pawn who = job.GetTarget(WhoInd).Pawn;
				if (who != null && who.Spawned && who.Position != pawn.Position)
					pawn.rotationTracker.FaceCell(who.Position);
				// ceux qui regardent recoivent leur tache un instant avant ou apres les maries: on laisse deux secondes
				if (!StillOn && Find.TickManager.TicksGame - startTick > 120) ReadyForNextToil();
				pawn.needs?.joy?.GainJoy(delta * 0.36f / 2500f, JoyKindDefOf.Social);
			};
			watch.handlingFacing = true;
			watch.defaultCompleteMode = ToilCompleteMode.Never;
			watch.socialMode = RandomSocialMode.SuperActive;
			yield return watch;
		}
	}
}
