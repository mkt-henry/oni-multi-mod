using System;
using System.Collections.Generic;
using HarmonyLib;
using ONI_Together.DebugTools;
using ONI_Together.Networking;
using ONI_Together.Networking.Ownership;
using UnityEngine;

namespace ONI_Together.Patches.GamePatches
{
	/// <summary>
	/// Errand isolation (plan §2.1): on the host, a duplicant only takes errands that belong to its owner.
	/// </summary>
	/// <remarks>
	/// Chore selection runs only on the host - clients disable ChoreConsumer on duplicants
	/// (MinionMultiplayerInitializer) - so a single precondition added to every chore is enough.
	/// The rule itself lives in <see cref="ErrandRules"/>; this file only gathers the claims:
	/// <list type="bullet">
	/// <item>the order recorded on the chore's target, if it governs this chore type (tool errands, construction);</item>
	/// <item>otherwise the owner of the target (building operation, fetch destination, a plant's planter);</item>
	/// <item>for a fetch, the sweep order on the item being carried and the owner of the storage it comes out of.</item>
	/// </list>
	/// </remarks>
	public static class ErrandIsolationPatches
	{
		public const string PreconditionId = "ONIT_IsErrandOwner";

		/// <summary>
		/// Main-thread only: it reads components. Every chore already carries the main-thread
		/// IsPreemptable precondition, so this adds no extra pass. Sorted after IsFetchTargetAvailable
		/// (sortOrder 0) and IsMoreSatisfyingLate (10000) so context.data already holds the chosen item.
		/// </summary>
		public static readonly Chore.Precondition IsErrandOwner = new Chore.Precondition
		{
			id = PreconditionId,
			description = "Belongs to another player",
			sortOrder = 20000,
			canExecuteOnAnyThread = false,
			fn = CheckErrandOwner,
		};

		private static readonly HashSet<long> _reportedDenials = new HashSet<long>();
		private static bool _reportedFailure;

		// ---- ownership lookups ----------------------------------------------------------------

		/// <summary>Owner of a duplicant, or none for unowned duplicants and non-duplicant workers (robots).</summary>
		public static PlayerId DuplicantOwner(GameObject go)
		{
			if (go != null
				&& go.TryGetComponent<OwnershipComponent>(out var ownership)
				&& ownership.HasOwner
				&& ownership.OwnedType == OwnershipType.Duplicant)
				return ownership.Owner;

			return PlayerId.None;
		}

		/// <summary>
		/// Owner claim of an errand target: its own building/storage ownership, or for a plant the owner
		/// of the planter it grows in. A duplicant target is never a claim (own needs, rescue).
		/// </summary>
		public static PlayerId OwnerOf(GameObject go)
		{
			if (go == null)
				return PlayerId.None;

			if (go.TryGetComponent<OwnershipComponent>(out var ownership)
				&& ownership.HasOwner
				&& ErrandRules.IsClaimingType(ownership.OwnedType))
				return ownership.Owner;

			if (go.TryGetComponent<ReceptacleMonitor>(out var receptacle) && receptacle.HasReceptacle())
			{
				var planter = receptacle.GetReceptacle();
				if (planter != null
					&& planter.TryGetComponent<OwnershipComponent>(out var planterOwnership)
					&& planterOwnership.HasOwner
					&& ErrandRules.IsClaimingType(planterOwnership.OwnedType))
					return planterOwnership.Owner;
			}

			return PlayerId.None;
		}

		// ---- the precondition ----------------------------------------------------------------

		private static bool CheckErrandOwner(ref Chore.Precondition.Context context, object data)
		{
			if (!MultiplayerSession.IsHostInSession)
				return true;

			try
			{
				var dupeOwner = DuplicantOwner(context.consumerState.gameObject);
				if (!dupeOwner.IsValid)
					return true;

				var chore = context.chore;
				string choreId = chore.choreType?.Id;
				if (ErrandRules.IsExemptChoreType(choreId))
					return true;

				var target = chore.gameObject;
				var targetClaim = ErrandRules.TargetClaim(ErrandOrderStore.OrdererFor(target, choreId), OwnerOf(target));

				var clearClaim = PlayerId.None;
				var sourceClaim = PlayerId.None;
				if (context.data is Pickupable pickup && pickup != null)
				{
					if (pickup.TryGetComponent<Clearable>(out var clearable) && ErrandOrderPatches.ClearableIsMarked(clearable))
						clearClaim = ErrandOrderStore.OrdererFor(pickup.gameObject, choreId);

					if (pickup.storage != null)
						sourceClaim = OwnerOf(pickup.storage.gameObject);
				}

				if (ErrandRules.MayPerform(dupeOwner, false, targetClaim, clearClaim, sourceClaim))
					return true;

				ReportDenial(context, choreId, dupeOwner, targetClaim, clearClaim, sourceClaim);
				return false;
			}
			catch (Exception ex)
			{
				// Fail open: a broken lookup must not freeze every duplicant on the host.
				if (!_reportedFailure)
				{
					_reportedFailure = true;
					DebugConsole.LogError($"[ErrandIsolation] precondition failed, allowing errand: {ex}");
				}
				return true;
			}
		}

		/// <summary>One line per duplicant/chore pair, so the log shows isolation working without flooding.</summary>
		private static void ReportDenial(Chore.Precondition.Context context, string choreId, PlayerId dupeOwner, PlayerId target, PlayerId clear, PlayerId source)
		{
			int dupeInstance = context.consumerState.prefabid != null ? context.consumerState.prefabid.InstanceID : 0;
			long key = ((long)dupeInstance << 32) | (uint)context.chore.id;

			if (_reportedDenials.Count > 4096)
				_reportedDenials.Clear();

			if (!_reportedDenials.Add(key))
				return;

			DebugConsole.Log(
				$"[ErrandIsolation] action=blocked dupe={context.consumerState.gameObject.name} dupeOwner={dupeOwner.Value} " +
				$"chore={choreId} target={(context.chore.gameObject != null ? context.chore.gameObject.name : "null")} " +
				$"targetClaim={target.Value} sweepClaim={clear.Value} sourceClaim={source.Value}");
		}

		/// <summary>
		/// Adds the precondition to every chore. StandardChoreBase's constructor is where the game adds
		/// its own standard preconditions (IsValid, IsPermitted, IsPreemptable, ...), and every chore type
		/// derives from it.
		/// </summary>
		[HarmonyPatch(typeof(StandardChoreBase), MethodType.Constructor, new Type[]
		{
			typeof(ChoreType), typeof(IStateMachineTarget), typeof(ChoreProvider), typeof(bool),
			typeof(Action<Chore>), typeof(Action<Chore>), typeof(Action<Chore>),
			typeof(PriorityScreen.PriorityClass), typeof(int), typeof(bool), typeof(bool), typeof(int), typeof(bool),
			typeof(ReportManager.ReportType)
		})]
		public static class AddPreconditionPatch
		{
			public static void Postfix(StandardChoreBase __instance)
			{
				__instance.AddPrecondition(IsErrandOwner);
			}
		}

		// ---- choosing what to carry ------------------------------------------------------------
		//
		// The precondition can only reject the item a fetch already settled on. Left there, a duplicant
		// whose closest food sits in someone else's fridge would never eat. So item selection itself
		// skips sources owned by another player while a duplicant is choosing.

		[ThreadStatic]
		private static ulong _takerOwner;

		private static void BeginTaking(GameObject taker)
		{
			_takerOwner = MultiplayerSession.IsHostInSession ? DuplicantOwner(taker).Value : 0uL;
		}

		private static Exception EndTaking(Exception exception)
		{
			_takerOwner = 0uL;
			return exception;
		}

		private static bool SourceAllowed(Storage source)
		{
			if (_takerOwner == 0uL || source == null)
				return true;

			return ErrandRules.MayTakeFromSource(new PlayerId(_takerOwner), OwnerOf(source.gameObject));
		}

		/// <summary>ClosestEdibleSensor.Update asks this with the eater's own Storage as destination.</summary>
		[HarmonyPatch(typeof(FetchManager), nameof(FetchManager.FindEdibleFetchTarget), new Type[] { typeof(Storage), typeof(HashSet<Tag>), typeof(Tag[]) })]
		public static class EdibleSearchScope
		{
			public static void Prefix(Storage destination) => BeginTaking(destination != null ? destination.gameObject : null);
			public static Exception Finalizer(Exception __exception) => EndTaking(__exception);
		}

		[HarmonyPatch(typeof(FetchManager), nameof(FetchManager.IsFetchablePickup_Exclude), new Type[]
		{
			typeof(KPrefabID), typeof(Storage), typeof(float), typeof(HashSet<Tag>), typeof(Tag[]), typeof(Storage)
		})]
		public static class EdibleSourceFilter
		{
			public static void Postfix(ref bool __result, Storage source)
			{
				if (__result && !SourceAllowed(source))
					__result = false;
			}
		}

		/// <summary>IsFetchTargetAvailable calls this when a duplicant evaluates a fetch errand.</summary>
		[HarmonyPatch(typeof(FetchChore), nameof(FetchChore.FindFetchTarget))]
		public static class FetchSearchScope
		{
			public static void Prefix(ChoreConsumerState consumer_state) => BeginTaking(consumer_state?.gameObject);
			public static Exception Finalizer(Exception __exception) => EndTaking(__exception);
		}

		[HarmonyPatch(typeof(FetchManager), nameof(FetchManager.IsFetchablePickup))]
		public static class FetchSourceFilter
		{
			public static void Postfix(ref bool __result, Pickupable pickup)
			{
				if (__result && _takerOwner != 0uL && pickup != null && !SourceAllowed(pickup.storage))
					__result = false;
			}
		}
	}
}
