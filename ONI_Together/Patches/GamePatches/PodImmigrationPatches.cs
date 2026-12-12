using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ONI_Together.DebugTools;
using ONI_Together.Networking;
using ONI_Together.Networking.OxySync.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.PodTimers;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Patches.GamePatches
{
	/// <summary>
	/// Hooks that give each owned printing pod its own print timer and make only its owner able to
	/// take the print. The logic lives in <see cref="PodImmigrationService"/>; these only decide which
	/// pod a piece of game code is about.
	/// </summary>
	/// <remarks>
	/// Every hook is a no-op unless split printing is on (a session with an owned pod), so singleplayer
	/// and unowned pods run the vanilla code untouched.
	/// <para>
	/// Scopes are opened in a prefix and closed in a finalizer, so a throwing original cannot leave the
	/// Immigration singleton pointing at the wrong pod. Postfixes run before finalizers and therefore
	/// still see the scoped pod.
	/// </para>
	/// <para>
	/// Tiny accessors such as <c>Immigration.ImmigrantsAvailable</c> and <c>GetTimeRemaining</c> are
	/// not patched: Mono may inline them into their callers. The callers are scoped instead.
	/// </para>
	/// </remarks>
	public static class PodImmigrationPatches
	{
		/// <summary>Vanilla ticks one colony timer here; in split mode every pod ticks its own.</summary>
		[HarmonyPatch(typeof(Immigration), nameof(Immigration.Sim200ms))]
		public static class ImmigrationSim200msPatch
		{
			public static bool Prefix(Immigration __instance, float dt)
				=> PodImmigrationService.RunSim200ms(__instance, dt);
		}

		/// <summary>
		/// An EndImmigration that names no pod (Printerceptor, debug tools) ends the local player's own.
		/// Calls from inside a pod scope (OnAcceptDelivery, RejectAll) already have their pod.
		/// </summary>
		[HarmonyPatch(typeof(Immigration), nameof(Immigration.EndImmigration))]
		public static class ImmigrationEndScopePatch
		{
			public static void Prefix(out bool __state)
			{
				__state = !PodImmigrationService.InScope && PodImmigrationService.EnterLocal();
			}

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>Portal animation and "new duplicants available" status item of this pod.</summary>
		[HarmonyPatch(typeof(Telepad), nameof(Telepad.Update))]
		public static class TelepadUpdateScopePatch
		{
			public static void Prefix(Telepad __instance, out bool __state)
				=> __state = PodImmigrationService.Enter(__instance);

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>The countdown meter drawn on this pod.</summary>
		[HarmonyPatch(typeof(Telepad.StatesInstance), nameof(Telepad.StatesInstance.UpdateMeter))]
		public static class TelepadMeterScopePatch
		{
			public static void Prefix(Telepad.StatesInstance __instance, out bool __state)
				=> __state = __instance != null && PodImmigrationService.Enter(__instance.master);

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>Rejecting ends this pod's print, not the colony's.</summary>
		[HarmonyPatch(typeof(Telepad), nameof(Telepad.RejectAll))]
		public static class TelepadRejectAllScopePatch
		{
			public static void Prefix(Telepad __instance, out bool __state)
				=> __state = PodImmigrationService.Enter(__instance);

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>
		/// Accepting ends this pod's print. Delivery at this pod and inheritance of its owner are
		/// already handled by DuplicantOwnershipPatch / PrintingPodContext.
		/// </summary>
		[HarmonyPatch(typeof(Telepad), nameof(Telepad.OnAcceptDelivery))]
		public static class TelepadAcceptScopePatch
		{
			public static void Prefix(Telepad __instance, out bool __state)
				=> __state = PodImmigrationService.Enter(__instance);

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>
		/// The pod side screen shows the selected pod's countdown, and only its owner gets the
		/// "view duplicants" button.
		/// </summary>
		[HarmonyPatch(typeof(TelepadSideScreen), "Update")]
		public static class TelepadSideScreenScopePatch
		{
			public static void Prefix(TelepadSideScreen __instance, out bool __state)
				=> __state = __instance != null && PodImmigrationService.Enter(__instance.targetTelepad);

			public static void Postfix(TelepadSideScreen __instance, bool __state)
			{
				if (!__state) return;
				if (__instance.targetTelepad == null) return;
				if (PodImmigrationService.LocalPlayerMayPrintAt(__instance.targetTelepad)) return;

				// Someone else's pod: show its countdown as a label, never the button.
				__instance.SetContentState(true);
			}

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>
		/// Client-side convenience: do not open the print screen of a pod that is not ours. The host
		/// enforces the same rule on the commands below.
		/// </summary>
		[HarmonyPatch(typeof(ImmigrantScreen), nameof(ImmigrantScreen.InitializeImmigrantScreen))]
		public static class ImmigrantScreenOwnerGatePatch
		{
			public static bool Prefix(Telepad telepad)
			{
				using var _ = Profiler.Scope();

				if (telepad == null || PodImmigrationService.LocalPlayerMayPrintAt(telepad))
					return true;

				DebugConsole.Log($"[PodTimer] Not opening the print screen of pod netId={PodImmigrationService.NetIdOf(telepad)}: it belongs to {PodImmigrationService.OwnerOf(telepad).Value}.");
				return false;
			}
		}

		/// <summary>
		/// Host gate and pod scope for the commands that take or refuse a print.
		/// </summary>
		/// <remarks>
		/// Upstream v0.8 turned the selection packets into OxySync commands on PrintingPodSyncer. They
		/// are dispatched inside the command packet, so <see cref="PlayerId.CurrentSender"/> names the
		/// client; a host acting locally calls them directly, without a sender.
		/// </remarks>
		[HarmonyPatch]
		public static class PrintCommandPatch
		{
			public static IEnumerable<MethodBase> TargetMethods()
			{
				yield return AccessTools.Method(typeof(PrintingPodSyncer), "CmdMakeSelection");
				yield return AccessTools.Method(typeof(PrintingPodSyncer), "CmdRejectAll");
			}

			public static bool Prefix(PrintingPodSyncer __instance, MethodBase __originalMethod, out bool __state)
			{
				using var _ = Profiler.Scope();

				__state = false;
				if (__instance == null || !PodImmigrationService.IsSplitMode)
					return true;

				var pod = __instance.GetComponent<Telepad>();
				if (pod == null) return true;

				if (MultiplayerSession.IsHostInSession)
				{
					var actor = PlayerId.CurrentSender;
					if (!actor.IsValid)
						actor = PlayerId.Local; // the host acting on its own

					int podNetId = PodImmigrationService.NetIdOf(pod);
					if (!PermissionService.Instance.CanPrint(actor, podNetId))
					{
						string command = __originalMethod != null && __originalMethod.Name == "CmdRejectAll" ? "reject-print" : "print";
						OwnershipRegistry.Instance.TryGetOwner(podNetId, out var owner);
						OwnershipLog.Denied(command, actor, podNetId, owner);
						return false;
					}
				}

				__state = PodImmigrationService.Enter(pod);
				return true;
			}

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>The close-screen RPC ends this pod's print on every peer.</summary>
		[HarmonyPatch(typeof(PrintingPodSyncer), "RpcCloseScreen")]
		public static class PrintCloseScopePatch
		{
			public static void Prefix(PrintingPodSyncer __instance, out bool __state)
				=> __state = __instance != null && PodImmigrationService.Enter(__instance.GetComponent<Telepad>());

			public static void Finalizer(bool __state)
			{
				if (__state) PodImmigrationService.Exit();
			}
		}

		/// <summary>
		/// Shared card sets ("first opener wins") make no sense when every pod offers its own print to
		/// its own owner, so those commands are ignored in split mode.
		/// </summary>
		[HarmonyPatch]
		public static class SharedOptionsPatch
		{
			public static IEnumerable<MethodBase> TargetMethods()
			{
				yield return AccessTools.Method(typeof(PrintingPodSyncer), "CmdBroadcastOptions");
				yield return AccessTools.Method(typeof(PrintingPodSyncer), "CmdRefreshOptions");
				yield return AccessTools.Method(typeof(PrintingPodSyncer), "RpcOptionsReceived");
				yield return AccessTools.Method(typeof(PrintingPodSyncer), "RpcOptionsRefreshed");
			}

			public static bool Prefix() => !PodImmigrationService.IsSplitMode;
		}

		/// <summary>
		/// Puts <see cref="PodImmigrationState"/> on the pod prefabs so a saved timer loads back, for
		/// the reason documented on HeadquartersOwnershipPrefabPatch.
		/// </summary>
		[HarmonyPatch(typeof(HeadquartersConfig), nameof(HeadquartersConfig.DoPostConfigureComplete))]
		public static class HeadquartersPodTimerPrefabPatch
		{
			public static void Postfix(GameObject go)
			{
				if (go != null) go.AddOrGet<PodImmigrationState>();
			}
		}

		[HarmonyPatch(typeof(ExobaseHeadquartersConfig), nameof(ExobaseHeadquartersConfig.DoPostConfigureComplete))]
		public static class ExobasePodTimerPrefabPatch
		{
			public static void Postfix(GameObject go)
			{
				if (go != null) go.AddOrGet<PodImmigrationState>();
			}
		}
	}
}
