using UnityEngine;
using Verse;

namespace RimFeast
{
	// le decor de la grande noce: une arche de fleurs au-dessus du marqueur, des petits bouquets au bord de l'allee,
	// des petales sur l'allee. il est seulement dessine, a chaque image, tant que la noce se tient: rien n'est pose sur
	// la carte, rien ne gene le passage et il n'y a rien a ranger ensuite
	public class WeddingDecor
	{
		public int caseId;
		public IntVec3 spot;
		// le tapis de petales: sa direction depuis le marqueur, sa longueur, et combien de cases il deborde de chaque cote
		// de l'axe du marqueur (0 ou 1). toujours centre sur le marqueur, comme l'arche, meme si les maries marchent a deux
		// de front sur l'axe et un seul flanc. len = 0: pas d'allee, l'arche seule
		public IntVec3 dir;
		public IntVec3 perp;
		public int len;
		public int wide;
	}

	[StaticConstructorOnStartup]
	public static class WeddingDecorDrawer
	{
		private static readonly Material Arch =
			MaterialPool.MatFrom("Things/Feast/RimFeast_WeddingArch", ShaderDatabase.Transparent);
		private static readonly Material Posy =
			MaterialPool.MatFrom("Things/Feast/RimFeast_WeddingPosy", ShaderDatabase.Transparent);
		private static readonly Material Petals =
			MaterialPool.MatFrom("Things/Feast/RimFeast_WeddingPetals", ShaderDatabase.Transparent);

		// l'arche fait 3 cases sur 2,75, vue de face quelle que soit l'allee. ses pieds tombent un peu sous le centre du marqueur
		private static readonly Vector3 ArchSize = new Vector3(3f, 1f, 2.75f);
		private const float ArchRise = 0.755f;
		private static readonly Vector3 PosySize = new Vector3(0.5f, 1f, 0.5f);
		private static readonly Vector3 PetalSize = new Vector3(1f, 1f, 1f);

		public static void Draw(WeddingDecor d)
		{
			if (d == null) return;
			float floor = AltitudeLayer.FloorEmplacement.AltitudeFor() + Altitudes.AltInc;
			float low = AltitudeLayer.BuildingOnTop.AltitudeFor() + Altitudes.AltInc;
			float high = AltitudeLayer.PawnState.AltitudeFor() + Altitudes.AltInc;

			if (d.len > 0 && d.dir.IsValid)
			{
				Vector3 perpV = d.perp.ToVector3();
				float edge = d.wide + 0.5f;
				for (int i = 1; i <= d.len; i++)
				{
					IntVec3 cell = d.spot + d.dir * i;
					for (int j = -d.wide; j <= d.wide; j++) Petal(cell + d.perp * j, floor);
					if (i % 2 == 0) continue;
					// un bouquet sur chaque bord du tapis, a cheval sur la limite des cases
					Vector3 center = cell.ToVector3Shifted();
					Plane(Posy, center - perpV * edge, low, PosySize, 0f);
					Plane(Posy, center + perpV * edge, low, PosySize, 0f);
				}
			}

			Vector3 at = d.spot.ToVector3Shifted();
			at.z += ArchRise;
			Plane(Arch, at, high, ArchSize, 0f);
		}

		// les memes petales sur chaque case, tournes d'un quart de tour selon la case pour ne pas voir le motif se repeter
		private static void Petal(IntVec3 cell, float altitude)
		{
			int turn = Gen.HashCombineInt(cell.x, cell.z) & 3;
			Plane(Petals, cell.ToVector3Shifted(), altitude, PetalSize, turn * 90f);
		}

		private static void Plane(Material mat, Vector3 pos, float altitude, Vector3 size, float angle)
		{
			pos.y = altitude;
			Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.AngleAxis(angle, Vector3.up), size), mat, 0);
		}
	}
}
