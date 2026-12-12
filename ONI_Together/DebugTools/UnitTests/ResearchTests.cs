using System.Collections.Generic;
using System.Linq;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.SplitResearch;

namespace ONI_Together.DebugTools.UnitTests
{
	/// <summary>
	/// Covers per-player research bookkeeping (plan G2/R2) on a hand-made tech tree, so nothing here
	/// touches the game database or the live session.
	/// </summary>
	public static class ResearchTests
	{
		private static readonly PlayerId Alice = new PlayerId(3001uL);
		private static readonly PlayerId Bob = new PlayerId(3002uL);

		/// <summary>
		/// Basics (tier 1, 10 basic) -> Power (tier 2, 20 basic) -> Advanced (tier 3, 5 basic + 5 advanced).
		/// Items: Bed by Basics, Battery by Power; Ladder is not gated.
		/// </summary>
		private sealed class FakeCatalog : ITechCatalog
		{
			private readonly Dictionary<string, (int tier, string[] requires, Dictionary<string, float> costs)> _techs =
				new Dictionary<string, (int, string[], Dictionary<string, float>)>
				{
					["Basics"] = (1, new string[0], new Dictionary<string, float> { ["basic"] = 10f }),
					["Power"] = (2, new[] { "Basics" }, new Dictionary<string, float> { ["basic"] = 20f }),
					["Advanced"] = (3, new[] { "Power" }, new Dictionary<string, float> { ["basic"] = 5f, ["advanced"] = 5f }),
				};

			private readonly Dictionary<string, string> _items = new Dictionary<string, string>
			{
				["Bed"] = "Basics",
				["Battery"] = "Power",
			};

			public bool Exists(string techId) => techId != null && _techs.ContainsKey(techId);
			public int Tier(string techId) => _techs[techId].tier;
			public IEnumerable<string> RequiredTechs(string techId) => _techs[techId].requires;
			public IDictionary<string, float> Costs(string techId) => _techs[techId].costs;
			public bool TryGetUnlockingTech(string itemId, out string techId) => _items.TryGetValue(itemId, out techId);
			public IEnumerable<string> AllTechIds => _techs.Keys;
		}

		private static readonly FakeCatalog Catalog = new FakeCatalog();

		[UnitTest(name: "Selecting a target queues its prerequisites by tier", category: "Research")]
		public static UnitTestResult SelectQueuesPrerequisites()
		{
			var state = new PlayerResearchState();
			state.Select("Advanced", Catalog);

			if (!state.Queue.SequenceEqual(new[] { "Basics", "Power", "Advanced" }))
				return UnitTestResult.Fail($"Queue was {string.Join(",", state.Queue)}");

			if (state.ActiveTechId != "Basics" || state.TargetTechId != "Advanced")
				return UnitTestResult.Fail($"active={state.ActiveTechId} target={state.TargetTechId}");

			state.MarkComplete("Basics");
			state.Select("Power", Catalog);
			if (!state.Queue.SequenceEqual(new[] { "Power" }))
				return UnitTestResult.Fail($"Completed prerequisite was queued again: {string.Join(",", state.Queue)}");

			return UnitTestResult.Pass("Queue ordered by tier, completed techs skipped");
		}

		[UnitTest(name: "Cancelling a queued tech clears the queue but keeps points", category: "Research")]
		public static UnitTestResult CancelClearsQueue()
		{
			var state = new PlayerResearchState();
			state.Select("Power", Catalog);
			state.AddPoints("basic", 4f, Catalog);

			if (state.Cancel("Advanced"))
				return UnitTestResult.Fail("Cancelling a tech that is not queued changed the queue");

			if (!state.Cancel("Power") || state.Queue.Count != 0)
				return UnitTestResult.Fail("Queue survived cancelling a queued tech");

			if (state.GetPoints("Basics", "basic") != 4f)
				return UnitTestResult.Fail("Banked points were lost on cancel");

			return UnitTestResult.Pass("Cancel matches vanilla CancelResearch");
		}

		[UnitTest(name: "Points complete the active tech and move on", category: "Research")]
		public static UnitTestResult PointsCompleteAndChain()
		{
			var state = new PlayerResearchState();
			state.Select("Power", Catalog);

			var done = state.AddPoints("basic", 9f, Catalog);
			if (done.Count != 0)
				return UnitTestResult.Fail("Completed before the cost was met");

			done = state.AddPoints("basic", 1f, Catalog);
			if (!done.SequenceEqual(new[] { "Basics" }) || !state.IsComplete("Basics"))
				return UnitTestResult.Fail("Basics did not complete at its cost");

			if (state.ActiveTechId != "Power")
				return UnitTestResult.Fail($"Next active was {state.ActiveTechId}");

			if (state.GetPoints("Basics", "basic") != 0f)
				return UnitTestResult.Fail("The cost was not subtracted");

			state.AddPoints("basic", 20f, Catalog);
			if (!state.IsComplete("Power") || state.Queue.Count != 0)
				return UnitTestResult.Fail("Power did not complete or the queue did not empty");

			// Vanilla drops points when nothing is being researched.
			if (state.AddPoints("basic", 5f, Catalog).Count != 0 || state.TechsWithProgress.Any(t => state.GetPoints(t, "basic") > 0f))
				return UnitTestResult.Fail("Points with no active research were kept");

			return UnitTestResult.Pass("Costs paid, techs completed in order, idle points dropped");
		}

		[UnitTest(name: "A tech needing two research types waits for both", category: "Research")]
		public static UnitTestResult MultiTypeCost()
		{
			var state = new PlayerResearchState();
			state.MarkComplete("Basics");
			state.MarkComplete("Power");
			state.Select("Advanced", Catalog);

			state.AddPoints("basic", 5f, Catalog);
			if (state.IsComplete("Advanced"))
				return UnitTestResult.Fail("Completed with only one research type paid");

			state.AddPoints("advanced", 5f, Catalog);
			if (!state.IsComplete("Advanced"))
				return UnitTestResult.Fail("Did not complete once both types were paid");

			if (!state.IsAllComplete(Catalog))
				return UnitTestResult.Fail("IsAllComplete was false with every tech done");

			return UnitTestResult.Pass("Multi-type cost honoured");
		}

		[UnitTest(name: "Players' research does not leak into each other", category: "Research")]
		public static UnitTestResult PlayersAreIsolated()
		{
			var book = new PlayerResearchBook();
			var alice = book.GetOrCreate(Alice);
			alice.Select("Basics", Catalog);
			alice.AddPoints("basic", 10f, Catalog);

			var bob = book.GetOrCreate(Bob);
			if (bob.IsComplete("Basics") || bob.Queue.Count != 0 || bob.GetPoints("Basics", "basic") != 0f)
				return UnitTestResult.Fail("Bob saw Alice's research");

			bob.Select("Power", Catalog);
			if (alice.Queue.Count != 0)
				return UnitTestResult.Fail("Bob's selection changed Alice's queue");

			return UnitTestResult.Pass("Separate state per player");
		}

		[UnitTest(name: "Research records survive encode and decode", category: "Research")]
		public static UnitTestResult CodecRoundTrip()
		{
			var book = new PlayerResearchBook();
			var alice = book.GetOrCreate(Alice);
			alice.MarkComplete("Basics");
			alice.Select("Advanced", Catalog);
			alice.AddPoints("basic", 7.25f, Catalog);
			book.GetOrCreate(Bob);

			var copy = new PlayerResearchBook();
			int rejected = copy.Decode(book.Encode());
			if (rejected != 0 || copy.Count != 2)
				return UnitTestResult.Fail($"rejected={rejected} count={copy.Count}");

			if (!copy.TryGet(Alice, out var restored))
				return UnitTestResult.Fail("Alice's record was lost");

			if (!restored.IsComplete("Basics") || !restored.Queue.SequenceEqual(alice.Queue) || restored.GetPoints("Power", "basic") != 7.25f)
				return UnitTestResult.Fail($"Restored state differs: {PlayerResearchCodec.Encode(Alice, restored)}");

			if (PlayerResearchCodec.Encode(Alice, restored) != PlayerResearchCodec.Encode(Alice, alice))
				return UnitTestResult.Fail("Re-encoding is not stable");

			if (copy.Decode(new[] { "garbage", "v1|x|||" }) != 2)
				return UnitTestResult.Fail("Malformed records were accepted");

			return UnitTestResult.Pass("Save/wire format round-trips");
		}

		[UnitTest(name: "Build orders follow the orderer's own research", category: "Research")]
		public static UnitTestResult CanOrderBuildPerPlayer()
		{
			var book = new PlayerResearchBook();
			book.GetOrCreate(Alice).MarkComplete("Basics");

			IPermissionService service = new PermissionService(new OwnershipRegistry(), new BookBuildUnlockSource(book, Catalog));

			if (!service.CanOrderBuild(Alice, "Bed"))
				return UnitTestResult.Fail("Alice was refused a building she researched");

			if (service.CanOrderBuild(Bob, "Bed"))
				return UnitTestResult.Fail("Bob was allowed a building only Alice researched");

			if (service.CanOrderBuild(Alice, "Battery"))
				return UnitTestResult.Fail("Alice was allowed a building she has not researched");

			if (!service.CanOrderBuild(Bob, "Ladder") || !service.CanOrderBuild(PlayerId.None, "Ladder"))
				return UnitTestResult.Fail("An ungated building was refused");

			if (!new PermissionService(new OwnershipRegistry()).CanOrderBuild(Bob, "Battery"))
				return UnitTestResult.Fail("A service without research refused a build");

			return UnitTestResult.Pass("R2 enforced per player, ungated items open");
		}
	}
}
