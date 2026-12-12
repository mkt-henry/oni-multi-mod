using System;
using HarmonyLib;
using ONI_Together.Networking;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.DuplicantActions;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ONI_Together.Patches.Permissions
{
	/// <summary>
	/// Client-side convenience: stops direct-control UI actions on another player's duplicant before
	/// they are sent, and says why (Phase 9d).
	/// </summary>
	/// <remarks>
	/// The host still enforces the rule in <see cref="DuplicantControlPermissionPatches"/>; this only
	/// spares the player a click that would be refused anyway, and keeps the client from applying a
	/// change locally that the host will never accept (upstream applies priorities and skills on the
	/// client first, then sends them).
	/// <para>
	/// Clients only. The host's own UI is not restricted here, matching the host-side rule that the
	/// host's locally issued commands need no permission. Unowned duplicants stay open to everyone.
	/// </para>
	/// </remarks>
	public static class LocalControlGuardPatches
	{
		/// <summary>True when the local client may not directly control this object.</summary>
		internal static bool IsForeign(GameObject go, out int netId, out PlayerId owner)
		{
			netId = 0;
			owner = PlayerId.None;

			if (!MultiplayerSession.IsClient || go == null)
				return false;

			if (!go.TryGetComponent<NetworkIdentity>(out var identity) || identity.NetId == 0)
				return false;

			netId = identity.NetId;
			if (PermissionService.Instance.CanDirectControl(PlayerId.Local, netId))
				return false;

			OwnershipRegistry.Instance.TryGetOwner(netId, out owner);
			return true;
		}

		private static bool Guard(string command, GameObject go)
		{
			if (!IsForeign(go, out int netId, out var owner))
				return true;

			RefusalNotice.Show(command, go, netId, owner, fromHost: false);
			return false;
		}

		/// <summary>The "Move To" button on a duplicant (and on movable objects) activates this tool.</summary>
		[HarmonyPatch(typeof(MoveToLocationTool), nameof(MoveToLocationTool.Activate), new[] { typeof(Navigator) })]
		public static class MoveNavigator
		{
			public static bool Prefix(Navigator navigator)
				=> navigator == null || Guard("move", navigator.gameObject);
		}

		[HarmonyPatch(typeof(MoveToLocationTool), nameof(MoveToLocationTool.Activate), new[] { typeof(Movable) })]
		public static class MoveMovable
		{
			public static bool Prefix(Movable movable)
				=> movable == null || Guard("move", movable.gameObject);
		}

		/// <summary>Clicking a skill in the Skills screen masters it for the selected duplicant.</summary>
		[HarmonyPatch(typeof(SkillWidget), nameof(SkillWidget.OnPointerClick))]
		public static class SkillClick
		{
			public static bool Prefix(PointerEventData eventData, SkillsScreen ___skillsScreen)
			{
				try
				{
					if (!MultiplayerSession.IsClient || eventData == null || eventData.button != PointerEventData.InputButton.Left || ___skillsScreen == null)
						return true;

					___skillsScreen.GetMinionIdentity(___skillsScreen.CurrentlySelectedMinion, out var minion, out _);
					if (minion == null || !IsForeign(minion.gameObject, out int netId, out var owner))
						return true;

					KMonoBehaviour.PlaySound(GlobalAssets.GetSound("Negative"));
					RefusalNotice.Show("skill", minion.gameObject, netId, owner, fromHost: false);
					return false;
				}
				catch (Exception)
				{
					// Never break the Skills screen over a convenience check; the host still enforces.
					return true;
				}
			}
		}

		/// <summary>
		/// Marks a priority change that came from the Priorities (Jobs) screen. Every edit there ends in
		/// ChoreConsumer.SetPersonalPriority, which is also called by the game itself (new duplicants,
		/// defaults) - only the user's edits should be refused.
		/// </summary>
		[HarmonyPatch]
		public static class JobsScreenScope
		{
			[ThreadStatic] internal static int Depth;
			[ThreadStatic] internal static bool NoticeShown;

			public static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
			{
				yield return AccessTools.Method(typeof(JobsTableScreen), "ChangePersonalPriority", new[] { typeof(object), typeof(int) });
				yield return AccessTools.Method(typeof(JobsTableScreen), "ChangeColumnPriority", new[] { typeof(object), typeof(int) });
				yield return AccessTools.Method(typeof(JobsTableScreen), "ChangeRowPriority", new[] { typeof(object), typeof(int) });
				yield return AccessTools.Method(typeof(JobsTableScreen), "OnResetSettingsClicked");
			}

			public static void Prefix()
			{
				if (Depth++ == 0)
					NoticeShown = false;
			}

			public static Exception Finalizer(Exception __exception)
			{
				if (Depth > 0)
					Depth--;
				return __exception;
			}
		}

		/// <summary>
		/// Refuses a Priorities-screen edit on someone else's duplicant. Also suppresses upstream's
		/// ChoreConsumerPatch postfix (which would send the change to the host) via the same
		/// IsApplying flag upstream uses for packets it is applying; the flag is restored after every
		/// other postfix has run.
		/// </summary>
		[HarmonyPatch(typeof(ChoreConsumer), nameof(ChoreConsumer.SetPersonalPriority))]
		[HarmonyPriority(Priority.Last)]
		public static class PriorityGuard
		{
			public static bool Prefix(ChoreConsumer __instance, out bool __state)
			{
				__state = false;

				if (JobsScreenScope.Depth == 0 || __instance == null)
					return true;

				if (!IsForeign(__instance.gameObject, out int netId, out var owner))
					return true;

				if (!JobsScreenScope.NoticeShown)
				{
					JobsScreenScope.NoticeShown = true;
					RefusalNotice.Show("priority", __instance.gameObject, netId, owner, fromHost: false);
				}

				if (!DuplicantPriorityPacket.IsApplying)
				{
					DuplicantPriorityPacket.IsApplying = true;
					__state = true;
				}

				return false;
			}

			public static void Postfix(bool __state)
			{
				if (__state)
					DuplicantPriorityPacket.IsApplying = false;
			}
		}
	}
}
