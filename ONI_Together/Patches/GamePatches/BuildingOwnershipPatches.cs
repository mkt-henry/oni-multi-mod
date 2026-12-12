using System;
using System.Collections.Generic;
using HarmonyLib;
using ONI_Together.DebugTools;
using ONI_Together.Networking;
using ONI_Together.Networking.Ownership;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Patches.GamePatches
{
	/// <summary>
	/// Phase 6 building ownership (plan §2.3): a finished building belongs to whoever ordered it.
	/// </summary>
	/// <remarks>
	/// The orderer is recorded on the blueprint when it is placed (<see cref="ErrandOrderPatches.BlueprintOrderPatch"/>,
	/// with <see cref="BuildOrderOwnership"/> as a by-cell fallback). Constructable.FinishConstruction
	/// keeps the finished building in a local, so the orderer is scoped around it and picked up by a
	/// postfix on the BuildingDef.Build call it makes. Buildings that appear any other way - loaded
	/// with the world, instant/sandbox build, a debug spawn - have no orderer and stay public.
	/// </remarks>
	public static class BuildingOwnershipPatches
	{
		[ThreadStatic]
		private static bool _completing;

		[ThreadStatic]
		private static ulong _completingOrderer;

		/// <summary>Whether a finished building of this definition can have an owner.</summary>
		public static bool IsOwnable(BuildingDef def)
		{
			return def != null && ErrandRules.IsOwnableBuilding(def.isUtility, def.IsTilePiece, ErrandOrderPatches.IsBridge(def));
		}

		public static bool IsStorageBuilding(GameObject go)
		{
			return go.GetComponent<StorageLocker>() != null
				|| go.GetComponent<Refrigerator>() != null
				|| go.GetComponent<RationBox>() != null;
		}

		/// <summary>
		/// Puts OwnershipComponent on every ownable BuildingComplete prefab so saved ownership has a
		/// component to load into (SaveLoadRoot.LoadInternal only fills components the instance already
		/// has). The component stays inert while its owner is unset.
		/// </summary>
		[HarmonyPatch(typeof(BuildingLoader), nameof(BuildingLoader.CreateBuildingComplete))]
		public static class CompletePrefabPatch
		{
			public static void Postfix(GameObject __result, BuildingDef def)
			{
				using var _ = Profiler.Scope();

				if (__result != null && IsOwnable(def))
					__result.AddOrGet<OwnershipComponent>();
			}
		}

		[HarmonyPatch(typeof(Constructable), "FinishConstruction")]
		public static class FinishConstructionScope
		{
			public static void Prefix(Constructable __instance)
			{
				using var _ = Profiler.Scope();

				_completing = false;
				_completingOrderer = 0;

				if (!MultiplayerSession.IsHostInSession || __instance == null)
					return;

				try
				{
					// Same cell computation FinishConstruction itself uses.
					int cell = Grid.PosToCell(__instance.transform.GetLocalPosition());
					BuildOrderOwnership.TryTake(cell, out var byCell);

					var orderer = ErrandOrderStore.OrdererFor(__instance.gameObject, "Build");
					if (!orderer.IsValid)
						orderer = byCell;

					_completing = true;
					_completingOrderer = orderer.Value;
				}
				catch (Exception ex)
				{
					DebugConsole.LogError($"[BuildOwnership] FinishConstruction prefix failed: {ex}");
				}
			}

			public static Exception Finalizer(Exception __exception)
			{
				_completing = false;
				_completingOrderer = 0;
				return __exception;
			}
		}

		/// <summary>
		/// The building FinishConstruction creates. Only the overload with a facade id is used by it;
		/// the scope is consumed on first use so nothing else built during the call is attributed.
		/// </summary>
		[HarmonyPatch(typeof(BuildingDef), nameof(BuildingDef.Build), new Type[]
		{
			typeof(int), typeof(Orientation), typeof(Storage), typeof(IList<Tag>), typeof(float), typeof(string), typeof(bool), typeof(float)
		})]
		public static class CompletedBuildingPatch
		{
			public static void Postfix(BuildingDef __instance, GameObject __result)
			{
				using var _ = Profiler.Scope();

				if (!_completing)
					return;

				var orderer = new PlayerId(_completingOrderer);
				_completing = false;
				_completingOrderer = 0;

				if (__result == null)
					return;

				try
				{
					Assign(__instance, __result, orderer);
				}
				catch (Exception ex)
				{
					DebugConsole.LogError($"[BuildOwnership] assign failed for {__result.name}: {ex}");
				}
			}

			private static void Assign(BuildingDef def, GameObject building, PlayerId orderer)
			{
				int cell = Grid.PosToCell(building);

				if (!orderer.IsValid)
				{
					DebugConsole.Log($"[BuildOwnership] action=public building={def.PrefabID} cell={cell} reason=no-orderer");
					return;
				}

				if (!building.TryGetComponent<OwnershipComponent>(out var ownership))
				{
					DebugConsole.Log($"[BuildOwnership] action=public building={def.PrefabID} cell={cell} reason=shared-network");
					return;
				}

				// Already claimed by something more specific (the printing pod is never built, but be safe).
				if (ownership.HasOwner)
					return;

				ownership.EnsureIdentity();

				var type = ErrandRules.BuildingOwnershipType(IsStorageBuilding(building));
				int worldId = building.GetMyWorldId();
				bool ok = ownership.Assign(orderer, type, worldId);

				DebugConsole.Log($"[BuildOwnership] action=assign building={def.PrefabID} cell={cell} owner={orderer.Value} type={type} world={worldId} result={(ok ? "ok" : "failed")}");
			}
		}
	}
}
