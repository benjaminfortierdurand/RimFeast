using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using RimFeast.AI;
using RimFeast.Jobs;

namespace RimFeast
{
	// la suite de la grande noce, une fois la premiere danse finie: quelqu'un prend la parole, puis le bouquet est lance.
	// tout passe par FeastCase.weddingStep, une etape a la fois, depuis la boucle du banquet (toutes les 250 ticks)
	public partial class GameComponent_FeastState
	{
		private const int ExtrasPause = 500;
		private const int SpeechTicks = 600;
		private const int TossTicks = 300;
		private const int MaxCatchers = 10;
		private const int BouquetDays = 60;
		private const float BouquetProposalFactor = 3f;
		private const float BouquetFlight = 0.6f;
		private const float PetalReach = 3.2f;
		// la rose du jeu de base. si la texture manque on lance sans rien montrer
		private const string BouquetTex = "Things/Plant/Rose/RoseA";

		// le colon qui a attrape le bouquet, et jusqu'a quand cela compte pour une demande en mariage
		private Pawn bouquetHolder;
		private int bouquetUntilTick = -1;

		private void ExposeGreatWedding()
		{
			Scribe_References.Look(ref bouquetHolder, "bouquetHolder");
			Scribe_Values.Look(ref bouquetUntilTick, "bouquetUntilTick", -1);
		}

		private Pawn BouquetHeldOn(Map map)
		{
			Pawn p = bouquetHolder;
			if (p == null) return null;
			if (p.Dead || p.Faction != Faction.OfPlayer || Find.TickManager.TicksGame > bouquetUntilTick
				|| !FeastUtility.SingleAndFree(p))
			{
				bouquetHolder = null;
				return null;
			}
			return p.Spawned && p.Map == map ? p : null;
		}

		// le decor de la noce en cours pour ce marqueur, ou null. calcule une fois par noce, pas sauvegarde: apres un
		// chargement il se recalcule tout seul. appele a chaque image par chaque marqueur visible
		private WeddingDecor decor;

		public WeddingDecor DecorFor(Thing spot)
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.spotThing != spot || c.state != FeastCase.Feasting) return null;
			if (!c.wed && !CoupleStillOn(c)) return null;
			if (decor == null || decor.caseId != c.id)
			{
				decor = new WeddingDecor { caseId = c.id, spot = c.spotCell };
				if (AisleShape(c, out IntVec3 dir, out _, out _, out _))
				{
					// le tapis est centre sur le marqueur: trois cases de large si les deux flancs sont libres sur toute
					// une longueur d'allee, sinon une seule. le cortege, lui, marche sur l'axe et un flanc
					var perp = new IntVec3(dir.z, 0, dir.x);
					int axis = OpenRun(c, dir, IntVec3.Zero);
					int both = Mathf.Min(OpenRun(c, dir, perp), OpenRun(c, dir, new IntVec3(-perp.x, 0, -perp.z)));
					decor.dir = dir;
					decor.perp = perp;
					decor.wide = both >= AisleMinLength ? 1 : 0;
					decor.len = decor.wide == 1 ? both : axis;
				}
			}
			return decor;
		}

		// combien de cases libres de suite a partir du marqueur dans cette direction, sur l'axe decale de offset.
		// l'axe lui-meme doit rester libre
		private static int OpenRun(FeastCase c, IntVec3 dir, IntVec3 offset)
		{
			Map map = c.map;
			IntVec3 spot = c.spotCell;
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(spot, map);
			bool Open(IntVec3 x) => x.InBounds(map) && x != spot && area.Contains(x) && x.Standable(map);
			int n = 0;
			while (n < 40 && Open(spot + dir * (n + 1)) && Open(spot + dir * (n + 1) + offset)) n++;
			return n;
		}

		private static bool Dancing(Pawn p) => p != null && p.CurJobDef == RimFeastDefOf.RimFeast_DanceJob;

		private static void Step(FeastCase c, int step)
		{
			c.weddingStep = step;
			c.stepTick = Find.TickManager.TicksGame;
		}

		private void TryWeddingExtras(FeastCase c)
		{
			if (!c.greatWedding || !c.wed || c.weddingStep >= 4) return;
			int now = Find.TickManager.TicksGame;
			switch (c.weddingStep)
			{
				case 0:
					// la premiere danse doit etre decidee (dansee ou abandonnee faute d'instrument) et finie
					if (!c.firstDanceDone || Dancing(c.spouseA) || Dancing(c.spouseB)) return;
					if (now - c.wedTick < ExtrasPause) return;
					StartSpeech(c);
					break;
				case 1:
					if (now - c.stepTick >= SpeechTicks) EndSpeech(c);
					break;
				case 2:
					if (now - c.stepTick >= ExtrasPause) StartToss(c);
					break;
				case 3:
					if (now - c.stepTick >= TossTicks) Toss(c);
					break;
			}
		}

		// le colon qui tient le plus aux maries va parler au marqueur, et la salle l'ecoute
		private void StartSpeech(FeastCase c)
		{
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			Pawn best = null;
			float bestScore = float.MinValue;
			if (a != null && b != null)
				foreach (Pawn p in Hall(c, a, b))
				{
					if (p.Faction != Faction.OfPlayer || !p.DevelopmentalStage.Adult() || p.relations == null) continue;
					if (!p.health.capacities.CapableOf(PawnCapacityDefOf.Talking)) continue;
					if (!p.CanReach(c.spotCell, PathEndMode.OnCell, Danger.Some)) continue;
					float score = p.relations.OpinionOf(a) + p.relations.OpinionOf(b);
					if (score <= bestScore) continue;
					bestScore = score;
					best = p;
				}
			if (best == null)
			{
				Step(c, 2);
				return;
			}

			Job job = JobMaker.MakeJob(JobDefOf.GiveSpeech, c.spotCell);
			IntVec3 face = ToastFacing(best, c.spotCell);
			job.SetTarget(TargetIndex.B, face.InBounds(c.map) && face != c.spotCell ? face : c.spotCell);
			job.speechSoundMale = SoundDefOf.Speech_Leader_Male;
			job.speechSoundFemale = SoundDefOf.Speech_Leader_Female;
			job.showSpeechBubbles = true;
			job.expiryInterval = SpeechTicks;
			if (!best.jobs.TryTakeOrderedJob(job, JobTag.Misc))
			{
				Step(c, 2);
				return;
			}
			c.speaker = best;
			Step(c, 1);
			foreach (Pawn p in Hall(c, best, null))
			{
				Job watch = JobMaker.MakeJob(RimFeastDefOf.RimFeast_WatchCoupleJob, best, p.Position);
				watch.expiryInterval = SpeechTicks;
				p.jobs.TryTakeOrderedJob(watch, JobTag.Misc);
			}
			Messages.Message("RimFeast_MessageSpeechStarts".Translate(best.LabelShortCap, a.LabelShortCap, b.LabelShortCap),
				best, MessageTypeDefOf.PositiveEvent, historical: false);
		}

		// bon discours ou gaffe: la competence sociale aide, l'alcool dessert
		private void EndSpeech(FeastCase c)
		{
			Pawn p = c.speaker;
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			Step(c, 2);
			if (p == null || p.Dead || !p.Spawned || a == null || b == null) return;
			int social = p.skills?.GetSkill(SkillDefOf.Social)?.Level ?? 0;
			float chance = Mathf.Clamp(0.4f + 0.03f * social - 0.6f * FeastUtility.DrunkennessOf(p), 0.1f, 0.95f);
			if (Rand.Chance(chance))
			{
				var crowd = new List<Pawn> { a, b };
				if (c.colonistLord != null) crowd.AddRange(c.colonistLord.ownedPawns.Where(x => x != a && x != b));
				foreach (Pawn x in crowd) GiveSpeechThought(x, 1);
				Note(c, ChronicleLine.Speech, Who(p));
				Messages.Message("RimFeast_MessageSpeechGood".Translate(p.LabelShortCap), p,
					MessageTypeDefOf.PositiveEvent, historical: false);
			}
			else
			{
				GiveSpeechThought(a, 0);
				GiveSpeechThought(b, 0);
				Note(c, ChronicleLine.SpeechBad, Who(p));
				Messages.Message("RimFeast_MessageSpeechBad".Translate(p.LabelShortCap, a.LabelShortCap, b.LabelShortCap), p,
					MessageTypeDefOf.NegativeEvent, historical: false);
			}
		}

		private static void GiveSpeechThought(Pawn p, int stage)
		{
			MemoryThoughtHandler memories = p?.needs?.mood?.thoughts?.memories;
			if (memories == null) return;
			var thought = (Thought_Memory)ThoughtMaker.MakeThought(RimFeastDefOf.RimFeast_WeddingSpeech);
			thought.SetForcedStage(stage);
			memories.TryGainMemory(thought);
		}

		// un des maries se prepare a lancer, les celibataires de la salle viennent se placer autour
		private void StartToss(FeastCase c)
		{
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			Pawn thrower = a != null && AbleToWed(a, c.map) ? a : b != null && AbleToWed(b, c.map) ? b : null;
			if (thrower == null)
			{
				Step(c, 4);
				return;
			}
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(c.spotCell, c.map);
			List<Pawn> singles = Hall(c, a, b)
				.Where(p => p.DevelopmentalStage.Adult() && FeastUtility.SingleAndFree(p)).ToList();

			CellRect ring = CellRect.SingleCell(thrower.Position).ExpandedBy(1);
			var used = new List<IntVec3> { thrower.Position };
			int ready = 0;
			foreach (Pawn p in singles.OrderBy(x => x.Position.DistanceToSquared(thrower.Position)))
			{
				if (ready >= MaxCatchers) break;
				if (!SpectatorCellFinder.TryFindSpectatorCellFor(p, ring, c.map, out IntVec3 cell, SpectateRectSide.All, 1,
					used, null, (x, who, m) => area.Contains(x)))
					continue;
				Job watch = JobMaker.MakeJob(RimFeastDefOf.RimFeast_WatchCoupleJob, thrower, cell);
				watch.expiryInterval = TossTicks + 200;
				if (!p.jobs.TryTakeOrderedJob(watch, JobTag.Misc)) continue;
				used.Add(cell);
				ready++;
			}
			if (ready == 0)
			{
				Step(c, 4);
				return;
			}

			Job stand = JobMaker.MakeJob(JobDefOf.Wait);
			stand.expiryInterval = TossTicks + 120;
			thrower.jobs.TryTakeOrderedJob(stand, JobTag.Misc);
			c.tosser = thrower;
			Step(c, 3);
			Messages.Message("RimFeast_MessageTossStarts".Translate(thrower.LabelShortCap), thrower,
				MessageTypeDefOf.PositiveEvent, historical: false);
		}

		// le lancer: un de ceux qui sont venus se placer l'attrape. si c'est un colon, il a plus de chances d'etre demande
		// en mariage aux prochains banquets
		private void Toss(FeastCase c)
		{
			Step(c, 4);
			Pawn thrower = c.tosser;
			if (thrower == null || !thrower.Spawned || c.map == null) return;
			var crowd = new List<Pawn>();
			if (c.lord != null) crowd.AddRange(c.lord.ownedPawns);
			if (c.colonistLord != null && c.colonistLord != c.lord) crowd.AddRange(c.colonistLord.ownedPawns);
			List<Pawn> ready = crowd.Where(p => p.Spawned && p.CurJob != null
				&& p.CurJob.def == RimFeastDefOf.RimFeast_WatchCoupleJob && p.CurJob.targetA.Thing == thrower
				&& p.Position.InHorDistOf(thrower.Position, 9f)).ToList();
			if (ready.Count == 0) return;

			Pawn catcher = ready.RandomElement();
			ThrowBouquet(thrower, catcher);
			Note(c, ChronicleLine.Bouquet, Who(catcher));
			bool ours = catcher.Faction == Faction.OfPlayer;
			if (ours)
			{
				catcher.needs?.mood?.thoughts?.memories?.TryGainMemory(RimFeastDefOf.RimFeast_CaughtBouquet);
				bouquetHolder = catcher;
				bouquetUntilTick = Find.TickManager.TicksGame + BouquetDays * GenDate.TicksPerDay;
			}
			Messages.Message((ours ? "RimFeast_MessageBouquetOurs" : "RimFeast_MessageBouquet").Translate(catcher.LabelShortCap),
				catcher, MessageTypeDefOf.PositiveEvent, historical: false);
		}

		private static readonly Color[] PetalColors =
		{
			new Color(1f, 0.72f, 0.8f), new Color(1f, 0.97f, 0.94f), new Color(0.92f, 0.32f, 0.3f),
		};

		// pendant que les maries remontent l'allee, ceux qui les regardent leur lancent des petales quand ils passent
		// a leur portee. appele toutes les 8 ticks tant que l'allee est connue
		private void ThrowPetals()
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.map == null || c.altarTick >= 0)
			{
				aisleLane = null;
				return;
			}
			if (Find.CurrentMap != c.map) return;
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			bool aWalks = a != null && a.Spawned && a.jobs?.curDriver is JobDriver_Aisle da && da.Walking;
			bool bWalks = b != null && b.Spawned && b.jobs?.curDriver is JobDriver_Aisle db && db.Walking;
			if (!aWalks && !bWalks) return;

			var crowd = new List<Pawn>();
			if (c.lord != null) crowd.AddRange(c.lord.ownedPawns);
			if (c.colonistLord != null && c.colonistLord != c.lord) crowd.AddRange(c.colonistLord.ownedPawns);
			foreach (Pawn p in crowd)
			{
				if (!p.Spawned || p.CurJobDef != RimFeastDefOf.RimFeast_WatchCoupleJob || !Rand.Chance(0.5f)) continue;
				Pawn near = null;
				if (aWalks && p.Position.InHorDistOf(a.Position, PetalReach)) near = a;
				else if (bWalks && p.Position.InHorDistOf(b.Position, PetalReach)) near = b;
				if (near == null) continue;
				Vector3 from = p.DrawPos + new Vector3(0f, 0f, 0.3f);
				if (!from.ShouldSpawnMotesAt(c.map)) continue;
				Vector3 way = near.DrawPos - from;
				way.y = 0f;
				for (int k = 0; k < 2; k++)
				{
					FleckCreationData data = FleckMaker.GetDataStatic(from, c.map, RimFeastDefOf.RimFeast_Petal,
						Rand.Range(0.22f, 0.34f));
					data.rotation = Rand.Range(0f, 360f);
					data.rotationRate = Rand.Range(-240f, 240f);
					data.velocityAngle = way.AngleFlat() + Rand.Range(-22f, 22f);
					data.velocitySpeed = Mathf.Max(0.8f, way.magnitude) * Rand.Range(0.7f, 1.1f);
					data.instanceColor = PetalColors.RandomElement();
					c.map.flecks.CreateFleck(data);
				}
			}
		}

		private static void ThrowBouquet(Pawn from, Pawn to)
		{
			Map map = from.Map;
			if (map == null || Find.CurrentMap != map) return;
			if (ContentFinder<Texture2D>.Get(BouquetTex, false) == null) return;
			Vector3 start = from.DrawPos + new Vector3(0f, 0f, 0.5f);
			if (!start.ShouldSpawnMotesAt(map)) return;
			Vector3 way = to.DrawPos - start;
			way.y = 0f;
			FleckCreationData data = FleckMaker.GetDataStatic(start, map, RimFeastDefOf.RimFeast_Bouquet, 0.9f);
			data.velocityAngle = way.AngleFlat();
			data.velocitySpeed = way.magnitude / BouquetFlight;
			data.rotationRate = 540f;
			map.flecks.CreateFleck(data);
		}
	}
}
