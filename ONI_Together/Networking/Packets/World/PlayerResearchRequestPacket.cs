using System.IO;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.Architecture;
using ONI_Together.Networking.SplitResearch;
using Shared.Profiling;

namespace ONI_Together.Networking.Packets.World
{
	/// <summary>
	/// Client to host: change my own research queue.
	/// </summary>
	/// <remarks>
	/// Selecting a target still travels as upstream's ResearchRequestPacket (redirected on the host by
	/// a patch); this one exists for what upstream never sent, cancelling. The player affected is
	/// always the sender as attributed by <see cref="PacketContext"/>, never a field in the packet,
	/// so one client cannot edit another's research.
	/// </remarks>
	public class PlayerResearchRequestPacket : IPacket
	{
		public enum RequestAction : byte
		{
			Select = 0,
			Cancel = 1,
		}

		public RequestAction Action;
		public string TechId;

		public void Serialize(BinaryWriter writer)
		{
			using var _ = Profiler.Scope();

			writer.Write((byte)Action);
			writer.Write(TechId ?? string.Empty);
		}

		public void Deserialize(BinaryReader reader)
		{
			using var _ = Profiler.Scope();

			Action = (RequestAction)reader.ReadByte();
			TechId = reader.ReadString();
		}

		public void OnDispatched()
		{
			using var _ = Profiler.Scope();

			if (!MultiplayerSession.IsHostInSession) return;

			var sender = PlayerId.CurrentSender;
			if (!sender.IsValid)
			{
				DebugTools.DebugConsole.LogWarning($"[Research] action={Action} tech={TechId} result=rejected reason=unattributed");
				return;
			}

			if (Action == RequestAction.Cancel)
				PlayerResearchService.HostCancel(sender, TechId);
			else
				PlayerResearchService.HostSelect(sender, TechId);
		}
	}
}
