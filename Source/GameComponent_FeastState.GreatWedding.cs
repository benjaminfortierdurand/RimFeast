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
	// la grande noce: deux colons fiances se marient au marqueur devant toutes les maisons.
	// c'est un grand banquet (FeastCase.grand) qui porte un couple: l'invitation, l'arrivee des corteges, les verdicts et
	// le banquet rouge sont ceux du grand banquet. ce fichier ajoute l'annonce, les cadeaux de chaque maison, le cortege
	// des maries, les voeux, le cercle autour de la premiere danse et les lanternes de la fin
	public partial class GameComponent_FeastState
	{
		// les herauts partent, les maisons arrivent trois jours plus tard en fin d'apres-midi
		private const int GreatWeddingDelay = 3 * GenDate.TicksPerDay;
		private const int MaxRing = 12;
		private const int AisleMinLength = 5;
		private const int LanternShowTicks = 900;
		private static readonly Color LanternGlowColor = new Color(1f, 0.6f, 0.25f, 0.55f);

		private struct LanternShot
		{
			public int tick;
			public Vector3 at;
			public Map map;
		}

		// pas sauvegarde: un spectacle de quinze secondes
		private readonly List<LanternShot> lanternShots = new List<LanternShot>();

		// chaque couple de colons fiances present sur la carte, une seule fois
		public static List<Pair<Pawn, Pawn>> EngagedCouples(Map map)
		{
			var couples = new List<Pair<Pawn, Pawn>>();
			if (map == null) return couples;
			foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
			{
				Pawn f = p.relations?.GetFirstDirectRelationPawn(PawnRelationDefOf.Fiance);
				if (f == null || f.thingIDNumber < p.thingIDNumber) continue;
				if (!f.Spawned || f.Map != map || !f.IsFreeColonist || p.IsQuestLodger() || f.IsQuestLodger()) continue;
				couples.Add(new Pair<Pawn, Pawn>(p, f));
			}
			return couples;
		}

		// null si la grande noce peut etre annoncee. memes maisons et meme prix que le grand banquet, sans son delai d'un an
		public string GreatWeddingBlocked(Map map, out List<Faction> houses, out int cost)
		{
			houses = FeastUtility.InvitableHouses().Where(h => !HouseRefuses(h, out _))
				.OrderByDescending(h => h.PlayerGoodwill).Take(GrandMaxHouses).ToList();
			cost = houses.Sum(h => InviteCostFor(h));
			if (Busy) return "RimFeast_InviteDisabledBusy".Translate();
			if (houses.Count < GrandMinHouses) return "RimFeast_GrandNeedHouses".Translate(GrandMinHouses);
			return null;
		}

		public string GreatWeddingConfirmText(Pawn a, Pawn b, List<Faction> houses, int cost, bool planned)
		{
			TaggedString text = (planned ? "RimFeast_GreatWeddingConfirmPlanned" : "RimFeast_GreatWeddingConfirm").Translate(
				a.LabelShortCap, b.LabelShortCap, houses.Select(h => h.Name).ToCommaList(useAnd: true), cost);
			string feuds = FeudsText(houses);
			if (feuds != null) text += "\n\n" + feuds;
			return text;
		}

		public void StartGreatWedding(Map map, Thing spot, Pawn a, Pawn b, bool planned)
		{
			if (map == null || spot == null || a == null || b == null || Busy) return;
			if (GreatWeddingBlocked(map, out List<Faction> houses, out _) != null || houses.Count < 2) return;
			current = new FeastCase
			{
				id = nextId++,
				map = map,
				house = houses[0],
				spotCell = spot.Position,
				spotThing = spot,
				state = FeastCase.Invited,
				eventTick = ArrivalTick(map, GreatWeddingDelay),
				planned = planned,
				grand = true,
				houses = houses,
				guestHouse = new List<Faction>(),
				toasted = new List<Faction>(),
				leaderHouses = new List<Faction>(),
				brawlHouses = new List<Faction>(),
				proposalDone = true,
				requestRolled = true,
				greatWedding = true,
				spouseA = a,
				spouseB = b,
			};

			TaggedString body = (planned ? "RimFeast_TextGreatWeddingSentPlanned" : "RimFeast_TextGreatWeddingSent").Translate(
				a.LabelShortCap, b.LabelShortCap, houses.Count, houses.Select(h => h.Name).ToCommaList(useAnd: true));
			string eta = ArrivalEta(current);
			if (!eta.NullOrEmpty()) body += "\n\n" + eta;
			Find.LetterStack.ReceiveLetter("RimFeast_LabelGreatWeddingSent".Translate(), body,
				LetterDefOf.PositiveEvent, new TargetInfo(current.spotCell, map));
		}

		// tant que la grande noce est annoncee, la ceremonie du jeu de base ne se lance pas pour ce couple
		public bool GreatWeddingBooked(Pawn a, Pawn b)
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.wed) return false;
			return (c.spouseA == a && c.spouseB == b) || (c.spouseA == b && c.spouseB == a);
		}

		private static bool CoupleStillOn(FeastCase c)
		{
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			return a != null && b != null && !a.Dead && !b.Dead
				&& a.Faction == Faction.OfPlayer && b.Faction == Faction.OfPlayer
				&& a.relations != null && a.relations.DirectRelationExists(PawnRelationDefOf.Fiance, b);
		}

		private static bool OnTheAisle(FeastCase c) =>
			(c.spouseA?.jobs?.curDriver is JobDriver_Aisle da && !da.Arrived)
			|| (c.spouseB?.jobs?.curDriver is JobDriver_Aisle db && !db.Arrived);

		private static bool AbleToWed(Pawn p, Map map) =>
			p.Spawned && p.Map == map && !p.Drafted && FeastUtility.CanDance(p);

		// tous ceux de la salle qui peuvent lever les yeux de leur assiette, sauf les maries
		private static List<Pawn> Hall(FeastCase c, Pawn a, Pawn b)
		{
			var crowd = new List<Pawn>();
			if (c.lord != null) crowd.AddRange(c.lord.ownedPawns);
			if (c.colonistLord != null && c.colonistLord != c.lord) crowd.AddRange(c.colonistLord.ownedPawns);
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(c.spotCell, c.map);
			crowd.RemoveAll(p => p == a || p == b || !p.Spawned || p.Drafted || !area.Contains(p.Position)
				|| !FeastUtility.CanDance(p) || p.carryTracker?.CarriedThing != null
				|| (p.CurJob != null && p.CurJob.playerForced)
				|| p.jobs.curDriver is JobDriver_PlayMusicalInstrument);
			return crowd;
		}

		// chaque maison vient avec son cadeau, au bareme du cadeau des visiteurs du jeu
		private void BringWeddingGifts(FeastCase c)
		{
			if (c.map == null || c.houses == null) return;
			var lines = new List<string>();
			TargetInfo look = TargetInfo.Invalid;
			foreach (Faction h in c.houses)
			{
				if (h == null) continue;
				var parms = default(ThingSetMakerParams);
				parms.techLevel = h.def.techLevel;
				parms.totalMarketValueRange = DiplomacyTuning.VisitorGiftTotalMarketValueRangeBase
					* DiplomacyTuning.VisitorGiftTotalMarketValueFactorFromPlayerWealthCurve
						.Evaluate(c.map.wealthWatcher.WealthTotal)
					* Mathf.Lerp(0.5f, 1.5f, Mathf.InverseLerp(20f, 100f, h.PlayerGoodwill));
				List<Thing> gifts = ThingSetMakerDefOf.VisitorGift.root.Generate(parms);
				var placed = new List<string>();
				for (int i = 0; i < gifts.Count; i++)
				{
					// le nom avant la pose: une pile peut se fondre dans une autre
					string label = gifts[i].LabelCap;
					Thing gift = gifts[i];
					if (GenPlace.TryPlaceThing(gift, c.spotCell, c.map, ThingPlaceMode.Near, out Thing last))
					{
						placed.Add(label);
						if (last != null && last.Spawned) look = last;
					}
					else if (!gift.Destroyed) gift.Destroy();
				}
				if (placed.Count > 0)
					lines.Add("RimFeast_GreatWeddingGiftLine".Translate(h.Name, placed.ToCommaList()));
			}
			if (lines.Count == 0) return;
			if (!look.IsValid) look = new TargetInfo(c.spotCell, c.map);
			Find.LetterStack.ReceiveLetter("RimFeast_LabelGreatWeddingGifts".Translate(),
				"RimFeast_TextGreatWeddingGifts".Translate(lines.ToLineList("   -")),
				LetterDefOf.PositiveEvent, look);
			Note(c, ChronicleLine.Gift);
		}

		// le cortege des maries: tous deux vont au fond de la salle, puis remontent au pas jusqu'au marqueur
		private void StartAisle(FeastCase c)
		{
			if (c.aisleDone) return;
			c.aisleDone = true;
			if (!CoupleStillOn(c)) return;
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			if (!AbleToWed(a, c.map) || !AbleToWed(b, c.map)) return;
			if (!FindAisle(c, a, b, out IntVec3 startA, out IntVec3 startB, out IntVec3 endA, out IntVec3 endB)) return;

			Job ja = JobMaker.MakeJob(RimFeastDefOf.RimFeast_AisleJob, b, startA, endA);
			Job jb = JobMaker.MakeJob(RimFeastDefOf.RimFeast_AisleJob, a, startB, endB);
			ja.expiryInterval = jb.expiryInterval = 6000;
			ja.locomotionUrgency = jb.locomotionUrgency = LocomotionUrgency.Jog;
			if (!a.jobs.TryTakeOrderedJob(ja, JobTag.Misc)) return;
			b.jobs.TryTakeOrderedJob(jb, JobTag.Misc);
		}

		// l'arrivee: deux cases libres de part et d'autre du marqueur. le depart: la case libre de la salle la plus
		// loin du marqueur, et une voisine. une salle trop courte n'a pas de cortege
		private static bool FindAisle(FeastCase c, Pawn a, Pawn b, out IntVec3 startA, out IntVec3 startB,
			out IntVec3 endA, out IntVec3 endB)
		{
			startA = startB = endA = endB = IntVec3.Invalid;
			Map map = c.map;
			IntVec3 spot = c.spotCell;
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(spot, map);
			bool Open(IntVec3 x) => x.InBounds(map) && x != spot && area.Contains(x) && x.Standable(map);

			foreach (IntVec3 dir in new[] { IntVec3.East, IntVec3.North })
			{
				if (!Open(spot + dir) || !Open(spot - dir)) continue;
				endA = spot + dir;
				endB = spot - dir;
				break;
			}
			if (!endA.IsValid)
			{
				List<IntVec3> near = GenRadial.RadialCellsAround(spot, 2.9f, false).Where(Open).Take(2).ToList();
				if (near.Count < 2) return false;
				endA = near[0];
				endB = near[1];
			}
			if (!a.CanReach(endA, PathEndMode.OnCell, Danger.Some) || !b.CanReach(endB, PathEndMode.OnCell, Danger.Some))
				return false;

			IntVec3 ea = endA;
			IntVec3 eb = endB;
			float reach = Mathf.Min(area.Reach(), GenRadial.MaxRadialPatternRadius - 1f);
			foreach (IntVec3 far in GenRadial.RadialCellsAround(spot, reach, false)
				.Where(x => Open(x) && x != ea && x != eb)
				.OrderByDescending(x => x.DistanceToSquared(spot)))
			{
				if (far.DistanceTo(spot) < AisleMinLength) break;
				if (!a.CanReach(far, PathEndMode.OnCell, Danger.Some)) continue;
				IntVec3 f = far;
				IntVec3 side = GenAdj.AdjacentCells.Select(d => f + d)
					.Where(x => Open(x) && x != ea && x != eb && b.CanReach(x, PathEndMode.OnCell, Danger.Some))
					.OrderByDescending(x => x.DistanceToSquared(spot)).FirstOrFallback(IntVec3.Invalid);
				if (!side.IsValid) continue;
				startA = far;
				startB = side;
				return true;
			}
			return false;
		}

		// appele par le premier des deux qui se met en marche: la salle se tourne vers eux et le menestrel joue
		public void Notify_AisleBegins(Pawn a, Pawn b)
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.map == null || a == null || b == null) return;
			Messages.Message("RimFeast_MessageAisle".Translate(a.LabelShortCap, b.LabelShortCap), a,
				MessageTypeDefOf.PositiveEvent, historical: false);
			CallMinstrel(c);
			foreach (Pawn p in Hall(c, a, b))
			{
				Job watch = JobMaker.MakeJob(RimFeastDefOf.RimFeast_WatchCoupleJob, a, p.Position);
				watch.expiryInterval = 2500;
				p.jobs.TryTakeOrderedJob(watch, JobTag.Misc);
			}
		}

		// les voeux: a la fin du premier toast ou les deux fiances sont dans la salle et ont fini leur cortege.
		// a la fermeture du banquet (anywhere) on ne regarde plus ou ils sont
		private void TryWedColonists(FeastCase c, bool anywhere)
		{
			if (c.wed) return;
			if (!CoupleStillOn(c))
			{
				if (!c.weddingOffNoted)
				{
					c.weddingOffNoted = true;
					Note(c, ChronicleLine.Unwed, Who(c.spouseA), Who(c.spouseB));
					Messages.Message("RimFeast_MessageGreatWeddingOff".Translate(Who(c.spouseA), Who(c.spouseB)),
						new TargetInfo(c.spotCell, c.map), MessageTypeDefOf.NegativeEvent);
				}
				return;
			}
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			if (!a.Spawned || !b.Spawned || a.Map != c.map || b.Map != c.map) return;
			if (a.Downed || b.Downed || a.InMentalState || b.InMentalState) return;
			if (!anywhere)
			{
				if (OnTheAisle(c)) return;
				FeastUtility.FeastArea area = FeastUtility.FeastArea.For(c.spotCell, c.map);
				if (!area.Contains(a.Position) || !area.Contains(b.Position)) return;
			}

			c.wed = true;
			c.wedTick = Find.TickManager.TicksGame;
			MarriageCeremonyUtility.Married(a, b);
			a.needs?.mood?.thoughts?.memories?.TryGainMemory(RimFeastDefOf.RimFeast_GreatWedding, b);
			b.needs?.mood?.thoughts?.memories?.TryGainMemory(RimFeastDefOf.RimFeast_GreatWedding, a);
			if (c.colonistLord != null)
				foreach (Pawn col in c.colonistLord.ownedPawns)
					if (col != a && col != b)
						col.needs?.mood?.thoughts?.memories?.TryGainMemory(ThoughtDefOf.AttendedWedding);

			Note(c, ChronicleLine.Wed, Who(a), Who(b));
			Find.LetterStack.ReceiveLetter("RimFeast_LabelGreatWed".Translate(),
				"RimFeast_TextGreatWed".Translate(a.LabelShortCap, b.LabelShortCap, c.houses?.Count ?? 0),
				LetterDefOf.PositiveEvent, a);
		}

		// la premiere danse: les maries dansent seuls un moment, les autres font cercle autour d'eux puis le bal s'ouvre
		private void RingAround(FeastCase c, Pawn a, Pawn b)
		{
			Map map = c.map;
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(c.spotCell, map);
			bool dancing = a.CurJobDef == RimFeastDefOf.RimFeast_DanceJob && a.CurJob != null;
			IntVec3 mine = dancing ? a.CurJob.targetB.Cell : a.Position;
			IntVec3 theirs = dancing ? a.CurJob.targetC.Cell : b.Position;
			CellRect ring = CellRect.FromLimits(mine, theirs).ExpandedBy(1);
			var used = new List<IntVec3> { mine, theirs };
			int watchers = 0;
			foreach (Pawn p in Hall(c, a, b).OrderBy(x => x.Position.DistanceToSquared(mine)))
			{
				if (watchers >= MaxRing) break;
				if (!JobGiver_DanceAtFeast.Free(p)) continue;
				if (!SpectatorCellFinder.TryFindSpectatorCellFor(p, ring, map, out IntVec3 cell, SpectateRectSide.All, 1, used,
					null, (x, who, m) => area.Contains(x)))
					continue;
				Job watch = JobMaker.MakeJob(RimFeastDefOf.RimFeast_WatchCoupleJob, a, cell);
				watch.expiryInterval = 600;
				if (!p.jobs.TryTakeOrderedJob(watch, JobTag.Misc)) continue;
				used.Add(cell);
				watchers++;
			}
		}

		// la fin de la noce: une lanterne par convive et quelques-unes au marqueur, lachees sur quinze secondes
		private void SendLanterns(FeastCase c)
		{
			if (c.map == null) return;
			int now = Find.TickManager.TicksGame;
			var from = new List<Vector3>();
			if (c.lord != null)
				foreach (Pawn p in c.lord.ownedPawns)
					if (p.Spawned) from.Add(p.DrawPos);
			if (c.colonistLord != null && c.colonistLord != c.lord)
				foreach (Pawn p in c.colonistLord.ownedPawns)
					if (p.Spawned) from.Add(p.DrawPos);
			Vector3 spot = c.spotCell.ToVector3Shifted();
			for (int k = 0; k < 6; k++)
				from.Add(spot + new Vector3(Rand.Range(-1.5f, 1.5f), 0f, Rand.Range(-1.5f, 1.5f)));
			foreach (Vector3 at in from)
				lanternShots.Add(new LanternShot
				{
					tick = now + Rand.Range(0, LanternShowTicks),
					at = at + new Vector3(0f, 0f, 0.6f),
					map = c.map,
				});
			Messages.Message("RimFeast_MessageLanterns".Translate(Who(c.spouseA), Who(c.spouseB)),
				new TargetInfo(c.spotCell, c.map), MessageTypeDefOf.PositiveEvent, historical: false);
		}

		private void FireLanterns()
		{
			int now = Find.TickManager.TicksGame;
			for (int i = lanternShots.Count - 1; i >= 0; i--)
			{
				LanternShot s = lanternShots[i];
				if (s.tick > now) continue;
				lanternShots.RemoveAt(i);
				if (s.map == null || Find.CurrentMap != s.map || !s.at.ShouldSpawnMotesAt(s.map)) continue;
				float angle = Rand.Range(-14f, 14f) + 20f * Mathf.Clamp01(s.map.windManager.WindSpeed);
				float speed = Rand.Range(0.3f, 0.42f);
				float scale = Rand.Range(0.5f, 0.62f);
				ThrowLantern(RimFeastDefOf.RimFeast_LanternGlow, s, scale * 3.2f, angle, speed, LanternGlowColor, 0f);
				ThrowLantern(RimFeastDefOf.RimFeast_SkyLantern, s, scale, angle, speed, Color.white, Rand.Range(-8f, 8f));
			}
		}

		private static void ThrowLantern(FleckDef def, LanternShot s, float scale, float angle, float speed, Color color,
			float rotation)
		{
			FleckCreationData d = FleckMaker.GetDataStatic(s.at, s.map, def, scale);
			d.velocityAngle = angle;
			d.velocitySpeed = speed;
			d.instanceColor = color;
			d.rotation = rotation;
			s.map.flecks.CreateFleck(d);
		}
	}
}
