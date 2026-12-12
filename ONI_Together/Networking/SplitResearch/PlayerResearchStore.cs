using System.Collections.Generic;
using System.Runtime.Serialization;
using KSerialization;
using ONI_Together.DebugTools;
using ONI_Together.Networking.Ownership;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// Saves every player's research with the world.
	/// </summary>
	/// <remarks>
	/// Lives on the SaveGame object next to vanilla Research (added by a SaveGame.OnPrefabInit
	/// postfix, the same way vanilla adds EntombedItemManager there), so it is written into the save
	/// and therefore also into the copy the host ships to a joining client at hard sync.
	/// <para>
	/// Vanilla Research keeps saving its own data untouched. <see cref="VanillaOwner"/> records whose
	/// research that is, and <see cref="Records"/> holds everyone else's. A save that never saw a
	/// session has VanillaOwner 0: its research is the single player history, and the first host to
	/// run a session with it claims it.
	/// </para>
	/// </remarks>
	[SerializationConfig(MemberSerialization.OptIn)]
	public class PlayerResearchStore : KMonoBehaviour
	{
		public static PlayerResearchStore Instance { get; private set; }

		/// <summary>Player whose research vanilla Research holds; 0 when no session ever claimed it.</summary>
		[Serialize]
		public ulong VanillaOwner;

		/// <summary>Encoded <see cref="PlayerResearchState"/> per player other than <see cref="VanillaOwner"/>.</summary>
		[Serialize]
		public List<string> Records = new List<string>();

		public readonly PlayerResearchBook Book = new PlayerResearchBook();

		/// <summary>Set once this machine has put the right player's research into vanilla for this world.</summary>
		public bool OwnershipSettled;

		/// <summary>Host: last record sent to each player, so unchanged state is not re-sent.</summary>
		public readonly Dictionary<PlayerId, string> LastSent = new Dictionary<PlayerId, string>();

		/// <summary>Client: last record applied, so a repeated push does not redraw the research screen.</summary>
		public string LastApplied;

		public override void OnPrefabInit()
		{
			base.OnPrefabInit();
			Instance = this;
		}

		public override void OnCleanUp()
		{
			if (Instance == this)
				Instance = null;

			base.OnCleanUp();
		}

		[OnSerializing]
		internal void OnSerializing()
		{
			Records = Book.Encode();
		}

		[OnDeserialized]
		internal void OnDeserialized()
		{
			int rejected = Book.Decode(Records);
			if (rejected > 0)
				DebugConsole.LogWarning($"[Research] Dropped {rejected} unreadable per-player research record(s) from the save.");

			if (Book.Count > 0 || VanillaOwner != 0)
				DebugConsole.Log($"[Research] action=load vanillaOwner={VanillaOwner} players={Book.Count}");
		}

		public PlayerId VanillaOwnerId => new PlayerId(VanillaOwner);
	}
}
