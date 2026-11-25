using HarmonyLib;
using RimWorld;
using Verse;

namespace RimFeast.HarmonyPatches
{
	// deux colons fiances depuis dix jours se marient d'eux-memes par la ceremonie du jeu de base.
	// tant que leur grande noce est annoncee au marqueur, cette ceremonie ne se lance pas: ils se marieront devant les maisons.
	// si la noce est annulee ou ne peut pas se tenir, le dossier se ferme et le jeu reprend la main
	[HarmonyPatch(typeof(VoluntarilyJoinableLordsStarter), nameof(VoluntarilyJoinableLordsStarter.TryStartMarriageCeremony))]
	internal static class Patch_LordsStarter_TryStartMarriageCeremony
	{
		private static bool Prefix(Pawn firstFiance, Pawn secondFiance, ref bool __result)
		{
			GameComponent_FeastState comp = GameComponent_FeastState.Get();
			if (comp == null || !comp.GreatWeddingBooked(firstFiance, secondFiance)) return true;
			__result = false;
			return false;
		}
	}
}
