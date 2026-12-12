using HarmonyLib;
using ONI_Together.Networking;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.Tools;
using ONI_Together.Networking.Packets.Tools.CopySettingsTool;
using ONI_Together.Networking.Packets.World;
using ONI_Together.Networking.Packets.World.Buildings;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Patches.Permissions
{
	/// <summary>
	/// Stops a player changing the settings of someone else's building (plan §2.3).
	/// </summary>
	/// <remarks>
	/// Mirrors <see cref="DuplicantControlPermissionPatches"/>: refused on the host, in a prefix on the
	/// packet (or the method a packet ends in), using <see cref="PermissionService.CanConfigureBuilding"/>.
	/// Unowned buildings stay open, and so does deconstruction - anyone may take any building down
	/// (plan §2.1 exceptions).
	/// </remarks>
	public static class BuildingConfigPermissionPatches
	{
		/// <summary>Shared gate. True when <paramref name="building"/> may be configured by the current sender.</summary>
		public static bool Allow(string command, GameObject building)
		{
			if (!MultiplayerSession.IsHostInSession || building == null)
				return true;

			var actor = PlayerId.CurrentSender;
			if (!actor.IsValid)
				return true;

			if (!building.TryGetComponent<OwnershipComponent>(out var ownership) || !ownership.HasOwner)
				return true;

			if (ownership.OwnedType == OwnershipType.Duplicant)
				return true; // duplicants are DuplicantControlPermissionPatches' business

			int netId = building.TryGetComponent<NetworkIdentity>(out var identity) ? identity.NetId : 0;
			bool allowed = netId != 0
				? PermissionService.Instance.CanConfigureBuilding(actor, netId)
				: ownership.Owner == actor;

			if (allowed)
				return true;

			OwnershipLog.Denied(command, actor, netId, ownership.Owner);
			return false;
		}

		private static GameObject Resolve(int netId, int cell)
		{
			if (NetworkIdentityRegistry.TryGet(netId, out var identity) && identity != null)
				return identity.gameObject;

			return Grid.IsValidCell(cell) ? Grid.Objects[cell, (int)ObjectLayer.Building] : null;
		}

		/// <summary>Every side-screen setting: thresholds, filters, sliders, toggles, doors, capacities, planting.</summary>
		[HarmonyPatch(typeof(BuildingConfigPacket), nameof(BuildingConfigPacket.OnDispatched))]
		public static class ConfigGate
		{
			public static bool Prefix(BuildingConfigPacket __instance)
			{
				using var _ = Profiler.Scope();
				return Allow("config", Resolve(__instance.NetId, __instance.Cell));
			}
		}

		/// <summary>Assigning a bed, toilet or other assignable. Moving someone else's duplicant in is refused too.</summary>
		[HarmonyPatch(typeof(AssignmentPacket), nameof(AssignmentPacket.OnDispatched))]
		public static class AssignmentGate
		{
			public static bool Prefix(AssignmentPacket __instance)
			{
				using var _ = Profiler.Scope();

				if (!Allow("assign", Resolve(__instance.BuildingNetId, __instance.Cell)))
					return false;

				if (!MultiplayerSession.IsHostInSession || __instance.AssigneeNetId <= 0)
					return true;

				var actor = PlayerId.CurrentSender;
				if (!actor.IsValid || PermissionService.Instance.CanDirectControl(actor, __instance.AssigneeNetId))
					return true;

				OwnershipRegistry.Instance.TryGetOwner(__instance.AssigneeNetId, out var owner);
				OwnershipLog.Denied("assign-duplicant", actor, __instance.AssigneeNetId, owner);
				return false;
			}
		}

		/// <summary>The copy-settings tool writes into the target building, so the target must be the sender's.</summary>
		[HarmonyPatch(typeof(CopySettingsToolPacket), nameof(CopySettingsToolPacket.OnDispatched))]
		public static class CopySettingsGate
		{
			public static bool Prefix(CopySettingsToolPacket __instance)
			{
				using var _ = Profiler.Scope();

				if (!MultiplayerSession.IsHostInSession)
					return true;

				var traverse = Traverse.Create(__instance);
				int sourceNetId = traverse.Field<int>("NetID").Value;
				int targetCell = traverse.Field<int>("Cell").Value;

				if (!NetworkIdentityRegistry.TryGet(sourceNetId, out var source) || source == null)
					return true; // the packet will fail on its own

				var target = CopyBuildingSettings.ResolveTarget(CopyBuildingSettings.ResolveLayer(source.gameObject), targetCell);
				return Allow("copy-settings", target != null ? target.gameObject : null);
			}
		}

		/// <summary>Renaming a building.</summary>
		[HarmonyPatch(typeof(UserNameableChangePacket), nameof(UserNameableChangePacket.OnDispatched))]
		internal static class RenameGate
		{
			public static bool Prefix(UserNameableChangePacket __instance)
			{
				using var _ = Profiler.Scope();
				return Allow("rename", Resolve(__instance.NetId, Grid.InvalidCell));
			}
		}

		/// <summary>
		/// Priority. Gated where every priority path ends (PrioritizePacket drag, PrioritizeStatePacket,
		/// side screen) so one check covers them. Only owned buildings are protected.
		/// </summary>
		[HarmonyPatch(typeof(Prioritizable), nameof(Prioritizable.SetMasterPriority))]
		public static class PriorityGate
		{
			public static bool Prefix(Prioritizable __instance)
			{
				if (!MultiplayerSession.IsHostInSession || !PacketContext.HasSender)
					return true;

				return Allow("priority", __instance.gameObject);
			}
		}

		/// <summary>
		/// Building actions: deconstruction stays open to everyone; cancelling a construction is
		/// reserved for the player who ordered it.
		/// </summary>
		[HarmonyPatch(typeof(BuildingActionPacket), nameof(BuildingActionPacket.OnDispatched))]
		public static class CancelConstructGate
		{
			public static bool Prefix(BuildingActionPacket __instance)
			{
				using var _ = Profiler.Scope();

				if (__instance.Action != BuildingActionKind.CancelConstruct || !MultiplayerSession.IsHostInSession)
					return true;

				var actor = PlayerId.CurrentSender;
				if (!actor.IsValid || !NetworkIdentityRegistry.TryGet(__instance.NetId, out var identity) || identity == null)
					return true;

				var orderer = ErrandOrderStore.OrdererFor(identity.gameObject, "Build");
				if (ErrandRules.Agrees(actor, orderer))
					return true;

				OwnershipLog.Denied("cancel-construct", actor, __instance.NetId, orderer);
				return false;
			}
		}
	}
}
