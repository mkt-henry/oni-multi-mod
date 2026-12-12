using System.Collections;
using HarmonyLib;
using ONI_Together.DebugTools;
using ONI_Together.Networking;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.Architecture;
using ONI_Together.Networking.Packets.World;
using Shared;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Patches.GamePatches
{
	/// <summary>
	/// Keeps ownership intact across load, hard sync, re-hosting, NetId overrides and players
	/// leaving and rejoining (Phase 8 / Phase 10), and wires the host's refusal notices (Phase 9c).
	/// </summary>
	/// <remarks>
	/// Nothing here transfers or clears anyone's ownership. A player who leaves keeps everything; their
	/// duplicants carry on under their own needs (ownership never touches autonomous chores) and stay
	/// closed to direct orders from everyone else, because PermissionService judges by the recorded
	/// owner, whether or not that owner is connected. Coming back with the same id is all it takes to
	/// regain control.
	/// </remarks>
	public static class OwnershipLifecyclePatch
	{
		/// <summary>Seconds to wait after the session is up before counting, so spawns settle.</summary>
		private const float SettleSeconds = 3f;

		/// <summary>Give up waiting for a session after this long (single player load).</summary>
		private const float SessionWaitSeconds = 180f;

		[HarmonyPatch(typeof(Game), "OnSpawn")]
		public static class GameSpawn
		{
			public static void Postfix(Game __instance)
			{
				using var _ = Profiler.Scope();

				__instance.Subscribe(MP_HASHES.OnPlayerLeft, OnPlayerLeft);
				__instance.Subscribe(MP_HASHES.OnPlayerJoined, OnPlayerJoined);

				PermissionService.CommandRefused -= SendRefusal;
				PermissionService.CommandRefused += SendRefusal;

				// The world has just loaded - from disk on the host, or from the host's save on a
				// client (hard sync). Hosting may not be up yet, so wait for the session in real time
				// (the game is usually paused here) and then confirm the registry matches the save.
				if (Global.Instance != null)
					Global.Instance.StartCoroutine(SummaryAfterLoad(__instance));
			}
		}

		private static IEnumerator SummaryAfterLoad(Game game)
		{
			float waited = 0f;
			while (!MultiplayerSession.InActiveSession)
			{
				if (Game.Instance != game || waited > SessionWaitSeconds)
					yield break; // world unloaded, or single player: nothing to report

				yield return new WaitForSecondsRealtime(1f);
				waited += 1f;
			}

			yield return new WaitForSecondsRealtime(SettleSeconds);

			if (Game.Instance != game || !MultiplayerSession.InActiveSession)
				yield break;

			OwnershipReconciler.ReconcileAndLog(MultiplayerSession.IsHost ? "load-host" : "load-client");
		}

		/// <summary>
		/// GameServer.Start rebuilds the NetId index when hosting starts in a world that is already
		/// loaded; ownership was cleared with that index and has to be rebuilt from the components too.
		/// </summary>
		[HarmonyPatch(typeof(NetworkIdentityRegistry), nameof(NetworkIdentityRegistry.RebuildFromScene))]
		public static class RebuildPatch
		{
			public static void Postfix()
			{
				if (Game.Instance == null)
					return;

				OwnershipReconciler.ReconcileAndLog("rebuild");
			}
		}

		/// <summary>
		/// Build orders remembered per cell describe the world being unloaded; leaving them would
		/// attribute a build in the next world to whoever ordered something at that cell before.
		/// </summary>
		[HarmonyPatch(typeof(NetworkIdentityRegistry), nameof(NetworkIdentityRegistry.Clear))]
		public static class ClearPatch
		{
			public static void Postfix()
			{
				BuildOrderOwnership.Clear();
			}
		}

		/// <summary>
		/// Moves an object's ownership record when its NetId is replaced by the host's.
		/// </summary>
		/// <remarks>
		/// Objects the host spawns mid session first take a local NetId in OnSpawn and are then given
		/// the host's id through OverrideNetId. Ownership registered under the first id would be
		/// orphaned (and never removed), and an OwnershipSyncPacket waiting under the host's id would
		/// never be claimed, because OnSpawn has already run.
		/// </remarks>
		[HarmonyPatch(typeof(NetworkIdentity), nameof(NetworkIdentity.OverrideNetId))]
		public static class OverrideNetIdPatch
		{
			public static void Prefix(NetworkIdentity __instance, out int __state)
			{
				__state = __instance != null ? __instance.NetId : 0;
			}

			public static void Postfix(NetworkIdentity __instance, int __state, int netIdOverride)
			{
				using var _ = Profiler.Scope();

				if (__instance == null || __state == netIdOverride || netIdOverride == 0)
					return;

				if (!__instance.TryGetComponent<OwnershipComponent>(out var ownership))
					return;

				var registry = OwnershipRegistry.Instance;

				if (OwnershipSyncPacket.TryTakePending(netIdOverride, out var owner, out var type, out int worldId))
				{
					DropOldRecord(registry, __state, ownership);
					ownership.ApplyRemote(owner, type, worldId);
					return;
				}

				if (!ownership.HasOwner)
					return;

				DropOldRecord(registry, __state, ownership);
				registry.Register(netIdOverride, ownership.Owner, ownership.OwnedType, ownership.WorldId, "rekey");
			}

			private static void DropOldRecord(IOwnershipRegistry registry, int oldNetId, OwnershipComponent ownership)
			{
				// Only remove what this object put there; the old id could in principle be someone else's.
				if (oldNetId != 0 && registry.TryGetRecord(oldNetId, out var old)
					&& old.Owner == ownership.Owner && old.Type == ownership.OwnedType)
				{
					registry.Remove(oldNetId);
				}
			}
		}

		private static void OnPlayerLeft(object data)
		{
			if (!MultiplayerSession.InActiveSession || !(data is Boxed<ulong>))
				return;

			var player = new PlayerId(Boxed<ulong>.Unbox(data));
			DebugConsole.Log($"[Ownership] Player left: {OwnerLabels.NameOf(player)}({player.Value}) "
				+ $"{OwnershipReconciler.DescribeHoldings(player)}; ownership kept, duplicants continue autonomously, direct control locked to owner");
		}

		private static void OnPlayerJoined(object data)
		{
			if (!MultiplayerSession.InActiveSession || !(data is Boxed<ulong>))
				return;

			var player = new PlayerId(Boxed<ulong>.Unbox(data));
			DebugConsole.Log($"[Ownership] Player joined: {OwnerLabels.NameOf(player)}({player.Value}) "
				+ $"{OwnershipReconciler.DescribeHoldings(player)}; owner regains control");
		}

		/// <summary>Host: tell the refused player why their command did nothing.</summary>
		private static void SendRefusal(string command, PlayerId actor, int netId)
		{
			if (!MultiplayerSession.IsHostInSession || !actor.IsValid || actor.Value == MultiplayerSession.LocalUserID)
				return;

			OwnershipRegistry.Instance.TryGetOwner(netId, out var owner);

			bool sent = PacketSender.SendToPlayer(actor.Value, new PermissionRefusedPacket
			{
				Command = command,
				NetId = netId,
				OwnerId = owner.Value,
			});

			DebugConsole.Log($"[Ownership] Refusal sent to={actor} command={command} netId={netId} owner={owner} ok={sent}");
		}
	}
}
