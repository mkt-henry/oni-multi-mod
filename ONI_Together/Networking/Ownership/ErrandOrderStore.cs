using System.Collections.Generic;
using System.Runtime.Serialization;
using KSerialization;
using ONI_Together.DebugTools;
using UnityEngine;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Saves the host's <see cref="ErrandOrderBook"/> inside the save file.
	/// </summary>
	/// <remarks>
	/// Lives on the SaveGame object (added by <c>ErrandOrderStorePatch</c> in SaveGame.OnPrefabInit), which
	/// the game saves and restores with SaveLoadRoot like any entity. Because the component already
	/// exists when the save is read back, no optional-component declaration is needed, and a save
	/// opened without the mod simply skips it. A hard sync ships the same bytes to clients, which keep
	/// the table but never consult it - errand selection only runs on the host.
	/// </remarks>
	[SerializationConfig(MemberSerialization.OptIn)]
	public class ErrandOrderStore : KMonoBehaviour
	{
		/// <summary>Table for the loaded world. Empty, never null, when no world is loaded.</summary>
		public static ErrandOrderBook Book { get; private set; } = new ErrandOrderBook();

		[Serialize]
		private List<int> targetIds = new List<int>();

		[Serialize]
		private List<ulong> ordererIds = new List<ulong>();

		[Serialize]
		private List<int> kinds = new List<int>();

		private readonly ErrandOrderBook _book = new ErrandOrderBook();

		public override void OnPrefabInit()
		{
			base.OnPrefabInit();
			Book = _book;
		}

		public override void OnCleanUp()
		{
			if (Book == _book)
				Book = new ErrandOrderBook();

			base.OnCleanUp();
		}

		[OnSerializing]
		private void OnSerializing()
		{
			var tracker = KPrefabIDTracker.Get();
			int pruned = _book.Prune(id => tracker.GetInstance(id) != null);
			if (pruned > 0)
				DebugConsole.Log($"[ErrandOrder] pruned {pruned} order(s) whose target is gone");

			_book.Export(targetIds, ordererIds, kinds);
		}

		[OnDeserialized]
		private void OnDeserialized()
		{
			_book.Import(targetIds, ordererIds, kinds);
			if (_book.Count > 0)
				DebugConsole.Log($"[ErrandOrder] restored {_book.Count} order(s) from save");
		}

		// ---- Game-object helpers used by the patches -------------------------------------------

		public static int InstanceIdOf(GameObject go)
		{
			if (go == null || !go.TryGetComponent<KPrefabID>(out var prefabId))
				return KPrefabID.InvalidInstanceID;

			return prefabId.InstanceID;
		}

		/// <summary>Records <paramref name="kind"/> on <paramref name="target"/> for whoever issued the current order.</summary>
		public static bool RecordCurrent(GameObject target, ErrandKind kind)
		{
			if (!MultiplayerSession.IsHostInSession || target == null)
				return false;

			var orderer = OrderAttribution.Current;
			if (!orderer.IsValid)
				return false;

			int id = InstanceIdOf(target);
			if (!Book.Record(id, orderer, kind))
				return false;

			DebugConsole.Log($"[ErrandOrder] action=record kind={kind} target={target.name} instance={id} orderer={orderer.Value}");
			return true;
		}

		/// <summary>Drops an order of <paramref name="kind"/> when a player (not the game) cancels it.</summary>
		public static void ForgetCurrent(GameObject target, ErrandKind kind)
		{
			if (!MultiplayerSession.IsHostInSession || target == null)
				return;

			if (!OrderAttribution.Current.IsValid)
				return;

			int id = InstanceIdOf(target);
			if (Book.Forget(id, kind))
				DebugConsole.Log($"[ErrandOrder] action=forget kind={kind} target={target.name} instance={id}");
		}

		public static PlayerId OrdererFor(GameObject target, string choreTypeId)
		{
			if (target == null || Book.Count == 0)
				return PlayerId.None;

			return Book.OrdererFor(InstanceIdOf(target), choreTypeId);
		}
	}
}
