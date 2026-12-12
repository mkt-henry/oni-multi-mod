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
	/// Shows who owns the selected or hovered object, in that player's colour (Phase 9a/9b).
	/// </summary>
	/// <remarks>
	/// Display only, on every machine, and only in a multiplayer session. Unowned objects get no label,
	/// so single player and the shared starting crew look exactly as before.
	/// </remarks>
	public static class OwnerLabelPatches
	{
		/// <summary>
		/// DetailsScreen.UpdateTitle sets the sub-line under the name (skills for duplicants, usually
		/// empty for buildings). Prepend the owner to whatever it set.
		/// </summary>
		[HarmonyPatch(typeof(DetailsScreen), nameof(DetailsScreen.UpdateTitle))]
		public static class DetailsTitle
		{
			public static void Postfix(DetailsScreen __instance, EditableTitleBar ___TabTitle)
			{
				try
				{
					if (!MultiplayerSession.InActiveSession || ___TabTitle == null || ___TabTitle.subtextText == null)
						return;

					if (!OwnerLabels.TryGetOwnerRecord(__instance.target, out var record))
						return;

					string existing = ___TabTitle.subtextText.text;
					string label = OwnerLabels.OwnerLabel(record.Owner);
					string text = string.IsNullOrEmpty(existing) ? label : $"{label}  -  {existing}";

					___TabTitle.SetSubText(text, OwnerLabels.OwnerTooltip(record));
				}
				catch (Exception e)
				{
					DebugConsole.LogWarning($"[Ownership] Owner label failed: {e.Message}");
				}
			}
		}

		/// <summary>
		/// Marks the hover card's per-object loop so the name postfix below only touches hover titles.
		/// </summary>
		[HarmonyPatch(typeof(SelectToolHoverTextCard), nameof(SelectToolHoverTextCard.UpdateHoverElements))]
		public static class HoverScope
		{
			[ThreadStatic] internal static bool Active;

			public static void Prefix() => Active = MultiplayerSession.InActiveSession;

			public static Exception Finalizer(Exception __exception)
			{
				Active = false;
				return __exception;
			}
		}

		/// <summary>
		/// SelectToolHoverTextCard.UpdateHoverElements draws each hovered object's title with
		/// GameUtil.GetUnitFormattedName(go, upperName: true). Append "[OWNER]" in the owner's colour.
		/// </summary>
		[HarmonyPatch(typeof(GameUtil), nameof(GameUtil.GetUnitFormattedName), new[] { typeof(GameObject), typeof(bool) })]
		public static class HoverName
		{
			public static void Postfix(GameObject go, bool upperName, ref string __result)
			{
				if (!HoverScope.Active || !upperName || go == null)
					return;

				if (!OwnerLabels.TryGetOwnerRecord(go, out var record))
					return;

				__result = $"{__result} {OwnerLabels.HoverTag(record.Owner)}";
			}
		}
	}
}
