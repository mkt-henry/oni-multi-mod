using System.IO;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.Architecture;
using Shared.Profiling;

namespace ONI_Together.Networking.Packets.World
{
	/// <summary>
	/// Host to one client: "the command you just sent was refused, because this belongs to someone else".
	/// </summary>
	/// <remarks>
	/// Without this a refused command simply does nothing on the host, and the player who issued it
	/// sees no reason. It carries only what the client cannot work out by itself - which command, on
	/// which object, and the owner the host judged by. The target's display name is resolved on the
	/// client from the NetId, which keeps the packet small and localisable.
	/// <para>
	/// Purely informational: nothing on the client changes state because of it.
	/// </para>
	/// </remarks>
	public class PermissionRefusedPacket : IPacket
	{
		/// <summary>Command id as used by the permission patches: "move", "skill", "priority".</summary>
		public string Command = string.Empty;
		public int NetId;
		public ulong OwnerId;

		public void Serialize(BinaryWriter writer)
		{
			using var _ = Profiler.Scope();

			writer.Write(Command ?? string.Empty);
			writer.Write(NetId);
			writer.Write(OwnerId);
		}

		public void Deserialize(BinaryReader reader)
		{
			using var _ = Profiler.Scope();

			Command = reader.ReadString();
			NetId = reader.ReadInt32();
			OwnerId = reader.ReadUInt64();
		}

		public void OnDispatched()
		{
			using var _ = Profiler.Scope();

			// Only ever sent host to client; the host decided the refusal and has nothing to show.
			if (MultiplayerSession.IsHost) return;

			RefusalNotice.Show(Command, NetId, new PlayerId(OwnerId), fromHost: true);
		}
	}
}
