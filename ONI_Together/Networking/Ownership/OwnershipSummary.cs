using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Counts ownership records per player per type, and formats the "[Ownership] Summary" log line.
	/// </summary>
	/// <remarks>
	/// Pure so it can be unit tested; the caller supplies the records and a name lookup. The log line
	/// is what a two-player test reads to confirm ownership came back intact after a load, a hard sync
	/// or a reconnect, so its shape is kept stable: one "id(name): Type=n ..." block per player, owners
	/// sorted by id and types by enum value.
	/// </remarks>
	public static class OwnershipSummary
	{
		public sealed class PlayerCounts
		{
			public PlayerId Owner;
			public readonly SortedDictionary<OwnershipType, int> ByType = new SortedDictionary<OwnershipType, int>();
			public int Total;

			public int Get(OwnershipType type) => ByType.TryGetValue(type, out int n) ? n : 0;
		}

		/// <summary>Per-owner counts, sorted by owner id. Records with an invalid owner are skipped.</summary>
		public static List<PlayerCounts> Count(IEnumerable<OwnershipRecord> records)
		{
			var byOwner = new SortedDictionary<ulong, PlayerCounts>();
			if (records == null)
				return new List<PlayerCounts>();

			foreach (var record in records)
			{
				if (!record.Owner.IsValid || record.Type == OwnershipType.None)
					continue;

				if (!byOwner.TryGetValue(record.Owner.Value, out var counts))
				{
					counts = new PlayerCounts { Owner = record.Owner };
					byOwner[record.Owner.Value] = counts;
				}

				counts.ByType.TryGetValue(record.Type, out int n);
				counts.ByType[record.Type] = n + 1;
				counts.Total++;
			}

			return byOwner.Values.ToList();
		}

		/// <summary>"PrintingPod=1 Duplicant=3", or "none" for nothing.</summary>
		public static string FormatTypes(PlayerCounts counts)
		{
			if (counts == null || counts.Total == 0)
				return "none";

			return string.Join(" ", counts.ByType.Select(kv => $"{kv.Key}={kv.Value}"));
		}

		/// <summary>
		/// "[Ownership] Summary context=load total=4 players=2 | 1(Alice): PrintingPod=1 Duplicant=3 | ..."
		/// </summary>
		public static string Format(string context, IReadOnlyList<PlayerCounts> counts, Func<PlayerId, string> nameOf, string extra = null)
		{
			var sb = new StringBuilder();
			int total = counts?.Sum(c => c.Total) ?? 0;
			int players = counts?.Count ?? 0;

			sb.Append("[Ownership] Summary context=").Append(context)
				.Append(" total=").Append(total)
				.Append(" players=").Append(players);

			if (!string.IsNullOrEmpty(extra))
				sb.Append(' ').Append(extra);

			if (counts != null)
			{
				foreach (var c in counts)
				{
					string name = nameOf?.Invoke(c.Owner) ?? "?";
					sb.Append(" | ").Append(c.Owner.Value).Append('(').Append(name).Append("): ").Append(FormatTypes(c));
				}
			}

			return sb.ToString();
		}

		/// <summary>Counts for one player only, from the same records.</summary>
		public static PlayerCounts CountFor(IEnumerable<OwnershipRecord> records, PlayerId owner)
		{
			var counts = new PlayerCounts { Owner = owner };
			if (records == null)
				return counts;

			foreach (var record in records)
			{
				if (record.Owner != owner || record.Type == OwnershipType.None)
					continue;

				counts.ByType.TryGetValue(record.Type, out int n);
				counts.ByType[record.Type] = n + 1;
				counts.Total++;
			}

			return counts;
		}
	}
}
