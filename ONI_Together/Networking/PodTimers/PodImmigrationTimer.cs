using System;

namespace ONI_Together.Networking.PodTimers
{
	/// <summary>
	/// The printing timer of one printing pod: the three values vanilla keeps once, on the
	/// <c>Immigration</c> singleton, for the whole colony.
	/// </summary>
	public struct PodTimerState
	{
		public bool Initialized;
		public float TimeBeforeSpawn;
		public bool Available;
		public int SpawnIdx;

		public override string ToString()
			=> $"init={Initialized} time={TimeBeforeSpawn:0.0} available={Available} idx={SpawnIdx}";
	}

	/// <summary>
	/// Timer bookkeeping for per-pod printing, kept free of Unity and game objects so it can be unit
	/// tested.
	/// </summary>
	/// <remarks>
	/// Every rule mirrors the decompiled <c>Immigration</c> class (Immigration.cs) line for line, so a
	/// pod running on its own advances exactly as the colony-wide timer would have:
	/// <list type="bullet">
	/// <item><see cref="Tick"/> is <c>Immigration.Sim200ms</c>.</item>
	/// <item><see cref="End"/> is <c>Immigration.EndImmigration</c>.</item>
	/// <item><see cref="TotalWaitTime"/> is <c>Immigration.GetTotalWaitTime</c>.</item>
	/// <item><see cref="Fresh"/> is what <c>Immigration.OnPrefabInit</c> leaves on a new colony.</item>
	/// </list>
	/// </remarks>
	public static class PodImmigrationTimer
	{
		/// <summary>Interval slot for a spawn index; the last interval repeats forever.</summary>
		public static int IntervalIndex(int spawnIdx, int intervalCount)
		{
			if (intervalCount <= 0) return 0;
			if (spawnIdx < 0) return 0;
			return Math.Min(spawnIdx, intervalCount - 1);
		}

		/// <summary>A pod that has never printed: first interval, nothing ready.</summary>
		public static PodTimerState Fresh(float[] spawnInterval)
		{
			return new PodTimerState
			{
				Initialized = true,
				SpawnIdx = 0,
				Available = false,
				TimeBeforeSpawn = IntervalAt(spawnInterval, 0),
			};
		}

		/// <summary>
		/// Takes over the colony-wide timer. Used once, for the pod that existed before split printing
		/// began, so a legacy save keeps the progress it already had.
		/// </summary>
		public static PodTimerState FromGlobal(float timeBeforeSpawn, bool available, int spawnIdx)
		{
			return new PodTimerState
			{
				Initialized = true,
				TimeBeforeSpawn = timeBeforeSpawn,
				Available = available,
				SpawnIdx = spawnIdx,
			};
		}

		/// <summary>
		/// Advances the timer by <paramref name="dt"/> seconds.
		/// </summary>
		/// <param name="halted">Vanilla stops the timer while no pod is operational; here, while this pod is not.</param>
		/// <param name="authoritative">
		/// Only the host decides that a print is ready. A client counts down so its meter moves smoothly
		/// but waits for the host to say the pod is ready.
		/// </param>
		/// <returns>True if the pod became ready on this tick.</returns>
		public static bool Tick(ref PodTimerState state, float dt, bool halted, bool authoritative)
		{
			if (!state.Initialized) return false;
			if (halted || state.Available) return false;

			state.TimeBeforeSpawn = Math.Max(state.TimeBeforeSpawn - dt, 0f);

			if (authoritative && state.TimeBeforeSpawn <= 0f)
			{
				state.Available = true;
				return true;
			}

			return false;
		}

		/// <summary>
		/// Closes the current print (accepted or rejected) and starts the next interval.
		/// </summary>
		/// <returns>The spawn table entry vanilla returns from EndImmigration.</returns>
		public static int End(ref PodTimerState state, float[] spawnInterval, int[] spawnTable)
		{
			state.Initialized = true;
			state.Available = false;
			state.SpawnIdx++;
			state.TimeBeforeSpawn = IntervalAt(spawnInterval, state.SpawnIdx);

			if (spawnTable == null || spawnTable.Length == 0)
				return 0;
			return spawnTable[IntervalIndex(state.SpawnIdx, spawnTable.Length)];
		}

		/// <summary>Length of the interval the pod is currently counting down.</summary>
		public static float TotalWaitTime(PodTimerState state, float[] spawnInterval)
			=> IntervalAt(spawnInterval, state.SpawnIdx);

		/// <summary>Makes a print ready now, without advancing the spawn index.</summary>
		public static void ForceReady(ref PodTimerState state)
		{
			state.Initialized = true;
			state.TimeBeforeSpawn = 0f;
			state.Available = true;
		}

		/// <summary>
		/// Remembers that the owner has had duplicants, which is what arms wipe recovery.
		/// </summary>
		/// <remarks>
		/// Without this a player whose starting crew has not been handed over yet would read as wiped
		/// out and get a free print straight away.
		/// </remarks>
		public static void TrackDuplicants(ref bool hadDuplicants, int livingCount)
		{
			if (livingCount > 0)
				hadDuplicants = true;
		}

		/// <summary>
		/// Whether the owner has lost every duplicant and should be offered a print immediately.
		/// </summary>
		/// <remarks>
		/// One shot per wipe: the caller disarms <paramref name="hadDuplicants"/> when it fires, and it
		/// re-arms once the owner has a living duplicant again. Firing on every tick while the count is
		/// zero would let a player take care package after care package with no wait.
		/// </remarks>
		public static bool NeedsWipeRecovery(bool hadDuplicants, int livingCount, bool available)
			=> hadDuplicants && livingCount <= 0 && !available;

		/// <summary>
		/// Whether the host should tell clients about a change.
		/// </summary>
		/// <remarks>
		/// State changes (ready, index advanced, first initialisation) go out at once. The countdown
		/// itself is only refreshed on a heartbeat, because clients count down locally in between.
		/// </remarks>
		public static bool ShouldBroadcast(PodTimerState before, PodTimerState after, float secondsSinceLastSend, float heartbeatSeconds)
		{
			if (before.Initialized != after.Initialized) return true;
			if (before.Available != after.Available) return true;
			if (before.SpawnIdx != after.SpawnIdx) return true;
			return secondsSinceLastSend >= heartbeatSeconds;
		}

		private static float IntervalAt(float[] spawnInterval, int spawnIdx)
		{
			if (spawnInterval == null || spawnInterval.Length == 0)
				return float.PositiveInfinity;
			return spawnInterval[IntervalIndex(spawnIdx, spawnInterval.Length)];
		}
	}
}
