using System;
using System.Collections.Generic;
using System.Linq;
using ONI_Together.DebugTools;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.World;
using UnityEngine;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// Glue between per-player research bookkeeping and the game (plan G2, R1, R2).
	/// </summary>
	/// <remarks>
	/// Model: on every machine vanilla Research.Instance holds the research of the player at that
	/// machine - the host's on the host, the client's on a client - so the research screen, the build
	/// menu, tech checks and the save keep working unmodified. The host additionally keeps every
	/// other player's research in <see cref="PlayerResearchStore.Book"/>, runs vanilla's rules on it
	/// through <see cref="PlayerResearchState"/>, and pushes each player their own state.
	/// <para>
	/// Nothing here does anything outside a multiplayer session; every entry point checks first.
	/// </para>
	/// </remarks>
	public static class PlayerResearchService
	{
		/// <summary>GameHashes.ResearchComplete; the value vanilla CheckBuyResearch triggers on Game.</summary>
		private const int ResearchCompleteHash = -107300940;

		/// <summary>The event vanilla NotifyResearchCenters triggers on every station.</summary>
		private const int ResearchCenterRefreshHash = -1914338957;

		private static ITechCatalog Catalog => GameTechCatalog.Instance;

		private static PlayerResearchStore Store => PlayerResearchStore.Instance;

		/// <summary>True when research is split per player, which is the case in any session.</summary>
		public static bool SplitActive => MultiplayerSession.InActiveSession;

		/// <summary>Whether this player's research is the one loaded into vanilla Research on this machine.</summary>
		public static bool IsLocalResearch(PlayerId player) => player.Value == MultiplayerSession.LocalUserID;

		#region Host

		/// <summary>
		/// Makes sure vanilla Research holds the host's research. Idempotent.
		/// </summary>
		/// <remarks>
		/// A save that never saw a session has no owner recorded; its research is the host's single
		/// player history and is claimed as such. A save last hosted by someone else gets swapped.
		/// </remarks>
		public static void EnsureHostOwnership()
		{
			var store = Store;
			if (store == null || store.OwnershipSettled || Research.Instance == null)
				return;

			if (!MultiplayerSession.IsHostInSession)
				return;

			var host = PlayerId.Host;
			if (!host.IsValid)
				return;

			if (store.VanillaOwner == 0uL)
			{
				store.VanillaOwner = host.Value;
				// Anything recorded for the host while it was not the owner would be stale now.
				store.Book.Remove(host);
				DebugConsole.Log($"[Research] action=claim player={host.Value} reason=save-had-no-owner");
			}
			else if (store.VanillaOwner != host.Value)
			{
				SwapVanillaOwner(host);
			}
			else
			{
				store.Book.Remove(host);
			}

			store.OwnershipSettled = true;
		}

		/// <summary>The station's owner, if that is a player whose research is not in vanilla.</summary>
		public static bool TryGetRemoteOwner(GameObject station, out PlayerId owner)
		{
			owner = PlayerId.None;
			if (station == null)
				return false;

			var identity = station.GetComponent<NetworkIdentity>();
			if (identity == null || identity.NetId == 0)
				return false;

			if (!OwnershipRegistry.Instance.TryGetOwner(identity.NetId, out owner) || !owner.IsValid)
				return false;

			return !IsLocalResearch(owner);
		}

		/// <summary>The research of a station's remote owner, on the host.</summary>
		public static bool TryGetRemoteState(GameObject station, out PlayerId owner, out PlayerResearchState state)
		{
			state = null;
			if (!MultiplayerSession.IsHostInSession || Store == null)
			{
				owner = PlayerId.None;
				return false;
			}

			if (!TryGetRemoteOwner(station, out owner))
				return false;

			EnsureHostOwnership();
			state = Store.Book.GetOrCreate(owner);
			return true;
		}

		/// <summary>
		/// Plan R1: credits points produced at a station to the station's owner.
		/// </summary>
		/// <returns>True if the points were credited here and vanilla must not add them as well.</returns>
		public static bool TryCreditRemote(GameObject station, string researchType, float points)
		{
			if (Research.Instance != null && Research.Instance.UseGlobalPointInventory)
				return false; // Never set by vanilla; not supported, so leave such points to vanilla.

			if (!TryGetRemoteState(station, out var owner, out var state))
				return false;

			var completed = state.AddPoints(researchType, points, Catalog);
			foreach (var techId in completed)
				DebugConsole.Log($"[Research] action=complete player={owner.Value} tech={techId} source=station");

			if (completed.Count > 0)
				PushTo(owner, force: true);

			NotifyStations();
			return true;
		}

		/// <summary>A remote player picked a research target.</summary>
		public static void HostSelect(PlayerId player, string techId)
		{
			if (!MultiplayerSession.IsHostInSession || Store == null || !player.IsValid)
				return;

			EnsureHostOwnership();

			if (IsLocalResearch(player))
				return; // The host's own clicks go straight to vanilla.

			if (!Catalog.Exists(techId))
			{
				DebugConsole.LogWarning($"[Research] action=select player={player.Value} tech={techId} result=rejected reason=unknown-tech");
				return;
			}

			var state = Store.Book.GetOrCreate(player);
			var completed = state.Select(techId, Catalog);
			DebugConsole.Log($"[Research] action=select player={player.Value} tech={techId} active={state.ActiveTechId ?? "-"} queued={state.Queue.Count}");
			foreach (var id in completed)
				DebugConsole.Log($"[Research] action=complete player={player.Value} tech={id} source=select");

			PushTo(player, force: true);
			NotifyStations();
		}

		/// <summary>A remote player cancelled a queued tech.</summary>
		public static void HostCancel(PlayerId player, string techId)
		{
			if (!MultiplayerSession.IsHostInSession || Store == null || !player.IsValid)
				return;

			EnsureHostOwnership();

			if (IsLocalResearch(player))
				return;

			var state = Store.Book.GetOrCreate(player);
			bool changed = state.Cancel(techId);
			DebugConsole.Log($"[Research] action=cancel player={player.Value} tech={techId} changed={changed}");

			PushTo(player, force: true);
			NotifyStations();
		}

		/// <summary>
		/// Sends a player their research. Unchanged state is not re-sent unless forced.
		/// </summary>
		public static void PushTo(PlayerId player, bool force)
		{
			var store = Store;
			if (store == null || !MultiplayerSession.IsHostInSession || IsLocalResearch(player))
				return;

			if (!MultiplayerSession.ConnectedPlayers.ContainsKey(player.Value))
				return;

			var record = PlayerResearchCodec.Encode(player, store.Book.GetOrCreate(player));
			if (!force && store.LastSent.TryGetValue(player, out var last) && last == record)
				return;

			store.LastSent[player] = record;
			PacketSender.SendToPlayer(player.Value, new PlayerResearchStatePacket { Record = record });
		}

		/// <summary>Periodic push to every connected client; heartbeat covers clients that finished loading late.</summary>
		public static void PushAll(bool heartbeat)
		{
			if (!MultiplayerSession.IsHostInSession || Store == null)
				return;

			foreach (var id in MultiplayerSession.ConnectedPlayers.Keys.ToList())
			{
				var player = new PlayerId(id);
				if (!player.IsValid || id == MultiplayerSession.HostUserID)
					continue;

				PushTo(player, heartbeat);
			}
		}

		/// <summary>Same as vanilla NotifyResearchCenters for the stations: lets them re-evaluate whether they can work.</summary>
		private static void NotifyStations()
		{
			foreach (var center in global::Components.ResearchCenters.Items.ToList())
			{
				if (center is KMonoBehaviour kmb && kmb != null)
					kmb.Trigger(ResearchCenterRefreshHash, null);
			}
		}

		#endregion

		#region Client

		/// <summary>
		/// Puts this client's own research into vanilla Research. Idempotent.
		/// </summary>
		/// <remarks>
		/// The save a joining client loads is the host's, so vanilla starts out holding the host's
		/// research. It is moved into the book (where the host keeps it too) and this player's record
		/// from the same save takes its place, so the screen is right before the first push arrives.
		/// </remarks>
		public static void EnsureClientOwnership()
		{
			var store = Store;
			if (store == null || store.OwnershipSettled || Research.Instance == null)
				return;

			if (!MultiplayerSession.IsClient)
				return;

			var local = PlayerId.Local;
			if (!local.IsValid)
				return;

			if (store.VanillaOwner != local.Value)
				SwapVanillaOwner(local);

			store.OwnershipSettled = true;
		}

		/// <summary>Applies the research the host sent for this client.</summary>
		public static void ClientApply(string record)
		{
			var store = Store;
			if (store == null || Research.Instance == null || !MultiplayerSession.IsClient)
				return;

			if (!PlayerResearchCodec.TryDecode(record, out var player, out var state))
			{
				DebugConsole.LogWarning("[Research] action=apply result=rejected reason=unreadable-record");
				return;
			}

			if (player != PlayerId.Local)
				return;

			EnsureClientOwnership();

			if (store.LastApplied == record)
				return;

			var before = new HashSet<string>(CaptureVanilla().Completed);
			ApplyToVanilla(state);

			var newlyCompleted = state.Completed.Where(id => !before.Contains(id)).ToList();

			// The first state after a load describes the past, not something that just happened.
			bool announce = store.LastApplied != null;
			store.LastApplied = record;

			RefreshLocalViews(newlyCompleted, announce);

			DebugConsole.Log(
				$"[Research] action=apply player={player.Value} active={state.ActiveTechId ?? "-"} " +
				$"target={state.TargetTechId ?? "-"} completed={state.Completed.Count()} new={newlyCompleted.Count} announce={announce}");
		}

		#endregion

		#region Vanilla research

		/// <summary>
		/// Moves vanilla Research to another player: the current owner's research goes into the book,
		/// the new owner's comes out of it.
		/// </summary>
		private static void SwapVanillaOwner(PlayerId newOwner)
		{
			var store = Store;
			var oldOwner = store.VanillaOwnerId;

			// A save no session ever claimed holds the host's history.
			if (!oldOwner.IsValid)
				oldOwner = PlayerId.Host;

			var captured = CaptureVanilla();
			if (oldOwner.IsValid && oldOwner != newOwner)
				store.Book.Set(oldOwner, captured);

			var incoming = store.Book.TryGet(newOwner, out var saved) ? saved : new PlayerResearchState();
			store.Book.Remove(newOwner);

			ApplyToVanilla(incoming);
			store.VanillaOwner = newOwner.Value;

			RefreshLocalViews(null, announce: false);

			DebugConsole.Log(
				$"[Research] action=swap from={oldOwner.Value} to={newOwner.Value} " +
				$"completed={incoming.Completed.Count()} active={incoming.ActiveTechId ?? "-"}");
		}

		/// <summary>Reads vanilla Research into a state. POI unlocks are not part of it; see ApplyToVanilla.</summary>
		public static PlayerResearchState CaptureVanilla()
		{
			var research = Research.Instance;
			var state = new PlayerResearchState();
			if (research == null)
				return state;

			foreach (var instance in research.techs)
			{
				if (instance?.tech == null)
					continue;

				if (instance.IsComplete())
					state.MarkComplete(instance.tech.Id);

				foreach (var points in instance.progressInventory.PointsByTypeID)
					state.SetPoints(instance.tech.Id, points.Key, points.Value);
			}

			state.SetQueue(research.queuedTech.Where(t => t?.tech != null).Select(t => t.tech.Id));
			return state;
		}

		/// <summary>
		/// Writes a state into vanilla Research without going through SetActiveResearch, so nothing is
		/// bought, broadcast or announced as a side effect.
		/// </summary>
		/// <remarks>
		/// TechInstance.UnlockedPOITechIds is left alone: POI unlocks stay world-wide (documented).
		/// </remarks>
		private static void ApplyToVanilla(PlayerResearchState state)
		{
			var research = Research.Instance;
			if (research == null)
				return;

			foreach (var tech in Db.Get().Techs.resources)
			{
				var instance = research.GetOrAdd(tech);
				instance.complete = state.IsComplete(tech.Id);

				var inventory = instance.progressInventory.PointsByTypeID;
				foreach (var type in inventory.Keys.ToList())
					inventory[type] = 0f;

				foreach (var points in state.GetProgress(tech.Id))
					inventory[points.Key] = points.Value;
			}

			research.queuedTech.Clear();
			foreach (var techId in state.Queue)
			{
				var tech = Db.Get().Techs.TryGet(techId);
				if (tech != null)
					research.queuedTech.Add(research.GetOrAdd(tech));
			}

			research.activeResearch = research.queuedTech.Count > 0 ? research.queuedTech[0] : null;
		}

		/// <summary>Brings stations, notifications, the build menu and the research screen in line with vanilla Research.</summary>
		private static void RefreshLocalViews(List<string> newlyCompleted, bool announce)
		{
			var research = Research.Instance;
			if (research == null)
				return;

			try
			{
				research.NotifyResearchCenters(GameHashes.ActiveResearchChanged, research.queuedTech);
				research.CheckResearchBuildings(null);
				research.UpdateResearcherRoleNotification();
			}
			catch (Exception ex)
			{
				DebugConsole.LogWarning($"[Research] Refreshing research state failed: {ex.Message}");
			}

			// PlanScreen caches "researched" per def and only updates it on ResearchComplete events;
			// a swap can also un-research things, so the cache is dropped and rebuilt lazily.
			if (PlanScreen.Instance != null)
				PlanScreen.Instance._researchedDefs.Clear();

			if (announce && newlyCompleted != null && Game.Instance != null)
			{
				foreach (var techId in newlyCompleted)
				{
					var tech = Db.Get().Techs.TryGet(techId);
					if (tech != null)
						Game.Instance.Trigger(ResearchCompleteHash, tech);
				}
			}

			RefreshResearchScreen();
		}

		private static void RefreshResearchScreen()
		{
			var screen = ManagementMenu.Instance != null ? ManagementMenu.Instance.researchScreen : null;
			if (screen == null || screen.entryMap == null)
				return;

			var research = Research.Instance;
			var queued = new HashSet<Tech>(research.queuedTech.Where(t => t?.tech != null).Select(t => t.tech));

			foreach (var pair in screen.entryMap)
			{
				var entry = pair.Value;
				if (entry == null)
					continue;

				try
				{
					// QueueStateChanged overwrites defaultColor with the completed colour and never
					// restores it, which is right in vanilla where research only moves forward. A swap
					// can make a tech incomplete again, so the prefab's colour is put back first.
					if (!pair.Key.IsComplete() && screen.entryPrefab != null)
						entry.defaultColor = screen.entryPrefab.defaultColor;

					entry.QueueStateChanged(false);
					if (queued.Contains(pair.Key))
						entry.QueueStateChanged(true);
				}
				catch (Exception ex)
				{
					DebugConsole.LogWarning($"[Research] Refreshing entry {pair.Key?.Id} failed: {ex.Message}");
				}
			}

			screen.currentResearch = research.queuedTech.Count > 0 ? research.queuedTech[research.queuedTech.Count - 1].tech : null;

			try
			{
				screen.UpdateProgressBars();
			}
			catch (Exception ex)
			{
				DebugConsole.LogWarning($"[Research] Refreshing progress bars failed: {ex.Message}");
			}
		}

		#endregion
	}
}
