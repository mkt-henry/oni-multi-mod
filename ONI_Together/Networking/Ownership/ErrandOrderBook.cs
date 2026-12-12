using System;
using System.Collections.Generic;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Who ordered what, keyed by the target's <c>KPrefabID.InstanceID</c>.
	/// </summary>
	/// <remarks>
	/// InstanceID is serialised by the game and stable across save/load, which is what lets one central
	/// table remember orders on dig placers, debris, plants, critters and blueprints without adding a
	/// component to each of those prefabs. Plain data so the bookkeeping can be unit tested; the save
	/// glue is <see cref="ErrandOrderStore"/>.
	/// </remarks>
	public sealed class ErrandOrderBook
	{
		public readonly struct Entry
		{
			public readonly PlayerId Orderer;
			public readonly ErrandKind Kind;

			public Entry(PlayerId orderer, ErrandKind kind)
			{
				Orderer = orderer;
				Kind = kind;
			}
		}

		private readonly Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();

		public int Count => _entries.Count;

		/// <summary>Records an order. The latest order on a target wins.</summary>
		public bool Record(int instanceId, PlayerId orderer, ErrandKind kind)
		{
			if (instanceId < 0 || !orderer.IsValid || kind == ErrandKind.None)
				return false;

			_entries[instanceId] = new Entry(orderer, kind);
			return true;
		}

		/// <summary>Drops the order on a target, but only if it is of the given kind.</summary>
		public bool Forget(int instanceId, ErrandKind kind)
		{
			if (_entries.TryGetValue(instanceId, out var entry) && entry.Kind == kind)
				return _entries.Remove(instanceId);

			return false;
		}

		public bool TryGet(int instanceId, out Entry entry) => _entries.TryGetValue(instanceId, out entry);

		/// <summary>The orderer whose order governs a chore of <paramref name="choreTypeId"/> on this target, if any.</summary>
		public PlayerId OrdererFor(int instanceId, string choreTypeId)
		{
			if (_entries.TryGetValue(instanceId, out var entry) && ErrandRules.OrderApplies(entry.Kind, choreTypeId))
				return entry.Orderer;

			return PlayerId.None;
		}

		/// <summary>Removes entries whose target no longer exists.</summary>
		public int Prune(Func<int, bool> stillExists)
		{
			List<int> dead = null;
			foreach (var pair in _entries)
			{
				if (!stillExists(pair.Key))
					(dead ??= new List<int>()).Add(pair.Key);
			}

			if (dead == null)
				return 0;

			foreach (int id in dead)
				_entries.Remove(id);

			return dead.Count;
		}

		/// <summary>Flattens into parallel lists, the shape KSerialization stores.</summary>
		public void Export(List<int> ids, List<ulong> orderers, List<int> kinds)
		{
			ids.Clear();
			orderers.Clear();
			kinds.Clear();

			foreach (var pair in _entries)
			{
				ids.Add(pair.Key);
				orderers.Add(pair.Value.Orderer.Value);
				kinds.Add((int)pair.Value.Kind);
			}
		}

		/// <summary>Rebuilds from parallel lists. Mismatched or truncated lists load what is consistent.</summary>
		public void Import(List<int> ids, List<ulong> orderers, List<int> kinds)
		{
			_entries.Clear();
			if (ids == null || orderers == null || kinds == null)
				return;

			int count = Math.Min(ids.Count, Math.Min(orderers.Count, kinds.Count));
			for (int i = 0; i < count; i++)
				Record(ids[i], new PlayerId(orderers[i]), (ErrandKind)kinds[i]);
		}

		public void Clear() => _entries.Clear();
	}
}
