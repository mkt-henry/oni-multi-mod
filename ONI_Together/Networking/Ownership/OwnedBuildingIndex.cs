using System.Collections.Generic;
using ONI_Together.Networking.Packets.World;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Client-side index from a building's deterministic NetId to its <see cref="OwnershipComponent"/>.
	/// </summary>
	/// <remarks>
	/// Most buildings on a client never get a NetworkIdentity, so an <see cref="OwnershipSyncPacket"/>
	/// naming one cannot be resolved through <see cref="NetworkIdentityRegistry"/>. The host keys the
	/// building by <see cref="NetIdHelper.GetDeterministicBuildingId"/>, which depends only on cell,
	/// prefab and layer, so the client can compute the same id for every building it has and match
	/// the packet here instead. Works in both orders: a packet that arrives first is claimed when the
	/// building spawns (<see cref="HasPendingSync"/>); a building that spawned first is found by
	/// <see cref="TryApply"/> when the packet arrives.
	/// </remarks>
	public static class OwnedBuildingIndex
	{
		private static readonly Dictionary<int, OwnershipComponent> _byNetId = new Dictionary<int, OwnershipComponent>();
		private static readonly Dictionary<OwnershipComponent, int> _netIdOf = new Dictionary<OwnershipComponent, int>();

		public static void Track(OwnershipComponent component)
		{
			if (component == null)
				return;

			int netId = NetIdHelper.GetDeterministicBuildingId(component.gameObject);
			if (netId == 0)
				return;

			_byNetId[netId] = component;
			_netIdOf[component] = netId;
		}

		public static void Untrack(OwnershipComponent component)
		{
			if (component == null || !_netIdOf.TryGetValue(component, out int netId))
				return;

			_netIdOf.Remove(component);
			if (_byNetId.TryGetValue(netId, out var current) && current == component)
				_byNetId.Remove(netId);
		}

		/// <summary>True when an ownership update for this building arrived before it spawned.</summary>
		public static bool HasPendingSync(OwnershipComponent component)
		{
			if (component == null)
				return false;

			int netId = NetIdHelper.GetDeterministicBuildingId(component.gameObject);
			return netId != 0 && OwnershipSyncPacket.HasPending(netId);
		}

		/// <summary>
		/// Applies a host ownership update to an already spawned building that has no NetworkIdentity yet.
		/// </summary>
		public static bool TryApply(int netId, PlayerId owner, OwnershipType type, int worldId)
		{
			if (!_byNetId.TryGetValue(netId, out var component) || component == null)
				return false;

			component.EnsureIdentity();
			return component.ApplyRemote(owner, type, worldId);
		}

		public static void Clear()
		{
			_byNetId.Clear();
			_netIdOf.Clear();
		}
	}
}
