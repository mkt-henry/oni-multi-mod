using System.Collections.Generic;
using System.Linq;
using ONI_Together.DebugTools;
using ONI_Together.Networking.Components;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Brings <see cref="OwnershipRegistry"/> back in line with the <see cref="OwnershipComponent"/>s in
	/// the scene, and logs the "[Ownership] Summary" line.
	/// </summary>
	/// <remarks>
	/// The components are the source of truth (they are what the save carries); the registry is an
	/// index over them. Normally each component keeps its own entry current, but two paths leave the
	/// index wrong:
	/// <list type="bullet">
	/// <item>A session stop clears the registry (NetworkIdentityRegistry.Clear) while the world stays
	/// loaded. Hosting again in the same world never re-runs OnSpawn, so every object would read as
	/// unowned - and therefore open to everyone - until the save was reloaded.</item>
	/// <item>A record whose object is gone (e.g. registered under a NetId that was later overridden)
	/// is never removed by the object's own OnCleanUp.</item>
	/// </list>
	/// Reconcile is idempotent: on a healthy registry it changes nothing and only logs the summary.
	/// </remarks>
	public static class OwnershipReconciler
	{
		public struct Result
		{
			public int Components;
			public int Added;
			public int Stale;
			public int Collisions;
		}

		public static Result Reconcile()
		{
			using var _ = Profiler.Scope();

			var result = new Result();
			var registry = OwnershipRegistry.Instance;
			var live = new Dictionary<int, OwnershipComponent>();

			foreach (var comp in UnityEngine.Object.FindObjectsByType<OwnershipComponent>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
			{
				if (comp == null || !comp.HasOwner)
					continue;

				if (!comp.TryGetComponent<NetworkIdentity>(out var identity) || identity.NetId == 0)
					continue;

				result.Components++;

				if (live.ContainsKey(identity.NetId))
				{
					result.Collisions++;
					continue;
				}

				live[identity.NetId] = comp;
			}

			foreach (var pair in live)
			{
				var comp = pair.Value;
				if (registry.TryGetRecord(pair.Key, out var record)
					&& record.Owner == comp.Owner && record.Type == comp.OwnedType && record.WorldId == comp.WorldId)
					continue;

				if (registry.Register(pair.Key, comp.Owner, comp.OwnedType, comp.WorldId, "reconcile"))
					result.Added++;
			}

			// Only drop records whose object no longer exists at all. A record for a live object that
			// has no component is left alone: another feature may register ownership its own way.
			foreach (var record in registry.All.ToList())
			{
				if (live.ContainsKey(record.NetId))
					continue;

				if (NetworkIdentityRegistry.Exists(record.NetId))
					continue;

				if (registry.Remove(record.NetId))
					result.Stale++;
			}

			if (result.Collisions > 0)
				DebugConsole.LogWarning($"[Ownership] {result.Collisions} owned object(s) share a NetId with another owned object; the first one found was kept.");

			return result;
		}

		/// <summary>Reconciles, then writes the summary line.</summary>
		public static void ReconcileAndLog(string context)
		{
			using var _ = Profiler.Scope();

			Result r;
			try
			{
				r = Reconcile();
			}
			catch (System.Exception e)
			{
				DebugConsole.LogWarning($"[Ownership] Reconcile failed ({context}): {e}");
				r = default;
			}

			LogSummary(context, $"components={r.Components} added={r.Added} stale={r.Stale}");
		}

		public static void LogSummary(string context, string extra = null)
		{
			var counts = OwnershipSummary.Count(OwnershipRegistry.Instance.All);
			DebugConsole.Log(OwnershipSummary.Format(context, counts, OwnerLabels.NameOf, extra));
		}

		/// <summary>"owns N object(s) (Type=n ...)" for one player, from the live registry.</summary>
		public static string DescribeHoldings(PlayerId player)
		{
			var counts = OwnershipSummary.CountFor(OwnershipRegistry.Instance.ByOwner(player), player);
			return $"owns {counts.Total} object(s) ({OwnershipSummary.FormatTypes(counts)})";
		}
	}
}
