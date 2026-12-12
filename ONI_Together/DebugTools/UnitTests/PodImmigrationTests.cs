using ONI_Together.Networking.PodTimers;

namespace ONI_Together.DebugTools.UnitTests
{
	/// <summary>
	/// Covers the per-pod print timer bookkeeping (plan §2.5 G4) and wipe recovery. Pure values only,
	/// so nothing here touches the live colony's Immigration singleton.
	/// </summary>
	public static class PodImmigrationTests
	{
		// Shaped like vanilla's: short first intervals, then a long one that repeats forever.
		private static readonly float[] Intervals = { 100f, 200f, 300f };
		private static readonly int[] Table = { 1, 1, 2 };

		[UnitTest(name: "Fresh pod starts on the first interval, nothing ready", category: "PodTimers")]
		public static UnitTestResult FreshPod()
		{
			var s = PodImmigrationTimer.Fresh(Intervals);

			if (!s.Initialized) return UnitTestResult.Fail("Fresh state not marked initialised");
			if (s.Available) return UnitTestResult.Fail("Fresh pod already ready");
			if (s.SpawnIdx != 0) return UnitTestResult.Fail($"SpawnIdx {s.SpawnIdx}, expected 0");
			if (s.TimeBeforeSpawn != 100f) return UnitTestResult.Fail($"Time {s.TimeBeforeSpawn}, expected 100");

			return UnitTestResult.Pass("Fresh pod matches a new colony");
		}

		[UnitTest(name: "Tick counts down and the host marks the pod ready at zero", category: "PodTimers")]
		public static UnitTestResult TickToReady()
		{
			var s = PodImmigrationTimer.Fresh(Intervals);

			bool became = PodImmigrationTimer.Tick(ref s, 60f, halted: false, authoritative: true);
			if (became || s.Available) return UnitTestResult.Fail("Ready too early");
			if (s.TimeBeforeSpawn != 40f) return UnitTestResult.Fail($"Time {s.TimeBeforeSpawn}, expected 40");

			became = PodImmigrationTimer.Tick(ref s, 60f, halted: false, authoritative: true);
			if (!became || !s.Available) return UnitTestResult.Fail("Not ready after the interval elapsed");
			if (s.TimeBeforeSpawn != 0f) return UnitTestResult.Fail($"Time {s.TimeBeforeSpawn}, expected clamp to 0");

			// Vanilla stops counting while a print is waiting.
			PodImmigrationTimer.Tick(ref s, 60f, halted: false, authoritative: true);
			if (s.TimeBeforeSpawn != 0f) return UnitTestResult.Fail("Kept counting while ready");

			return UnitTestResult.Pass("Countdown and ready flag behave like Immigration.Sim200ms");
		}

		[UnitTest(name: "Halted pod does not count down", category: "PodTimers")]
		public static UnitTestResult HaltedPod()
		{
			var s = PodImmigrationTimer.Fresh(Intervals);
			PodImmigrationTimer.Tick(ref s, 60f, halted: true, authoritative: true);

			if (s.TimeBeforeSpawn != 100f) return UnitTestResult.Fail($"Halted pod moved to {s.TimeBeforeSpawn}");
			return UnitTestResult.Pass("Halted pod holds its time");
		}

		[UnitTest(name: "Client counts down but never decides a pod is ready", category: "PodTimers")]
		public static UnitTestResult ClientNotAuthoritative()
		{
			var s = PodImmigrationTimer.Fresh(Intervals);
			bool became = PodImmigrationTimer.Tick(ref s, 500f, halted: false, authoritative: false);

			if (became || s.Available) return UnitTestResult.Fail("Client marked the pod ready on its own");
			if (s.TimeBeforeSpawn != 0f) return UnitTestResult.Fail("Client countdown did not move");
			return UnitTestResult.Pass("Readiness left to the host");
		}

		[UnitTest(name: "Uninitialised pod does not tick", category: "PodTimers")]
		public static UnitTestResult UninitialisedDoesNotTick()
		{
			var s = new PodTimerState { TimeBeforeSpawn = 5f };
			bool became = PodImmigrationTimer.Tick(ref s, 10f, halted: false, authoritative: true);

			if (became || s.Available || s.TimeBeforeSpawn != 5f)
				return UnitTestResult.Fail("A pod without a timer of its own was advanced");
			return UnitTestResult.Pass("Waits for initialisation");
		}

		[UnitTest(name: "End advances the spawn index and starts the next interval", category: "PodTimers")]
		public static UnitTestResult EndAdvances()
		{
			var s = PodImmigrationTimer.Fresh(Intervals);
			PodImmigrationTimer.ForceReady(ref s);

			int table = PodImmigrationTimer.End(ref s, Intervals, Table);
			if (s.Available) return UnitTestResult.Fail("Still ready after End");
			if (s.SpawnIdx != 1) return UnitTestResult.Fail($"SpawnIdx {s.SpawnIdx}, expected 1");
			if (s.TimeBeforeSpawn != 200f) return UnitTestResult.Fail($"Time {s.TimeBeforeSpawn}, expected 200");
			if (table != 1) return UnitTestResult.Fail($"Spawn table {table}, expected 1");

			// Past the end of the table the last interval repeats, as in EndImmigration.
			PodImmigrationTimer.End(ref s, Intervals, Table);
			table = PodImmigrationTimer.End(ref s, Intervals, Table);
			if (s.SpawnIdx != 3) return UnitTestResult.Fail($"SpawnIdx {s.SpawnIdx}, expected 3");
			if (s.TimeBeforeSpawn != 300f) return UnitTestResult.Fail($"Time {s.TimeBeforeSpawn}, expected last interval 300");
			if (table != 2) return UnitTestResult.Fail($"Spawn table {table}, expected last entry 2");
			if (PodImmigrationTimer.TotalWaitTime(s, Intervals) != 300f)
				return UnitTestResult.Fail("TotalWaitTime does not clamp to the last interval");

			return UnitTestResult.Pass("End mirrors Immigration.EndImmigration");
		}

		[UnitTest(name: "Two pods keep independent timers", category: "PodTimers")]
		public static UnitTestResult PodsAreIndependent()
		{
			var alice = PodImmigrationTimer.Fresh(Intervals);
			var bob = PodImmigrationTimer.Fresh(Intervals);

			PodImmigrationTimer.Tick(ref alice, 100f, halted: false, authoritative: true);
			PodImmigrationTimer.End(ref alice, Intervals, Table);
			PodImmigrationTimer.Tick(ref bob, 30f, halted: false, authoritative: true);

			if (alice.SpawnIdx != 1 || bob.SpawnIdx != 0)
				return UnitTestResult.Fail($"Spawn indices leaked: alice={alice.SpawnIdx} bob={bob.SpawnIdx}");
			if (bob.TimeBeforeSpawn != 70f)
				return UnitTestResult.Fail($"Bob's time {bob.TimeBeforeSpawn}, expected 70");
			if (bob.Available)
				return UnitTestResult.Fail("Alice's print made Bob's pod ready");

			return UnitTestResult.Pass("One pod's print does not affect another's");
		}

		[UnitTest(name: "Legacy colony progress is inherited unchanged", category: "PodTimers")]
		public static UnitTestResult InheritsGlobal()
		{
			var s = PodImmigrationTimer.FromGlobal(42f, available: true, spawnIdx: 5);

			if (!s.Initialized || s.TimeBeforeSpawn != 42f || !s.Available || s.SpawnIdx != 5)
				return UnitTestResult.Fail($"Got {s}");
			return UnitTestResult.Pass("Colony timer carried over");
		}

		[UnitTest(name: "Wipe recovery fires once when the owner loses every duplicant", category: "PodTimers")]
		public static UnitTestResult WipeRecovery()
		{
			bool had = false;

			// Starting crew not handed over yet: zero duplicants must not count as a wipe.
			PodImmigrationTimer.TrackDuplicants(ref had, 0);
			if (PodImmigrationTimer.NeedsWipeRecovery(had, 0, available: false))
				return UnitTestResult.Fail("Recovery fired for a player who never had duplicants");

			PodImmigrationTimer.TrackDuplicants(ref had, 3);
			if (PodImmigrationTimer.NeedsWipeRecovery(had, 3, available: false))
				return UnitTestResult.Fail("Recovery fired while duplicants are alive");

			if (!PodImmigrationTimer.NeedsWipeRecovery(had, 0, available: false))
				return UnitTestResult.Fail("Recovery did not fire after a wipe");

			if (PodImmigrationTimer.NeedsWipeRecovery(had, 0, available: true))
				return UnitTestResult.Fail("Recovery fired while a print was already waiting");

			var s = PodImmigrationTimer.Fresh(Intervals);
			PodImmigrationTimer.ForceReady(ref s);
			if (!s.Available || s.TimeBeforeSpawn != 0f || s.SpawnIdx != 0)
				return UnitTestResult.Fail($"ForceReady gave {s}");

			// The caller disarms after firing; it must stay disarmed until a duplicant lives again.
			had = false;
			PodImmigrationTimer.TrackDuplicants(ref had, 0);
			if (PodImmigrationTimer.NeedsWipeRecovery(had, 0, available: false))
				return UnitTestResult.Fail("Recovery re-fired without a duplicant in between");

			PodImmigrationTimer.TrackDuplicants(ref had, 1);
			if (!had)
				return UnitTestResult.Fail("Recovery did not re-arm once a duplicant was alive");

			return UnitTestResult.Pass("One immediate print per wipe");
		}

		[UnitTest(name: "Pod timer broadcasts on change and on heartbeat only", category: "PodTimers")]
		public static UnitTestResult BroadcastRule()
		{
			var before = PodImmigrationTimer.Fresh(Intervals);
			var after = before;
			after.TimeBeforeSpawn -= 0.2f;

			if (PodImmigrationTimer.ShouldBroadcast(before, after, 1f, 5f))
				return UnitTestResult.Fail("Plain countdown was sent before the heartbeat");
			if (!PodImmigrationTimer.ShouldBroadcast(before, after, 5f, 5f))
				return UnitTestResult.Fail("Heartbeat was not sent");

			var ready = before;
			PodImmigrationTimer.ForceReady(ref ready);
			if (!PodImmigrationTimer.ShouldBroadcast(before, ready, 0f, 5f))
				return UnitTestResult.Fail("Becoming ready was not sent at once");

			var ended = before;
			PodImmigrationTimer.End(ref ended, Intervals, Table);
			if (!PodImmigrationTimer.ShouldBroadcast(before, ended, 0f, 5f))
				return UnitTestResult.Fail("Spawn index change was not sent at once");

			return UnitTestResult.Pass("Changes sent immediately, countdown on heartbeat");
		}

		[UnitTest(name: "Interval index clamps to the table", category: "PodTimers")]
		public static UnitTestResult IntervalIndexClamps()
		{
			if (PodImmigrationTimer.IntervalIndex(-1, 3) != 0) return UnitTestResult.Fail("Negative index not clamped");
			if (PodImmigrationTimer.IntervalIndex(1, 3) != 1) return UnitTestResult.Fail("In-range index changed");
			if (PodImmigrationTimer.IntervalIndex(9, 3) != 2) return UnitTestResult.Fail("Large index not clamped");
			if (PodImmigrationTimer.IntervalIndex(4, 0) != 0) return UnitTestResult.Fail("Empty table not handled");
			return UnitTestResult.Pass("Clamped like Math.Min(spawnIdx, length - 1)");
		}
	}
}
