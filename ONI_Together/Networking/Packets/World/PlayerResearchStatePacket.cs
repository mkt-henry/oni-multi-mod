using System.IO;
using ONI_Together.Networking.Packets.Architecture;
using ONI_Together.Networking.SplitResearch;
using Shared.Profiling;

namespace ONI_Together.Networking.Packets.World
{
	/// <summary>
	/// Host to one client: that client's own research (plan G2).
	/// </summary>
	/// <remarks>
	/// Sent only to the player it describes, never broadcast, so no client learns or displays
	/// another player's research. Carries the whole state as a <see cref="PlayerResearchCodec"/>
	/// record - the same tested format the save uses - which keeps the client a pure mirror with
	/// nothing to reconcile. Replaces the shared ResearchStatePacket/ResearchCompletePacket/
	/// ResearchProgressPacket traffic inside a session.
	/// </remarks>
	public class PlayerResearchStatePacket : IPacket
	{
		public string Record;

		public void Serialize(BinaryWriter writer)
		{
			using var _ = Profiler.Scope();

			writer.Write(Record ?? string.Empty);
		}

		public void Deserialize(BinaryReader reader)
		{
			using var _ = Profiler.Scope();

			Record = reader.ReadString();
		}

		public void OnDispatched()
		{
			using var _ = Profiler.Scope();

			// The host is the source of this state; it never applies its own push.
			if (MultiplayerSession.IsHost) return;

			PlayerResearchService.ClientApply(Record);
		}
	}
}
