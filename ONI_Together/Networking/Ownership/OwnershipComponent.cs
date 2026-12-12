using KSerialization;
using ONI_Together.DebugTools;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Packets.Architecture;
using Shared.Profiling;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Persists which player owns the object this is attached to, and keeps
	/// <see cref="OwnershipRegistry.Instance"/> in step with it.
	/// </summary>
	/// <remarks>
	/// The component, not the registry, is the source of truth. Writing ownership into the save through
	/// KSerialization means it survives save/load, rejoin and hard sync without any separate metadata
	/// file to keep in agreement - a hard sync ships the host's save, so the client rebuilds the same
	/// ownership from the same bytes.
	/// <para>
	/// Requires a <see cref="NetworkIdentity"/> on the same object, since ownership is keyed by NetId.
	/// </para>
	/// </remarks>
	[SerializationConfig(MemberSerialization.OptIn)]
	public class OwnershipComponent : KMonoBehaviour
	{
		[Serialize]
		public ulong OwnerId;

		/// <summary>
		/// Stored as the underlying byte rather than the enum so a future rename of a member cannot
		/// change what old saves deserialise to.
		/// </summary>
		[Serialize]
		public byte OwnedTypeRaw;

		[Serialize]
		public int WorldId;

		public PlayerId Owner => new PlayerId(OwnerId);

		public OwnershipType OwnedType => (OwnershipType)OwnedTypeRaw;

		public bool HasOwner => Owner.IsValid && OwnedType != OwnershipType.None;

		public override void OnSpawn()
		{
			using var _ = Profiler.Scope();

			base.OnSpawn();

			// Buildings carry this component from their prefab (see BuildingOwnershipPatches) but only
			// get a NetworkIdentity on demand. An owned one needs it before it can be keyed by NetId.
			if (GetComponent<BuildingComplete>() != null)
			{
				if (MultiplayerSession.IsClient)
					OwnedBuildingIndex.Track(this);

				if (HasOwner || (MultiplayerSession.IsClient && OwnedBuildingIndex.HasPendingSync(this)))
					EnsureIdentity();
			}

			// Ownership the host decided may have arrived before this object existed - see
			// OwnershipSyncPacket. Claim it now, in preference to whatever was serialised, because it
			// is the more recent statement of who owns this.
			if (TryGetNetId(out int pendingNetId)
				&& Packets.World.OwnershipSyncPacket.TryTakePending(pendingNetId, out var queuedOwner, out var queuedType, out int queuedWorld))
			{
				ApplyRemote(queuedOwner, queuedType, queuedWorld);
				return;
			}

			// Nothing to restore on a freshly placed object; Assign will register it when ownership is set.
			if (!HasOwner)
				return;

			// Reported from here rather than from whatever patched the owning object into existence.
			// This runs on host and client alike, and always after deserialisation, so it is the only
			// place that can say "this came back from the save" and be right about it.
			PublishToRegistry("restore");
		}

		/// <summary>
		/// Sets the owner and records it. This is the only way ownership should be established.
		/// </summary>
		/// <remarks>
		/// Callers are responsible for having decided that the change is legitimate - this does not
		/// perform a permission check, it is the thing permission checks will later guard.
		/// </remarks>
		public bool Assign(PlayerId owner, OwnershipType type, int worldId)
		{
			using var _ = Profiler.Scope();

			OwnerId = owner.Value;
			OwnedTypeRaw = (byte)type;
			WorldId = worldId;

			bool registered = PublishToRegistry("assign");

			// Tell the clients. Only meaningful for things decided mid session - anything that was
			// already in the world when the client received the save arrives owned without this.
			if (registered && MultiplayerSession.IsHostInSession && TryGetNetId(out int netId))
			{
				PacketSender.SendToAllClients(new Packets.World.OwnershipSyncPacket
				{
					NetId = netId,
					OwnerId = OwnerId,
					OwnedType = OwnedTypeRaw,
					WorldId = WorldId,
				});
			}

			return registered;
		}

		/// <summary>
		/// Applies ownership the host decided, without announcing it again.
		/// </summary>
		/// <remarks>
		/// Separate from <see cref="Assign"/> precisely so that receiving an update cannot be mistaken
		/// for making one, which would bounce the packet back and forth.
		/// </remarks>
		public bool ApplyRemote(PlayerId owner, OwnershipType type, int worldId)
		{
			using var _ = Profiler.Scope();

			OwnerId = owner.Value;
			OwnedTypeRaw = (byte)type;
			WorldId = worldId;

			return PublishToRegistry("sync");
		}

		/// <summary>Clears ownership, leaving the object unowned.</summary>
		public void Revoke()
		{
			using var _ = Profiler.Scope();

			if (TryGetNetId(out int netId))
				OwnershipRegistry.Instance.Remove(netId);

			OwnerId = PlayerId.None.Value;
			OwnedTypeRaw = (byte)OwnershipType.None;
		}

		/// <summary>
		/// Moves this object's registry entry after its NetId changed underneath it.
		/// </summary>
		/// <remarks>
		/// The registry is keyed by NetId, so an object that is re-identified after it published (a
		/// printing pod - see PodImmigrationService.AssignPodNetId) would otherwise stay listed under
		/// the old id, and permission checks against the new id would find it unowned.
		/// </remarks>
		public void RekeyRegistry(int previousNetId)
		{
			using var _ = Profiler.Scope();

			if (previousNetId != 0)
				OwnershipRegistry.Instance.Remove(previousNetId);

			if (HasOwner)
				PublishToRegistry("rekey");
		}

		public override void OnCleanUp()
		{
			using var _ = Profiler.Scope();

			// Drop the index entry but leave the serialised fields alone: the object may be being
			// unloaded rather than destroyed, and it has to come back owned.
			if (TryGetNetId(out int netId))
				OwnershipRegistry.Instance.Remove(netId);

			OwnedBuildingIndex.Untrack(this);

			base.OnCleanUp();
		}

		/// <summary>
		/// Gives this object a NetworkIdentity if it has none, so ownership can be keyed by NetId.
		/// Buildings resolve to their deterministic cell-based id, which is the same on host and client.
		/// </summary>
		public void EnsureIdentity()
		{
			gameObject.AddOrGet<NetworkIdentity>().RegisterIdentity();
		}

		private bool PublishToRegistry(string origin)
		{
			if (!TryGetNetId(out int netId))
			{
				DebugConsole.LogWarning($"[Ownership] {gameObject.name} has ownership but no usable NetId ({origin}); it will not be tracked.");
				return false;
			}

			return OwnershipRegistry.Instance.Register(netId, Owner, OwnedType, WorldId, origin);
		}

		private bool TryGetNetId(out int netId)
		{
			netId = 0;

			if (!TryGetComponent<NetworkIdentity>(out var identity))
				return false;

			// Component OnSpawn order is not guaranteed, so NetworkIdentity may not have assigned its
			// NetId yet. RegisterIdentity is guarded against running twice, so asking early is safe.
			if (identity.NetId == 0)
				identity.RegisterIdentity();

			netId = identity.NetId;
			return netId != 0;
		}
	}
}
