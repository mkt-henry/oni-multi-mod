using System;
using HarmonyLib;
using ONI_Together.DebugTools;
using ONI_Together.Networking;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.World;
using ONI_Together.Networking.SplitResearch;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Patches.SplitResearch
{
	// Per-player research (plan G2/R1, §5.4). See PlayerResearchService for the model.
	// The namespace avoids the name "Research", which would shadow the game's Research class in
	// every file under ONI_Together.Patches.

	/// <summary>
	/// Adds the per-player research store to the save, next to vanilla Research.
	/// </summary>
	/// <remarks>
	/// SaveGame.OnPrefabInit is where vanilla adds EntombedItemManager and WorldGenSpawner, so a
	/// component added here exists before the save is deserialised into it and is written back by
	/// SaveLoadRoot with everything else on the object. Harmless in single player: it only holds
	/// data, and nothing reads it outside a session.
	/// </remarks>
	[HarmonyPatch(typeof(SaveGame), "OnPrefabInit")]
	public static class SaveGame_OnPrefabInit_ResearchStorePatch
	{
		public static void Postfix(SaveGame __instance)
		{
			__instance.gameObject.AddOrGet<PlayerResearchStore>();
		}
	}

	/// <summary>
	/// Keeps vanilla Research owned by the right player and pushes each client its research.
	/// </summary>
	/// <remarks>
	/// A reconciliation loop, like PlayerStartingAreaPatch, because hosting is not established yet
	/// when Game.OnSpawn runs and players can join at any time. Every step is idempotent.
	/// </remarks>
	[HarmonyPatch(typeof(Game), "OnSpawn")]
	public static class Game_OnSpawn_ResearchReconcilePatch
	{
		private const float IntervalSeconds = 2f;

		/// <summary>Every this many passes, state is re-sent even if unchanged, for clients that loaded late.</summary>
		private const int HeartbeatEvery = 5;

		private static int _pass;

		public static void Postfix()
		{
			_pass = 0;
			Schedule();
		}

		private static void Schedule()
		{
			GameScheduler.Instance?.Schedule("SplitResearchReconcile", IntervalSeconds, _ => Reconcile());
		}

		private static void Reconcile()
		{
			using var _ = Profiler.Scope();

			if (Game.Instance == null)
				return;

			Schedule();

			if (!MultiplayerSession.InActiveSession || Research.Instance == null || PlayerResearchStore.Instance == null)
				return;

			try
			{
				if (MultiplayerSession.IsHost)
				{
					PlayerResearchService.EnsureHostOwnership();
					PlayerResearchService.PushAll(heartbeat: ++_pass % HeartbeatEvery == 0);
				}
				else
				{
					PlayerResearchService.EnsureClientOwnership();
				}
			}
			catch (Exception ex)
			{
				DebugConsole.LogWarning($"[Research] Reconcile failed: {ex}");
			}
		}
	}

	/// <summary>Scopes the producing station around ResearchCenter point production (R1).</summary>
	[HarmonyPatch(typeof(ResearchCenter), "ConvertMassToResearchPoints")]
	public static class ResearchCenter_ConvertMass_CreditScopePatch
	{
		public static void Prefix(ResearchCenter __instance, out GameObject __state)
		{
			__state = ResearchCreditContext.Enter(__instance.gameObject);
		}

		public static void Finalizer(GameObject __state)
		{
			ResearchCreditContext.Restore(__state);
		}
	}

	/// <summary>Scopes the producing station around nuclear (DLC) point production (R1).</summary>
	[HarmonyPatch(typeof(NuclearResearchCenterWorkable), "OnWorkTick")]
	public static class NuclearResearchCenterWorkable_OnWorkTick_CreditScopePatch
	{
		public static void Prefix(NuclearResearchCenterWorkable __instance, out GameObject __state)
		{
			__state = ResearchCreditContext.Enter(__instance.gameObject);
		}

		public static void Finalizer(GameObject __state)
		{
			ResearchCreditContext.Restore(__state);
		}
	}

	/// <summary>
	/// Routes research points: to the station owner's research on the host, nowhere on a client.
	/// </summary>
	/// <remarks>
	/// Host: a station owned by another player credits that player's book entry instead of vanilla
	/// (plan R1). Unowned and host-owned stations, and points with no station (ResearchPointObject,
	/// debug), fall through to vanilla, i.e. the host.
	/// <para>
	/// Client: vanilla Research there holds the client's own research, mirrored from the host, so a
	/// locally simulated point must not move it. The host is the only place points are counted.
	/// </para>
	/// </remarks>
	[HarmonyPatch(typeof(Research), nameof(Research.AddResearchPoints))]
	public static class Research_AddResearchPoints_SplitPatch
	{
		public static bool Prefix(string researchTypeID, float points)
		{
			using var _ = Profiler.Scope();

			if (!MultiplayerSession.InActiveSession)
				return true;

			if (MultiplayerSession.IsClient)
				return false;

			return !PlayerResearchService.TryCreditRemote(ResearchCreditContext.Current, researchTypeID, points);
		}
	}

	/// <summary>
	/// Clients never complete research themselves; completion arrives with the host's push.
	/// </summary>
	/// <remarks>
	/// Vanilla also calls CheckBuyResearch from SetActiveResearch, which runs on a client while the
	/// save loads; buying there would race the authoritative state.
	/// </remarks>
	[HarmonyPatch(typeof(Research), "CheckBuyResearch")]
	public static class Research_CheckBuyResearch_ClientPatch
	{
		public static bool Prefix() => !MultiplayerSession.IsClient;
	}

	/// <summary>
	/// Decides whether a station can work from its owner's research rather than the local player's.
	/// </summary>
	/// <remarks>
	/// Vanilla ResearchCenter.UpdateWorkingState reads Research.Instance, which is only right for
	/// stations whose owner's research is the one loaded locally. On the host, a station owned by
	/// another player is judged by that player's book entry using the same rules. On a client the
	/// other players' research is not known, so stations it does not own are left neutral (no
	/// status item, not blocked) and the host's decision stands.
	/// </remarks>
	[HarmonyPatch(typeof(ResearchCenter), "UpdateWorkingState")]
	public static class ResearchCenter_UpdateWorkingState_SplitPatch
	{
		public static bool Prefix(ResearchCenter __instance)
		{
			using var _ = Profiler.Scope();

			if (!MultiplayerSession.InActiveSession)
				return true;

			try
			{
				if (MultiplayerSession.IsHost)
				{
					// "_" is the profiler scope above, so it cannot be used as a discard here.
					if (!PlayerResearchService.TryGetRemoteState(__instance.gameObject, out PlayerId _owner, out var state))
						return true;

					ApplyForState(__instance, state);
					return false;
				}

				if (OwnedByLocalPlayer(__instance.gameObject))
					return true;

				var selectable = __instance.GetComponent<KSelectable>();
				selectable.RemoveStatusItem(Db.Get().BuildingStatusItems.NoResearchSelected);
				selectable.RemoveStatusItem(Db.Get().BuildingStatusItems.NoApplicableResearchSelected);
				__instance.operational.SetFlag(ResearchCenter.ResearchSelectedFlag, true);
				return false;
			}
			catch (Exception ex)
			{
				DebugConsole.LogWarning($"[Research] Station state failed, using vanilla: {ex.Message}");
				return true;
			}
		}

		private static bool OwnedByLocalPlayer(GameObject station)
		{
			var identity = station.GetComponent<NetworkIdentity>();
			return identity != null
				&& identity.NetId != 0
				&& OwnershipRegistry.Instance.TryGetOwner(identity.NetId, out var owner)
				&& PlayerResearchService.IsLocalResearch(owner);
		}

		/// <summary>Vanilla UpdateWorkingState with the owner's research in place of Research.Instance.</summary>
		private static void ApplyForState(ResearchCenter station, PlayerResearchState state)
		{
			var catalog = GameTechCatalog.Instance;
			string type = station.research_point_type_id;
			string active = state.ActiveTechId;

			bool hasActive = active != null;
			bool needsThisType = false;
			bool thisTypeDone = false;
			if (hasActive && catalog.Costs(active).TryGetValue(type, out float cost))
			{
				float points = state.GetPoints(active, type);
				needsThisType = points < cost;
				thisTypeDone = points >= cost;
			}

			var selectable = station.GetComponent<KSelectable>();
			var items = Db.Get().BuildingStatusItems;
			if (station.operational.GetFlag(EnergyConsumer.PoweredFlag) && !state.IsAllComplete(catalog))
			{
				if (hasActive)
				{
					selectable.RemoveStatusItem(items.NoResearchSelected);
					if (!needsThisType && !thisTypeDone)
						selectable.AddStatusItem(items.NoApplicableResearchSelected);
					else
						selectable.RemoveStatusItem(items.NoApplicableResearchSelected);
				}
				else
				{
					selectable.AddStatusItem(items.NoResearchSelected);
					selectable.RemoveStatusItem(items.NoApplicableResearchSelected);
				}
			}
			else
			{
				selectable.RemoveStatusItem(items.NoResearchSelected);
				selectable.RemoveStatusItem(items.NoApplicableResearchSelected);
			}

			bool canWork = hasActive && needsThisType;
			station.operational.SetFlag(ResearchCenter.ResearchSelectedFlag, canWork);
			if (!canWork && station.worker != null)
				station.StopWork(station.worker, aborted: true);
		}
	}

	/// <summary>
	/// Station progress (used by the progress bar and by vanilla CanPreemptCB) from the owner's research, on the host.
	/// </summary>
	[HarmonyPatch(typeof(ResearchCenter), nameof(ResearchCenter.GetPercentComplete))]
	public static class ResearchCenter_GetPercentComplete_SplitPatch
	{
		public static bool Prefix(ResearchCenter __instance, ref float __result)
		{
			if (!MultiplayerSession.IsHostInSession)
				return true;

			if (!PlayerResearchService.TryGetRemoteState(__instance.gameObject, out _, out var state))
				return true;

			var active = state.ActiveTechId;
			if (active == null)
			{
				__result = 0f;
				return false;
			}

			if (!GameTechCatalog.Instance.Costs(active).TryGetValue(__instance.research_point_type_id, out float cost) || cost <= 0f)
			{
				__result = 1f;
				return false;
			}

			__result = state.GetPoints(active, __instance.research_point_type_id) / cost;
			return false;
		}
	}

	/// <summary>
	/// Host: a client's research selection changes that client's research, not the host's.
	/// </summary>
	/// <remarks>
	/// Upstream's ResearchRequestPacket.OnDispatched applies every request to Research.Instance,
	/// which in a split session is the host's own research. The client still sends that packet
	/// (ResearchEntryPatch, unchanged); this redirects it to the sender's book entry.
	/// </remarks>
	[HarmonyPatch(typeof(ResearchRequestPacket), nameof(ResearchRequestPacket.OnDispatched))]
	public static class ResearchRequestPacket_OnDispatched_SplitPatch
	{
		public static bool Prefix(ResearchRequestPacket __instance)
		{
			if (!MultiplayerSession.IsHostInSession)
				return true;

			var sender = PlayerId.CurrentSender;
			if (!sender.IsValid)
			{
				DebugConsole.LogWarning($"[Research] action=select tech={__instance.TechId} result=rejected reason=unattributed");
				return false;
			}

			// Only the host itself may touch the host's research, and it does so locally.
			if (PlayerResearchService.IsLocalResearch(sender))
				return true;

			PlayerResearchService.HostSelect(sender, __instance.TechId);
			return false;
		}
	}

	/// <summary>
	/// Client: cancelling a queued tech asks the host instead of editing the mirrored state.
	/// </summary>
	/// <remarks>
	/// Upstream only intercepted selection (ResearchEntryPatch), so a client's cancel used to change
	/// its local copy and nothing else.
	/// </remarks>
	[HarmonyPatch(typeof(ResearchEntry), "OnResearchCanceled")]
	public static class ResearchEntry_OnResearchCanceled_SplitPatch
	{
		public static bool Prefix(ResearchEntry __instance)
		{
			if (!MultiplayerSession.IsClient)
				return true;

			var tech = __instance.targetTech;
			if (tech != null && !tech.IsComplete())
			{
				PacketSender.SendToHost(new PlayerResearchRequestPacket
				{
					Action = PlayerResearchRequestPacket.RequestAction.Cancel,
					TechId = tech.Id
				});
				DebugConsole.Log($"[Research] action=request-cancel tech={tech.Id}");
			}

			// The host's push redraws the entry.
			return false;
		}
	}

	/// <summary>
	/// Stops upstream broadcasting the host's research progress to everyone during a session.
	/// </summary>
	[HarmonyPatch(typeof(WorldStateSyncer), "SyncResearchProgress")]
	public static class WorldStateSyncer_SyncResearchProgress_SplitPatch
	{
		public static bool Prefix() => !PlayerResearchService.SplitActive;
	}
}
