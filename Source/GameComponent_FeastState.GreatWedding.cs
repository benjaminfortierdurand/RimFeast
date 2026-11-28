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
		private const int AisleDelay = 1500;
		private const int AisleGiveUp = 4000;
		private const int AltarWaitMax = 4000;
		private const int DanceWaitMax = 1500;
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
		// les cases de l'allee pendant le cortege, pour en ecarter ceux qui s'y tiennent. pas sauvegarde non plus
		private HashSet<IntVec3> aisleLane;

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

		// le premier des deux arrive devant le marqueur: on appelle le toast des voeux sans attendre le toast suivant
		public void Notify_AtAltar(Pawn p)
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.wed || c.altarTick >= 0) return;
			if (p != c.spouseA && p != c.spouseB) return;
			c.altarTick = Find.TickManager.TicksGame;
			c.altarToast = true;
		}

		public bool ToastCalled(int id) => current != null && current.id == id && current.altarToast;

		// les voeux d'une grande noce sont-ils en cours sur cette carte: les maries devant le marqueur, pas encore maries
		public bool VowsUnderway(Map map) =>
			current != null && current.map == map && current.greatWedding && !current.wed && current.altarTick >= 0;

		// aux voeux les colons vont s'asseoir eux aussi, comme les invites: la salle regarde depuis sa place
		private static readonly JobGiver_SitAtFeast SitGiver = new JobGiver_SitAtFeast();

		private void SeatHall(FeastCase c)
		{
			foreach (Pawn p in Hall(c, c.spouseA, c.spouseB))
			{
				if (p.Faction != Faction.OfPlayer || p.mindState?.duty == null) continue;
				Job sit = SitGiver.TryIssueJobPackage(p, default(JobIssueParams)).Job;
				if (sit != null) p.jobs.TryTakeOrderedJob(sit, JobTag.Misc);
			}
		}

		// ce toast est-il celui des voeux: une grande noce, les maries arrives devant le marqueur et pas encore maries
		public bool VowsToast(Verse.AI.Group.Lord lord)
		{
			FeastCase c = current;
			return c != null && lord != null && c.lord == lord && c.greatWedding && !c.wed && c.altarTick >= 0
				&& CoupleStillOn(c);
		}

		// les maries restent cote a cote devant le marqueur: jusqu'aux voeux, puis jusqu'a ce que la premiere danse parte.
		// sans cela chacun retournait a sa place des la fin du cortege. si le toast ou la danse tardent trop, on les libere
		public bool KeepAtAltar(Pawn p)
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.state != FeastCase.Feasting) return false;
			if (p != c.spouseA && p != c.spouseB) return false;
			int now = Find.TickManager.TicksGame;
			if (!c.wed) return CoupleStillOn(c) && c.altarTick >= 0 && now - c.altarTick < AltarWaitMax;
			return !c.firstDanceDone && now - c.wedTick < DanceWaitMax;
		}

		// vers ou se tourne celui qui parle au marqueur (toast ou discours). avant, il regardait toujours le nord, donc le mur
		// quand le marqueur est au fond nord de la salle. il se tourne vers les maries s'ils attendent leurs voeux devant lui,
		// sinon vers la salle: la ou se trouvent le plus de convives
		public IntVec3 ToastFacing(Pawn speaker, IntVec3 cell)
		{
			IntVec3 fallback = cell + IntVec3.North;
			FeastCase c = current != null && current.spotCell == cell ? current
				: colony != null && colony.spotCell == cell ? colony : null;
			if (c?.map == null) return fallback;

			float x = 0f;
			float z = 0f;
			int n = 0;
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			if (c.greatWedding && !c.wed && a != null && b != null && a.Spawned && b.Spawned
				&& a.Position.InHorDistOf(cell, 4f) && b.Position.InHorDistOf(cell, 4f))
			{
				x = a.Position.x + b.Position.x;
				z = a.Position.z + b.Position.z;
				n = 2;
			}
			else
			{
				FeastUtility.FeastArea area = FeastUtility.FeastArea.For(cell, c.map);
				var crowd = new List<Pawn>();
				if (c.lord != null) crowd.AddRange(c.lord.ownedPawns);
				if (c.colonistLord != null && c.colonistLord != c.lord) crowd.AddRange(c.colonistLord.ownedPawns);
				foreach (Pawn p in crowd)
				{
					if (p == speaker || !p.Spawned || p.Position == cell || !area.Contains(p.Position)) continue;
					x += p.Position.x;
					z += p.Position.z;
					n++;
				}
			}
			if (n == 0) return fallback;
			float dx = x / n - cell.x;
			float dz = z / n - cell.z;
			if (Mathf.Abs(dx) < 0.3f && Mathf.Abs(dz) < 0.3f) return fallback;
			IntVec3 face = Mathf.Abs(dx) > Mathf.Abs(dz)
				? cell + (dx > 0f ? IntVec3.East : IntVec3.West)
				: cell + (dz > 0f ? IntVec3.North : IntVec3.South);
			return face.InBounds(c.map) ? face : fallback;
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

		// ou poser un cadeau pour qu'il n'encombre pas la salle: dans un stock de la colonie qui l'accepte, sinon contre un mur
		private static bool PlaceGift(FeastCase c, Thing gift, out Thing placed)
		{
			IntVec3 cell = GiftStoreCell(c.map, gift, c.spotCell);
			if (!cell.IsValid) cell = HallEdge(c);
			return GenPlace.TryPlaceThing(gift, cell, c.map, ThingPlaceMode.Near, out placed);
		}

		// le stock le plus prioritaire qui accepte l'objet, et dans celui-la la case libre la plus proche du marqueur.
		// pas StoreUtility.TryFindBestBetterStoreCellFor: sans porteur et avec un objet pas encore pose, il plante
		private static IntVec3 GiftStoreCell(Map map, Thing gift, IntVec3 from)
		{
			List<SlotGroup> groups = map.haulDestinationManager.AllGroupsListInPriorityOrder;
			IntVec3 best = IntVec3.Invalid;
			float bestDist = float.MaxValue;
			StoragePriority bestPriority = StoragePriority.Unstored;
			for (int i = 0; i < groups.Count; i++)
			{
				SlotGroup group = groups[i];
				StoragePriority priority = group.Settings.Priority;
				if (priority <= StoragePriority.Unstored || (best.IsValid && priority < bestPriority)) break;
				if (group.parent is Thing owner && owner.Faction != Faction.OfPlayer) continue;
				if (!group.Settings.AllowedToAccept(gift)) continue;
				List<IntVec3> cells = group.CellsList;
				for (int k = 0; k < cells.Count; k++)
				{
					float dist = (cells[k] - from).LengthHorizontalSquared;
					if (dist >= bestDist) continue;
					if (cells[k].Fogged(map) || !StoreUtility.IsGoodStoreCell(cells[k], map, gift, null, Faction.OfPlayer)) continue;
					best = cells[k];
					bestDist = dist;
					bestPriority = priority;
				}
			}
			return best;
		}

		// pas de stock: une case libre de la salle contre un mur, a trois cases au moins du marqueur, la plus proche de lui
		private static IntVec3 HallEdge(FeastCase c)
		{
			Map map = c.map;
			IntVec3 spot = c.spotCell;
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(spot, map);
			float reach = Mathf.Min(area.Reach(), GenRadial.MaxRadialPatternRadius - 1f);
			foreach (IntVec3 x in GenRadial.RadialCellsAround(spot, reach, false))
			{
				if (x.DistanceTo(spot) < 3f || !x.InBounds(map) || !area.Contains(x) || !x.Standable(map)) continue;
				for (int i = 0; i < 4; i++)
				{
					IntVec3 side = x + GenAdj.CardinalDirections[i];
					if (side.InBounds(map) && side.Impassable(map) && side.GetDoor(map) == null) return x;
				}
			}
			return spot;
		}

		// chaque maison vient avec son cadeau, au bareme du cadeau des visiteurs du jeu
		private void BringWeddingGifts(FeastCase c)
		{
			if (c.weddingGiftsDone) return;
			c.weddingGiftsDone = true;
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
					if (PlaceGift(c, gift, out Thing last))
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

		// le cortege attend que les invites se soient assis: il part une demi-heure de jeu apres leur arrivee.
		// si les fiances ne sont pas disponibles a ce moment-la on reessaie un temps, puis on y renonce
		private void TryStartAisle(FeastCase c)
		{
			if (!c.greatWedding || c.aisleDone || c.wed) return;
			int since = Find.TickManager.TicksGame - c.arrivedTick;
			if (since < AisleDelay) return;
			if (StartAisle(c) || since > AisleDelay + AisleGiveUp) c.aisleDone = true;
		}

		// le cortege des maries: tous deux vont au bout de l'allee, puis la remontent au pas, cote a cote, jusqu'au marqueur
		private bool StartAisle(FeastCase c)
		{
			if (!CoupleStillOn(c)) return true;
			Pawn a = c.spouseA;
			Pawn b = c.spouseB;
			if (!AbleToWed(a, c.map) || !AbleToWed(b, c.map)) return false;
			if (!FindAisle(c, a, b, out IntVec3 startA, out IntVec3 startB, out IntVec3 endA, out IntVec3 endB,
				out HashSet<IntVec3> lane))
				return true;

			Job ja = JobMaker.MakeJob(RimFeastDefOf.RimFeast_AisleJob, b, startA, endA);
			Job jb = JobMaker.MakeJob(RimFeastDefOf.RimFeast_AisleJob, a, startB, endB);
			// le trajet, l'attente du toast, les voeux et l'attente de la premiere danse
			ja.expiryInterval = jb.expiryInterval = 12000;
			ja.locomotionUrgency = jb.locomotionUrgency = LocomotionUrgency.Jog;
			if (!a.jobs.TryTakeOrderedJob(ja, JobTag.Misc)) return false;
			b.jobs.TryTakeOrderedJob(jb, JobTag.Misc);
			aisleLane = lane;
			return true;
		}

		// l'allee: la plus longue ligne droite de cases libres qui part du marqueur, large de deux cases si la salle le permet.
		// les maries partent de son bout et s'arretent devant le marqueur. une salle sans allee de cinq cases n'a pas de cortege
		private static bool FindAisle(FeastCase c, Pawn a, Pawn b, out IntVec3 startA, out IntVec3 startB,
			out IntVec3 endA, out IntVec3 endB, out HashSet<IntVec3> lane)
		{
			startA = startB = endA = endB = IntVec3.Invalid;
			lane = new HashSet<IntVec3>();
			IntVec3 spot = c.spotCell;
			if (!AisleShape(c, out IntVec3 dir, out IntVec3 side, out int len, out bool twoWide)) return false;

			if (twoWide)
			{
				endA = spot + dir;
				endB = endA + side;
				startA = spot + dir * len;
				startB = startA + side;
				for (int i = 1; i <= len; i++)
				{
					lane.Add(spot + dir * i);
					lane.Add(spot + dir * i + side);
				}
				// devant le marqueur on degage aussi l'autre flanc
				lane.Add(endA - side);
			}
			else
			{
				endA = spot + dir;
				endB = spot + dir * 2;
				startA = spot + dir * (len - 1);
				startB = spot + dir * len;
				for (int i = 1; i <= len; i++) lane.Add(spot + dir * i);
			}

			// les maries attendent hors de la salle, devant sa porte, puis entrent et remontent l'allee.
			// une salle sans porte (zone peinte en plein air, piece ouverte) garde le depart au bout de l'allee
			if (OutsideDoor(c, startA, out IntVec3 outA, out IntVec3 outB)
				&& a.CanReach(outA, PathEndMode.OnCell, Danger.Some) && b.CanReach(outB, PathEndMode.OnCell, Danger.Some))
			{
				startA = outA;
				startB = outB;
			}

			return a.CanReach(startA, PathEndMode.OnCell, Danger.Some) && b.CanReach(startB, PathEndMode.OnCell, Danger.Some)
				&& a.CanReach(endA, PathEndMode.OnCell, Danger.Some) && b.CanReach(endB, PathEndMode.OnCell, Danger.Some);
		}

		// deux cases hors de la piece du marqueur, de l'autre cote de sa porte la plus proche du bout de l'allee
		private static bool OutsideDoor(FeastCase c, IntVec3 aisleEnd, out IntVec3 first, out IntVec3 second)
		{
			first = second = IntVec3.Invalid;
			Map map = c.map;
			Room room = c.spotCell.GetRoom(map);
			if (room == null || room.PsychologicallyOutdoors || room.TouchesMapEdge) return false;

			bool Outside(IntVec3 x) => x.InBounds(map) && x.Standable(map) && x.GetDoor(map) == null && x.GetRoom(map) != room;

			IntVec3 away = IntVec3.Invalid;
			float best = float.MaxValue;
			foreach (IntVec3 cell in room.Cells)
			{
				for (int i = 0; i < 4; i++)
				{
					IntVec3 d = GenAdj.CardinalDirections[i];
					IntVec3 door = cell + d;
					if (!door.InBounds(map) || door.GetDoor(map) == null || !Outside(door + d)) continue;
					float dist = door.DistanceToSquared(aisleEnd);
					if (dist >= best) continue;
					best = dist;
					first = door + d;
					away = d;
				}
			}
			if (!first.IsValid) return false;

			// le second a cote du premier, sinon un pas derriere lui, sinon sur la meme case
			var perp = new IntVec3(away.z, 0, away.x);
			IntVec3 f = first;
			foreach (IntVec3 x in new[] { f + perp, new IntVec3(f.x - perp.x, 0, f.z - perp.z), f + away })
			{
				if (!Outside(x)) continue;
				second = x;
				break;
			}
			if (!second.IsValid) second = first;
			return true;
		}

		// la forme de l'allee, sans regarder qui peut y marcher: sa direction depuis le marqueur, son flanc, sa longueur.
		// deux cases de front si la salle le permet, sinon une file. sert au cortege et au decor
		private static bool AisleShape(FeastCase c, out IntVec3 dir, out IntVec3 side, out int len, out bool twoWide)
		{
			dir = side = IntVec3.Invalid;
			len = 0;
			twoWide = false;
			Map map = c.map;
			IntVec3 spot = c.spotCell;
			if (map == null || !spot.InBounds(map)) return false;
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(spot, map);
			bool Open(IntVec3 x) => x.InBounds(map) && x != spot && area.Contains(x) && x.Standable(map);

			foreach (IntVec3 d in GenAdj.CardinalDirections)
			{
				foreach (int sign in new[] { 1, -1 })
				{
					var s = new IntVec3(d.z * sign, 0, d.x * sign);
					int n = 0;
					while (n < 40 && Open(spot + d * (n + 1)) && Open(spot + d * (n + 1) + s)) n++;
					if (n <= len) continue;
					len = n;
					dir = d;
					side = s;
				}
			}
			if (len >= AisleMinLength)
			{
				twoWide = true;
				return true;
			}

			// pas de place pour deux de front: en file, l'un derriere l'autre
			len = 0;
			foreach (IntVec3 d in GenAdj.CardinalDirections)
			{
				int n = 0;
				while (n < 40 && Open(spot + d * (n + 1))) n++;
				if (n <= len) continue;
				len = n;
				dir = d;
				side = new IntVec3(d.z, 0, d.x);
			}
			return len >= AisleMinLength + 1;
		}

		// appele par le premier des deux quand ils sont prets au bout de l'allee: le menestrel joue, ceux qui se tiennent
		// dans l'allee s'en ecartent, et toute la salle se tourne vers eux. les maries laissent quelques secondes avant d'avancer
		public void Notify_AisleBegins(Pawn a, Pawn b)
		{
			FeastCase c = current;
			if (c == null || !c.greatWedding || c.map == null || a == null || b == null) return;
			Messages.Message("RimFeast_MessageAisle".Translate(a.LabelShortCap, b.LabelShortCap), a,
				MessageTypeDefOf.PositiveEvent, historical: false);
			CallMinstrel(c);
			FeastUtility.FeastArea area = FeastUtility.FeastArea.For(c.spotCell, c.map);
			List<Pawn> hall = Hall(c, a, b);
			var used = new HashSet<IntVec3>();
			foreach (Pawn p in hall)
				if (aisleLane == null || !aisleLane.Contains(p.Position)) used.Add(p.Position);
			foreach (Pawn p in hall)
			{
				IntVec3 cell = p.Position;
				if (aisleLane != null && aisleLane.Contains(cell))
				{
					Pawn who = p;
					IntVec3 aside = GenRadial.RadialCellsAround(cell, 6.9f, false).FirstOrFallback(
						x => x.InBounds(c.map) && x != c.spotCell && area.Contains(x) && x.Standable(c.map)
							&& !aisleLane.Contains(x) && !used.Contains(x)
							&& who.CanReach(x, PathEndMode.OnCell, Danger.Some), IntVec3.Invalid);
					if (aside.IsValid)
					{
						cell = aside;
						used.Add(aside);
					}
				}
				Job watch = JobMaker.MakeJob(RimFeastDefOf.RimFeast_WatchCoupleJob, a, cell);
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
				// pas de voeux avant le cortege
				if (!c.aisleDone || OnTheAisle(c)) return;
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
			// les cadeaux apres les voeux: poses plus tot au pied du marqueur, ils encombraient l'allee
			BringWeddingGifts(c);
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
