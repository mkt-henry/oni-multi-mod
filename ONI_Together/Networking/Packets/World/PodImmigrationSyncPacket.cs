using System.IO;
using ONI_Together.Networking.Packets.Architecture;
using ONI_Together.Networking.PodTimers;
using Shared.Profiling;

namespace ONI_Together.Networking.Packets.World
{
	/// <summary>
	/// Tells clients where one printing pod's own print timer stands.
	/// </summary>
	/// <remarks>
	/// The host alone decides when a pod is ready (see <see cref="PodImmigrationService"/>). It sends
	/// this as soon as a pod becomes ready, closes a print or starts its timer, and otherwise every few
	/// seconds as a heartbeat; clients count down locally in between so the pod meter keeps moving.
	/// <para>
	/// A pod's timer is also saved on the pod, so a client that receives the host's save starts from
	/// the right values even before the first packet.
	/// </para>
	/// </remarks>
	public class PodImmigrationSyncPacket : IPacket
	{
		public int PodNetId;
		public float TimeBeforeSpawn;
		public bool Available;
		public int SpawnIdx;

		public void Serialize(BinaryWriter writer)
		{
			using var _ = Profiler.Scope();

			writer.Write(PodNetId);
			writer.Write(TimeBeforeSpawn);
			writer.Write(Available);
			writer.Write(SpawnIdx);
		}

		public void Deserialize(BinaryReader reader)
		{
			using var _ = Profiler.Scope();

			PodNetId = reader.ReadInt32();
			TimeBeforeSpawn = reader.ReadSingle();
			Available = reader.ReadBoolean();
			SpawnIdx = reader.ReadInt32();
		}

		public void OnDispatched()
		{
			using var _ = Profiler.Scope();

			// The host is where this came from.
			if (MultiplayerSession.IsHost) return;

			// No pending queue: pods come with the save, and the heartbeat repeats the state anyway.
			if (!NetworkIdentityRegistry.TryGet(PodNetId, out var identity) || identity == null)
				return;

			var pod = identity.GetComponent<Telepad>();
			if (pod == null) return;

			PodImmigrationService.ApplyRemote(pod, new PodTimerState
			{
				Initialized = true,
				TimeBeforeSpawn = TimeBeforeSpawn,
				Available = Available,
				SpawnIdx = SpawnIdx,
			});
		}
	}
}
