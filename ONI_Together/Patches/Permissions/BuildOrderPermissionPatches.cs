using System.Collections.Generic;
using HarmonyLib;
using ONI_Together.Networking;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.Architecture;
using ONI_Together.Networking.Packets.Tools.Build;
using Shared.Profiling;

namespace ONI_Together.Patches.Permissions
{
	/// <summary>
	/// Plan R2: a player cannot order a building they have not researched.
	/// </summary>
	/// <remarks>
	/// The client's own build menu already greys these out, because vanilla PlanScreen reads
	/// Research.Instance and a client's Research.Instance holds that client's research. This is the
	/// host-side check behind it, for a stale menu or a client that bypasses it.
	/// <para>
	/// Build orders reach the host wrapped in a HostBroadcastPacket, which dispatches the inner
	/// packet and then relays it to every other client whether or not it ran. A refused order is
	/// therefore also vetoed from that relay, or the other clients would place a blueprint the host
	/// never did.
	/// </para>
	/// </remarks>
	public static class BuildOrderPermissionPatches
	{
		/// <summary>The packet just refused, so the relay that follows can drop it.</summary>
		private static IPacket _vetoed;

		/// <summary>
		/// Marks a packet the host just refused so the HostBroadcastPacket relay that follows drops it.
		/// Shared with the other host-side gates (e.g. the cancel drag gate).
		/// </summary>
		public static void VetoRelay(IPacket packet) => _vetoed = packet;

		private static bool Allow(IPacket packet, string command, string buildingDefId)
		{
			using var _ = Profiler.Scope();

			_vetoed = null;

			if (!MultiplayerSession.IsHostInSession)
				return true;

			var actor = PlayerId.CurrentSender;

			// The host's own orders never arrive as packets; an unattributed one has no player whose
			// research could be checked, and is left to upstream as before.
			if (!actor.IsValid || actor == PlayerId.Host)
				return true;

			if (string.IsNullOrEmpty(buildingDefId) || PermissionService.Instance.CanOrderBuild(actor, buildingDefId))
				return true;

			_vetoed = packet;
			OwnershipLog.DeniedBuild(command, actor, buildingDefId, "not-researched");
			return false;
		}

		[HarmonyPatch(typeof(BuildPacket), nameof(BuildPacket.OnDispatched))]
		public static class BuildPermission
		{
			public static bool Prefix(BuildPacket __instance, string ___PrefabID)
				=> Allow(__instance, "build", ___PrefabID);
		}

		[HarmonyPatch(typeof(UtilityBuildPacket), nameof(UtilityBuildPacket.OnDispatched))]
		public static class UtilityBuildPermission
		{
			public static bool Prefix(UtilityBuildPacket __instance)
				=> Allow(__instance, "utility-build", __instance.PrefabID);
		}

		/// <summary>Drops the relay of a build order the host just refused.</summary>
		[HarmonyPatch(typeof(PacketSender), nameof(PacketSender.SendToAllExcluding))]
		public static class RelayVeto
		{
			public static bool Prefix(IPacket packet)
			{
				if (_vetoed == null || !ReferenceEquals(packet, _vetoed))
					return true;

				_vetoed = null;
				return false;
			}
		}
	}
}
