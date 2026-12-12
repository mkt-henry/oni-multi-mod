using System;
using UnityEngine;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// The research station currently producing points, for the duration of that call.
	/// </summary>
	/// <remarks>
	/// Research.AddResearchPoints(type, points) is told what to add but not where it came from, and
	/// plan R1 needs the station to find whose research to credit. Both callers that produce points
	/// at a station - ResearchCenter.ConvertMassToResearchPoints and
	/// NuclearResearchCenterWorkable.OnWorkTick - call it synchronously, so scoping the station
	/// around them lets the AddResearchPoints patch read it. Same technique as PrintingPodContext.
	/// </remarks>
	public static class ResearchCreditContext
	{
		[ThreadStatic]
		private static GameObject _current;

		/// <summary>The station mid-production, or null outside of one.</summary>
		public static GameObject Current => _current;

		/// <summary>Sets the station and returns the previous one, for the caller to restore.</summary>
		public static GameObject Enter(GameObject station)
		{
			var previous = _current;
			_current = station;
			return previous;
		}

		public static void Restore(GameObject previous)
		{
			_current = previous;
		}
	}
}
