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
	/// Records, on the host, which player ordered each tool errand and each construction (plan §2.1).
	/// </summary>
	/// <remarks>
	/// Every hook is a postfix on the game method that actually places the mark, not on the tool, so
	/// the same code path serves a remote order (packet dispatch, attributed by PacketContext), the
	/// host's own drag tool and the host's user-menu buttons (attributed by
	/// <see cref="OrderAttributionPatches"/>). The record is a no-op whenever
	/// <see cref="OrderAttribution.Current"/> is unattributed, which covers singleplayer, clients and
	/// marks the game places by itself.
	/// </remarks>
	public static class ErrandOrderPatches
	{
		private static readonly AccessTools.FieldRef<Clearable, bool> IsMarkedForClear =
			AccessTools.FieldRefAccess<Clearable, bool>("isMarkedForClear");

		/// <summary>True while a Clearable is still marked for sweeping.</summary>
		public static bool ClearableIsMarked(Clearable clearable) => clearable != null && IsMarkedForClear(clearable);

		private static void Guard(string hook, System.Action action)
		{
			try
			{
				action();
			}
			catch (Exception ex)
			{
				DebugConsole.LogError($"[ErrandOrder] {hook} failed: {ex}");
			}
		}

		/// <summary>
		/// The store rides on the SaveGame object so it is saved and loaded with it. Added here because
		/// the SaveGame instance already exists when its saved components are read back.
		/// </summary>
		[HarmonyPatch(typeof(SaveGame), "OnPrefabInit")]
		public static class SaveGameStorePatch
		{
			public static void Postfix(SaveGame __instance)
			{
				using var _ = Profiler.Scope();
				__instance.gameObject.AddOrGet<ErrandOrderStore>();
			}
		}

		/// <summary>
		/// Construction order. BuildingDef.Instantiate creates the under-construction blueprint for every
		/// placement path (BuildTool.TryBuild via TryPlace, BaseUtilityBuildTool.BuildPath, TryReplaceTile).
		/// </summary>
		[HarmonyPatch(typeof(BuildingDef), nameof(BuildingDef.Instantiate))]
		public static class BlueprintOrderPatch
		{
			public static void Postfix(BuildingDef __instance, GameObject __result, Vector3 pos)
			{
				using var _ = Profiler.Scope();

				if (__result == null || !MultiplayerSession.IsHostInSession)
					return;

				// Pipes, wires and bridges are the shared-network exception (plan §2.1): anyone may build them.
				if (__instance.isUtility || IsBridge(__instance))
					return;

				Guard("blueprint", () =>
				{
					if (ErrandOrderStore.RecordCurrent(__result, ErrandKind.Build))
						BuildOrderOwnership.Record(Grid.PosToCell(pos), OrderAttribution.Current);
				});
			}
		}

		public static bool IsBridge(BuildingDef def)
		{
			return def.BuildLocationRule == BuildLocationRule.Conduit
				|| def.BuildLocationRule == BuildLocationRule.WireBridge
				|| def.BuildLocationRule == BuildLocationRule.LogicBridge;
		}

		[HarmonyPatch(typeof(DigTool), nameof(DigTool.PlaceDig))]
		public static class DigOrderPatch
		{
			public static void Postfix(GameObject __result)
			{
				using var _ = Profiler.Scope();
				if (__result != null && MultiplayerSession.IsHostInSession)
					Guard("dig", () => ErrandOrderStore.RecordCurrent(__result, ErrandKind.Dig));
			}
		}

		/// <summary>MopTool.OnDragTool puts a MopPlacer into Grid.Objects[cell, 8] when the cell qualifies.</summary>
		[HarmonyPatch(typeof(MopTool), "OnDragTool")]
		public static class MopOrderPatch
		{
			public static void Prefix(int cell, out bool __state)
			{
				__state = MultiplayerSession.IsHostInSession && Grid.IsValidCell(cell) && Grid.Objects[cell, 8] == null;
			}

			public static void Postfix(int cell, bool __state)
			{
				using var _ = Profiler.Scope();
				if (!__state)
					return;

				var placer = Grid.Objects[cell, 8];
				if (placer != null)
					Guard("mop", () => ErrandOrderStore.RecordCurrent(placer, ErrandKind.Mop));
			}
		}

		[HarmonyPatch(typeof(Clearable), nameof(Clearable.MarkForClear))]
		public static class ClearOrderPatch
		{
			public static void Postfix(Clearable __instance, bool restoringFromSave)
			{
				using var _ = Profiler.Scope();
				if (restoringFromSave || !MultiplayerSession.IsHostInSession || !ClearableIsMarked(__instance))
					return;

				Guard("clear", () => ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.Clear));
			}
		}

		[HarmonyPatch(typeof(Clearable), nameof(Clearable.CancelClearing))]
		public static class ClearCancelPatch
		{
			public static void Postfix(Clearable __instance)
			{
				if (MultiplayerSession.IsHostInSession)
					Guard("clear-cancel", () => ErrandOrderStore.ForgetCurrent(__instance.gameObject, ErrandKind.Clear));
			}
		}

		[HarmonyPatch(typeof(HarvestDesignatable), nameof(HarvestDesignatable.SetHarvestWhenReady))]
		public static class HarvestOrderPatch
		{
			public static void Postfix(HarvestDesignatable __instance, bool state)
			{
				using var _ = Profiler.Scope();
				if (!MultiplayerSession.IsHostInSession)
					return;

				Guard("harvest", () =>
				{
					if (state)
						ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.Harvest);
					else
						ErrandOrderStore.ForgetCurrent(__instance.gameObject, ErrandKind.Harvest);
				});
			}
		}

		[HarmonyPatch(typeof(Uprootable), nameof(Uprootable.MarkForUproot))]
		public static class UprootOrderPatch
		{
			public static void Postfix(Uprootable __instance)
			{
				using var _ = Profiler.Scope();
				if (MultiplayerSession.IsHostInSession)
					Guard("uproot", () => ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.Uproot));
			}
		}

		/// <summary>The one-argument overload forwards here, so this sees every capture mark.</summary>
		[HarmonyPatch(typeof(Capturable), nameof(Capturable.MarkForCapture), new Type[] { typeof(bool), typeof(PrioritySetting), typeof(bool) })]
		public static class CaptureOrderPatch
		{
			public static void Postfix(Capturable __instance, bool mark)
			{
				using var _ = Profiler.Scope();
				if (!MultiplayerSession.IsHostInSession)
					return;

				Guard("capture", () =>
				{
					if (mark)
						ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.Capture);
					else
						ErrandOrderStore.ForgetCurrent(__instance.gameObject, ErrandKind.Capture);
				});
			}
		}

		[HarmonyPatch(typeof(FactionAlignment), nameof(FactionAlignment.SetPlayerTargeted))]
		public static class AttackOrderPatch
		{
			public static void Postfix(FactionAlignment __instance, bool state)
			{
				using var _ = Profiler.Scope();
				if (!MultiplayerSession.IsHostInSession)
					return;

				Guard("attack", () =>
				{
					if (state)
						ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.Attack);
					else
						ErrandOrderStore.ForgetCurrent(__instance.gameObject, ErrandKind.Attack);
				});
			}
		}

		[HarmonyPatch(typeof(Disinfectable), nameof(Disinfectable.MarkForDisinfect))]
		public static class DisinfectOrderPatch
		{
			public static void Postfix(Disinfectable __instance)
			{
				using var _ = Profiler.Scope();
				if (MultiplayerSession.IsHostInSession)
					Guard("disinfect", () => ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.Disinfect));
			}
		}

		[HarmonyPatch(typeof(EmptyConduitWorkable), nameof(EmptyConduitWorkable.MarkForEmptying))]
		public static class EmptyPipeOrderPatch
		{
			public static void Postfix(EmptyConduitWorkable __instance)
			{
				using var _ = Profiler.Scope();
				if (MultiplayerSession.IsHostInSession)
					Guard("empty-pipe", () => ErrandOrderStore.RecordCurrent(__instance.gameObject, ErrandKind.EmptyPipe));
			}
		}
	}

	/// <summary>
	/// Marks the host's own input as "the host is giving an order", so marks placed while handling it
	/// are attributed to the host (see <see cref="OrderAttribution"/>).
	/// </summary>
	/// <remarks>
	/// PlayerController forwards every mouse and key event, and the per-frame mouse move during a
	/// drag, to the active InterfaceTool; KButton.SignalClick is how user-menu buttons (harvest toggle,
	/// disinfect, empty pipe, wrangle) fire. Nothing in these paths runs for remote players.
	/// </remarks>
	public static class OrderAttributionPatches
	{
		// Unconditional enter/exit: the counter is harmless outside a session because
		// OrderAttribution.Current checks the session itself, and pairing every prefix with its
		// finalizer keeps the depth balanced even when the original throws.
		private static void Enter() => OrderAttribution.EnterLocalInput();

		private static Exception Exit(Exception exception)
		{
			OrderAttribution.ExitLocalInput();
			return exception;
		}

		[HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OnKeyDown))]
		public static class KeyDownScope
		{
			public static void Prefix() => Enter();
			public static Exception Finalizer(Exception __exception) => Exit(__exception);
		}

		[HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OnKeyUp))]
		public static class KeyUpScope
		{
			public static void Prefix() => Enter();
			public static Exception Finalizer(Exception __exception) => Exit(__exception);
		}

		[HarmonyPatch(typeof(PlayerController), "Update")]
		public static class UpdateScope
		{
			public static void Prefix() => Enter();
			public static Exception Finalizer(Exception __exception) => Exit(__exception);
		}

		[HarmonyPatch(typeof(KButton), nameof(KButton.SignalClick))]
		public static class ButtonScope
		{
			public static void Prefix() => Enter();
			public static Exception Finalizer(Exception __exception) => Exit(__exception);
		}
	}
}
