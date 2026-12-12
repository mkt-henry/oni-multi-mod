using System.Collections.Generic;
using ONI_Together.Misc;
using ONI_Together.Networking.Components;
using UnityEngine;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Resolves "who owns this" into text for the UI.
	/// </summary>
	/// <remarks>
	/// Names come from the same place upstream uses for chat and cursors,
	/// <see cref="Utils.GetPlayerDisplayName"/> (KnownPlayerNames, filled by ClientReadyStatusPacket,
	/// then ConnectedPlayers). That forgets a player once they leave, but their duplicants stay owned,
	/// so names seen once are remembered here for the life of the process and an owner nobody has
	/// named yet falls back to "Player #1234" (last four digits of the id) instead of the bare
	/// "Player" upstream uses.
	/// </remarks>
	public static class OwnerLabels
	{
		private static readonly Dictionary<ulong, string> _seenNames = new Dictionary<ulong, string>();

		public static string NameOf(PlayerId player)
		{
			if (!player.IsValid)
				return OwnershipStrings.REFUSED_OWNER_FALLBACK;

			string name = null;
			try
			{
				name = Utils.GetPlayerDisplayName(player.Value);
			}
			catch
			{
				// Name lookup touches Steam; never let a label break the UI.
			}

			if (IsRealName(name))
			{
				_seenNames[player.Value] = name;
				return name;
			}

			if (_seenNames.TryGetValue(player.Value, out var remembered))
				return remembered;

			return FallbackName(player);
		}

		/// <summary>"Player #1234" from the last four digits. Pure.</summary>
		public static string FallbackName(PlayerId player)
			=> string.Format(OwnershipStrings.UNKNOWN_PLAYER, (player.Value % 10000uL).ToString("D4"));

		private static bool IsRealName(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
				return false;

			// Utils.GetPlayerDisplayName's own placeholders.
			return name != "Player" && !name.StartsWith("Player ");
		}

		/// <summary>
		/// Whether the owner is known to be offline. Only the host's player list is authoritative,
		/// so clients never claim someone is offline.
		/// </summary>
		public static bool IsKnownOffline(PlayerId player)
		{
			if (!player.IsValid || !MultiplayerSession.IsHostInSession)
				return false;

			if (player.Value == MultiplayerSession.LocalUserID)
				return false;

			return !MultiplayerSession.ConnectedPlayers.ContainsKey(player.Value);
		}

		/// <summary>Owner record of the object, if it has a NetId and is owned.</summary>
		public static bool TryGetOwnerRecord(GameObject go, out OwnershipRecord record)
		{
			record = default;

			if (go == null || !go.TryGetComponent<NetworkIdentity>(out var identity) || identity.NetId == 0)
				return false;

			return OwnershipRegistry.Instance.TryGetRecord(identity.NetId, out record) && record.Owner.IsValid;
		}

		/// <summary>Coloured "Owner: Name" for the details panel.</summary>
		public static string OwnerLabel(PlayerId owner)
		{
			string name = NameOf(owner);
			string text = string.Format(IsKnownOffline(owner) ? OwnershipStrings.OWNER_LABEL_OFFLINE : OwnershipStrings.OWNER_LABEL, name);
			return PlayerColors.Colorize(owner, text);
		}

		public static string OwnerTooltip(OwnershipRecord record)
		{
			string name = NameOf(record.Owner);
			return record.Type == OwnershipType.Duplicant
				? string.Format(OwnershipStrings.OWNER_TOOLTIP_DUPLICANT, name)
				: string.Format(OwnershipStrings.OWNER_TOOLTIP_OTHER, name);
		}

		/// <summary>Coloured "[NAME]" appended to the hover card title.</summary>
		public static string HoverTag(PlayerId owner)
			=> PlayerColors.Colorize(owner, string.Format(OwnershipStrings.HOVER_OWNER_TAG, NameOf(owner).ToUpperInvariant()));
	}
}
