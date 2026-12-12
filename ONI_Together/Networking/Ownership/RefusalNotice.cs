using System.Collections.Generic;
using ONI_Together.DebugTools;
using ONI_Together.Networking.OxySync.Components;
using UnityEngine;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Tells the local player that a command on someone else's object was refused.
	/// </summary>
	/// <remarks>
	/// Two sources feed this: the host's <see cref="Packets.World.PermissionRefusedPacket"/> (the
	/// authoritative refusal) and the client's own UI guard in LocalControlGuardPatches (a convenience
	/// that stops the click before it is sent). Either way the player sees a red pop-up over the target
	/// and a line in the multiplayer chat. Identical notices are throttled so dragging across a row of
	/// priorities does not spam.
	/// </remarks>
	public static class RefusalNotice
	{
		public const float ThrottleSeconds = 2f;

		private static readonly Dictionary<string, float> _lastShown = new Dictionary<string, float>();

		/// <summary>The notice text. Pure.</summary>
		public static string Format(string command, string targetName, string ownerName)
		{
			string target = string.IsNullOrWhiteSpace(targetName) ? OwnershipStrings.REFUSED_TARGET_FALLBACK : targetName;
			string owner = string.IsNullOrWhiteSpace(ownerName) ? OwnershipStrings.REFUSED_OWNER_FALLBACK : ownerName;
			return string.Format(OwnershipStrings.REFUSED, OwnershipStrings.ActionText(command), target, owner);
		}

		/// <summary>
		/// Whether a notice with this key may be shown at <paramref name="now"/>; records it if so. Pure
		/// apart from the supplied table, so it can be tested.
		/// </summary>
		public static bool ShouldShow(Dictionary<string, float> lastShown, string key, float now, float throttleSeconds = ThrottleSeconds)
		{
			if (lastShown.TryGetValue(key, out float last) && now - last < throttleSeconds)
				return false;

			lastShown[key] = now;
			return true;
		}

		public static void Show(string command, int netId, PlayerId owner, bool fromHost)
		{
			GameObject target = null;
			if (netId != 0 && NetworkIdentityRegistry.Exists(netId)
				&& NetworkIdentityRegistry.TryGet(netId, out var identity) && identity != null)
			{
				target = identity.gameObject;
			}

			Show(command, target, netId, owner, fromHost);
		}

		public static void Show(string command, GameObject target, int netId, PlayerId owner, bool fromHost)
		{
			string targetName = null;
			try
			{
				if (target != null)
					targetName = target.GetProperName();
			}
			catch
			{
				// A half-destroyed object can throw from GetProperName; the fallback text is fine.
			}

			string ownerName = OwnerLabels.NameOf(owner);
			string message = Format(command, targetName, ownerName);

			DebugConsole.Log($"[Ownership] Refusal notice source={(fromHost ? "host" : "local-ui")} command={command} netId={netId} owner={owner} text=\"{message}\"");

			if (!ShouldShow(_lastShown, $"{command}:{netId}", Time.unscaledTime))
				return;

			try
			{
				if (target != null && PopFXManager.Instance != null)
				{
					PopFXManager.Instance.SpawnFX(PopFXManager.Instance.sprite_Negative,
						PlayerColors.Colorize(owner, message), target.transform, 3f, true);
				}
			}
			catch (System.Exception e)
			{
				DebugConsole.LogWarning($"[Ownership] Could not show refusal pop-up: {e.Message}");
			}

			try
			{
				OxySyncChat.AddSystemMessage(message);
			}
			catch (System.Exception e)
			{
				DebugConsole.LogWarning($"[Ownership] Could not post refusal to chat: {e.Message}");
			}
		}
	}
}
