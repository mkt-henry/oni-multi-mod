using UnityEngine;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// A stable colour per player, derived from nothing but their <see cref="PlayerId"/>.
	/// </summary>
	/// <remarks>
	/// Derived rather than assigned so every machine in the session - and every future session - paints
	/// the same player the same colour without anything having to be synchronised or saved. Only the
	/// hue varies; saturation and value are fixed so every colour stays readable on the dark UI panels.
	/// </remarks>
	public static class PlayerColors
	{
		public const float Saturation = 0.65f;
		public const float Value = 1f;

		/// <summary>Neutral grey for "nobody", so an unowned label never looks like a real player's.</summary>
		public static readonly Color Unowned = new Color(0.7f, 0.7f, 0.7f, 1f);

		/// <summary>Hue in [0, 1) for a player. Pure; same input always gives the same output.</summary>
		public static float HueFor(PlayerId player)
		{
			if (!player.IsValid)
				return 0f;

			// splitmix64 finaliser: Steam ids of friends differ only in their low bits, which a plain
			// modulo would map to neighbouring hues. Mixing spreads them over the whole wheel.
			ulong z = player.Value + 0x9E3779B97F4A7C15uL;
			z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9uL;
			z = (z ^ (z >> 27)) * 0x94D049BB133111EBuL;
			z ^= z >> 31;

			// 1024 buckets is plenty to tell people apart and keeps the result exact in a float.
			return (z % 1024uL) / 1024f;
		}

		public static Color ColorFor(PlayerId player)
		{
			if (!player.IsValid)
				return Unowned;

			var color = Color.HSVToRGB(HueFor(player), Saturation, Value);
			color.a = 1f;
			return color;
		}

		/// <summary>"RRGGBB" for use in a rich text &lt;color=#...&gt; tag.</summary>
		public static string HexFor(PlayerId player) => ColorUtility.ToHtmlStringRGB(ColorFor(player));

		/// <summary>Wraps text in this player's colour for TextMeshPro rich text.</summary>
		public static string Colorize(PlayerId player, string text) => $"<color=#{HexFor(player)}>{text}</color>";
	}
}
