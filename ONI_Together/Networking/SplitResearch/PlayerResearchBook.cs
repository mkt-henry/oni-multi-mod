using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using ONI_Together.Networking.Ownership;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// Research for every player whose research is not the one currently loaded into Research.Instance.
	/// </summary>
	/// <remarks>
	/// Exactly one player's research lives in vanilla Research at any time - on the host the host's,
	/// on a client that client's - so the game's own UI, save data and tech checks keep working for
	/// the person at the keyboard. Everyone else is kept here.
	/// </remarks>
	public sealed class PlayerResearchBook
	{
		private readonly Dictionary<PlayerId, PlayerResearchState> _states = new Dictionary<PlayerId, PlayerResearchState>();

		public IEnumerable<PlayerId> Players => _states.Keys;

		public int Count => _states.Count;

		public bool TryGet(PlayerId player, out PlayerResearchState state) => _states.TryGetValue(player, out state);

		public PlayerResearchState GetOrCreate(PlayerId player)
		{
			if (!_states.TryGetValue(player, out var state))
			{
				state = new PlayerResearchState();
				_states[player] = state;
			}

			return state;
		}

		public void Set(PlayerId player, PlayerResearchState state)
		{
			if (!player.IsValid)
				return;

			_states[player] = state ?? new PlayerResearchState();
		}

		public bool Remove(PlayerId player) => _states.Remove(player);

		public void Clear() => _states.Clear();

		/// <summary>One encoded record per player, for the save.</summary>
		public List<string> Encode()
		{
			var records = new List<string>(_states.Count);
			foreach (var pair in _states.OrderBy(p => p.Key.Value))
				records.Add(PlayerResearchCodec.Encode(pair.Key, pair.Value));

			return records;
		}

		/// <summary>Replaces the contents with decoded records. Malformed records are skipped and counted.</summary>
		public int Decode(IEnumerable<string> records)
		{
			_states.Clear();
			int rejected = 0;
			if (records == null)
				return 0;

			foreach (var record in records)
			{
				if (PlayerResearchCodec.TryDecode(record, out var player, out var state) && player.IsValid)
					_states[player] = state;
				else
					rejected++;
			}

			return rejected;
		}
	}

	/// <summary>
	/// Text form of one player's research, used both in the save and on the wire.
	/// </summary>
	/// <remarks>
	/// A flat string rather than nested KSerialization types so the save format does not depend on
	/// how KSerialization handles dictionaries of lists, and so the same tested code carries the
	/// state to clients. Tech and research type ids are plain identifiers, so the separators below
	/// never occur inside them.
	/// <para>
	/// Layout: <c>v1|player|queue|completed|progress</c>, lists comma separated, progress as
	/// <c>tech:type=points;type=points,tech:...</c>.
	/// </para>
	/// </remarks>
	public static class PlayerResearchCodec
	{
		private const string Version = "v1";

		public static string Encode(PlayerId player, PlayerResearchState state)
		{
			var sb = new StringBuilder(256);
			sb.Append(Version).Append('|')
			  .Append(player.Value.ToString(CultureInfo.InvariantCulture)).Append('|')
			  .Append(string.Join(",", state.Queue)).Append('|')
			  .Append(string.Join(",", state.Completed.OrderBy(id => id, System.StringComparer.Ordinal))).Append('|');

			bool firstTech = true;
			foreach (var techId in state.TechsWithProgress.OrderBy(id => id, System.StringComparer.Ordinal))
			{
				var entries = state.GetProgress(techId).Where(p => p.Value != 0f).OrderBy(p => p.Key, System.StringComparer.Ordinal).ToList();
				if (entries.Count == 0)
					continue;

				if (!firstTech)
					sb.Append(',');
				firstTech = false;

				sb.Append(techId).Append(':');
				for (int i = 0; i < entries.Count; i++)
				{
					if (i > 0)
						sb.Append(';');
					sb.Append(entries[i].Key).Append('=').Append(entries[i].Value.ToString("R", CultureInfo.InvariantCulture));
				}
			}

			return sb.ToString();
		}

		public static bool TryDecode(string record, out PlayerId player, out PlayerResearchState state)
		{
			player = PlayerId.None;
			state = null;

			if (string.IsNullOrEmpty(record))
				return false;

			var parts = record.Split('|');
			if (parts.Length != 5 || parts[0] != Version)
				return false;

			if (!ulong.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
				return false;

			var result = new PlayerResearchState();
			result.SetQueue(SplitList(parts[2]));

			foreach (var techId in SplitList(parts[3]))
				result.MarkComplete(techId);

			foreach (var techEntry in SplitList(parts[4]))
			{
				int colon = techEntry.IndexOf(':');
				if (colon <= 0)
					return false;

				var techId = techEntry.Substring(0, colon);
				foreach (var typeEntry in techEntry.Substring(colon + 1).Split(';'))
				{
					int eq = typeEntry.IndexOf('=');
					if (eq <= 0)
						return false;

					if (!float.TryParse(typeEntry.Substring(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var points))
						return false;

					result.SetPoints(techId, typeEntry.Substring(0, eq), points);
				}
			}

			player = new PlayerId(id);
			state = result;
			return true;
		}

		private static IEnumerable<string> SplitList(string list)
		{
			if (string.IsNullOrEmpty(list))
				return Enumerable.Empty<string>();

			return list.Split(',').Where(s => s.Length > 0);
		}
	}
}
