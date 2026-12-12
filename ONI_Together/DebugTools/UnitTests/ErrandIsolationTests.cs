using System.Collections.Generic;
using ONI_Together.Networking.Ownership;

namespace ONI_Together.DebugTools.UnitTests
{
	/// <summary>
	/// Covers the pure rules behind building ownership and errand isolation (plan §2.1, §2.3).
	/// Nothing here touches the live session or the game world.
	/// </summary>
	public static class ErrandIsolationTests
	{
		private static readonly PlayerId Alice = new PlayerId(3001uL);
		private static readonly PlayerId Bob = new PlayerId(3002uL);
		private static readonly PlayerId Nobody = PlayerId.None;

		[UnitTest(name: "Duplicant may take its owner's errands", category: "Errands")]
		public static UnitTestResult OwnerMayPerform()
		{
			if (!ErrandRules.MayPerform(Alice, false, Alice))
				return UnitTestResult.Fail("Alice's duplicant was refused Alice's errand");

			if (!ErrandRules.MayPerform(Alice, false, Alice, Alice, Alice))
				return UnitTestResult.Fail("Refused when every claim was Alice's");

			return UnitTestResult.Pass("Own errands allowed");
		}

		[UnitTest(name: "Duplicant may not take another player's errand", category: "Errands")]
		public static UnitTestResult ForeignErrandRefused()
		{
			if (ErrandRules.MayPerform(Alice, false, Bob))
				return UnitTestResult.Fail("Alice's duplicant took Bob's errand");

			// Any single foreign claim is enough: Alice's fridge filled from Bob's locker is still Bob's item.
			if (ErrandRules.MayPerform(Alice, false, Alice, Nobody, Bob))
				return UnitTestResult.Fail("A foreign source storage did not block the fetch");

			if (ErrandRules.MayPerform(Alice, false, Nobody, Bob))
				return UnitTestResult.Fail("A foreign sweep order did not block the sweep");

			return UnitTestResult.Pass("Foreign claims refused");
		}

		[UnitTest(name: "Unowned errands and unowned duplicants are open", category: "Errands")]
		public static UnitTestResult UnownedIsOpen()
		{
			if (!ErrandRules.MayPerform(Alice, false, Nobody, Nobody, Nobody))
				return UnitTestResult.Fail("An unclaimed errand was refused");

			if (!ErrandRules.MayPerform(Nobody, false, Bob, Alice))
				return UnitTestResult.Fail("An unowned duplicant was refused");

			return UnitTestResult.Pass("Unowned is open both ways");
		}

		[UnitTest(name: "Deconstruction is open to every duplicant", category: "Errands")]
		public static UnitTestResult DeconstructExempt()
		{
			if (!ErrandRules.IsExemptChoreType("Deconstruct") || !ErrandRules.IsExemptChoreType("Demolish"))
				return UnitTestResult.Fail("Deconstruct/Demolish not exempt");

			foreach (var id in new[] { "Build", "Dig", "Eat", "Fetch", "Harvest", null })
				if (ErrandRules.IsExemptChoreType(id))
					return UnitTestResult.Fail($"'{id}' should not be exempt");

			if (!ErrandRules.MayPerform(Alice, true, Bob, Bob, Bob))
				return UnitTestResult.Fail("Exempt errand was refused");

			return UnitTestResult.Pass("Only deconstruction is exempt");
		}

		[UnitTest(name: "An order only binds the errand it created", category: "Errands")]
		public static UnitTestResult OrderScope()
		{
			var cases = new (ErrandKind kind, string choreId, bool expected)[]
			{
				(ErrandKind.Build, "Build", true),
				(ErrandKind.Build, "BuildFetch", true),
				(ErrandKind.Build, "Repair", false),
				(ErrandKind.Dig, "Dig", true),
				(ErrandKind.Mop, "Mop", true),
				(ErrandKind.Harvest, "Harvest", true),
				(ErrandKind.Harvest, "FarmFetch", false),
				(ErrandKind.Uproot, "Uproot", true),
				(ErrandKind.Capture, "Capture", true),
				(ErrandKind.Attack, "Attack", true),
				(ErrandKind.Disinfect, "Disinfect", true),
				(ErrandKind.Disinfect, "Toilet", false),
				(ErrandKind.EmptyPipe, "EmptyStorage", true),
				(ErrandKind.Clear, "StorageFetch", true),
				(ErrandKind.None, "Dig", false),
			};

			foreach (var c in cases)
				if (ErrandRules.OrderApplies(c.kind, c.choreId) != c.expected)
					return UnitTestResult.Fail($"OrderApplies({c.kind}, {c.choreId}) should be {c.expected}");

			return UnitTestResult.Pass($"{cases.Length} kind/chore pairs matched");
		}

		[UnitTest(name: "Target claim prefers the order over the building owner", category: "Errands")]
		public static UnitTestResult TargetClaimPrecedence()
		{
			if (ErrandRules.TargetClaim(Alice, Bob) != Alice)
				return UnitTestResult.Fail("An applicable order did not take precedence");

			if (ErrandRules.TargetClaim(Nobody, Bob) != Bob)
				return UnitTestResult.Fail("Building owner not used when no order applies");

			if (ErrandRules.TargetClaim(Nobody, Nobody).IsValid)
				return UnitTestResult.Fail("Claim invented from nothing");

			return UnitTestResult.Pass("Order, then owner, then none");
		}

		[UnitTest(name: "Orders are attributed to sender, then host input, else nobody", category: "Errands")]
		public static UnitTestResult Attribution()
		{
			var host = Alice;

			if (ErrandRules.ResolveOrderer(true, Bob, true, host) != Bob)
				return UnitTestResult.Fail("Remote sender not preferred");

			if (ErrandRules.ResolveOrderer(true, Nobody, true, host) != host)
				return UnitTestResult.Fail("Host's own input not attributed to the host");

			if (ErrandRules.ResolveOrderer(true, Nobody, false, host).IsValid)
				return UnitTestResult.Fail("A mark the game made by itself was attributed");

			if (ErrandRules.ResolveOrderer(false, Bob, true, host).IsValid)
				return UnitTestResult.Fail("Attributed outside a hosted session");

			return UnitTestResult.Pass("Attribution order correct");
		}

		[UnitTest(name: "Shared networks and tiles stay public; storage typed as Storage", category: "Errands")]
		public static UnitTestResult BuildingEligibility()
		{
			if (!ErrandRules.IsOwnableBuilding(false, false, false))
				return UnitTestResult.Fail("A plain building is not ownable");

			if (ErrandRules.IsOwnableBuilding(true, false, false))
				return UnitTestResult.Fail("A utility (pipe/wire) became ownable");

			if (ErrandRules.IsOwnableBuilding(false, true, false))
				return UnitTestResult.Fail("A tile became ownable");

			if (ErrandRules.IsOwnableBuilding(false, false, true))
				return UnitTestResult.Fail("A bridge became ownable");

			if (ErrandRules.BuildingOwnershipType(true) != OwnershipType.Storage
				|| ErrandRules.BuildingOwnershipType(false) != OwnershipType.Building)
				return UnitTestResult.Fail("Wrong ownership type");

			return UnitTestResult.Pass("Eligibility and type correct");
		}

		[UnitTest(name: "Duplicants eat and fetch only from their owner's or public storage", category: "Errands")]
		public static UnitTestResult SourceStorage()
		{
			if (!ErrandRules.MayTakeFromSource(Alice, Alice) || !ErrandRules.MayTakeFromSource(Alice, Nobody))
				return UnitTestResult.Fail("Own or public storage refused");

			if (ErrandRules.MayTakeFromSource(Alice, Bob))
				return UnitTestResult.Fail("Ate from another player's fridge");

			if (!ErrandRules.MayTakeFromSource(Nobody, Bob))
				return UnitTestResult.Fail("Unowned duplicant refused");

			if (ErrandRules.IsClaimingType(OwnershipType.Duplicant) || ErrandRules.IsClaimingType(OwnershipType.None))
				return UnitTestResult.Fail("A duplicant's own ownership must not claim errands");

			if (!ErrandRules.IsClaimingType(OwnershipType.Building) || !ErrandRules.IsClaimingType(OwnershipType.Storage))
				return UnitTestResult.Fail("Buildings must claim errands");

			return UnitTestResult.Pass("Source storage rule correct");
		}

		[UnitTest(name: "Order book records, forgets by kind and survives a save round trip", category: "Errands")]
		public static UnitTestResult OrderBookRoundTrip()
		{
			var book = new ErrandOrderBook();

			if (book.Record(10, Nobody, ErrandKind.Dig) || book.Record(-1, Alice, ErrandKind.Dig) || book.Record(10, Alice, ErrandKind.None))
				return UnitTestResult.Fail("Invalid order accepted");

			book.Record(10, Alice, ErrandKind.Dig);
			book.Record(11, Bob, ErrandKind.Build);
			book.Record(12, Alice, ErrandKind.Harvest);
			book.Record(12, Bob, ErrandKind.Harvest); // latest order wins

			if (book.OrdererFor(10, "Dig") != Alice || book.OrdererFor(11, "BuildFetch") != Bob || book.OrdererFor(12, "Harvest") != Bob)
				return UnitTestResult.Fail("Wrong orderer looked up");

			if (book.OrdererFor(11, "Repair").IsValid)
				return UnitTestResult.Fail("Build order leaked into another chore type");

			if (book.Forget(10, ErrandKind.Mop) || !book.Forget(10, ErrandKind.Dig))
				return UnitTestResult.Fail("Forget ignored the kind");

			var ids = new List<int>();
			var orderers = new List<ulong>();
			var kinds = new List<int>();
			book.Export(ids, orderers, kinds);

			var restored = new ErrandOrderBook();
			restored.Import(ids, orderers, kinds);

			if (restored.Count != 2 || restored.OrdererFor(11, "Build") != Bob || restored.OrdererFor(12, "Harvest") != Bob)
				return UnitTestResult.Fail("Round trip lost or changed entries");

			int pruned = restored.Prune(id => id != 11);
			if (pruned != 1 || restored.TryGet(11, out _))
				return UnitTestResult.Fail("Prune did not drop the missing target");

			// Truncated lists from a damaged save load what is consistent instead of throwing.
			var partial = new ErrandOrderBook();
			partial.Import(new List<int> { 1, 2 }, new List<ulong> { Alice.Value }, new List<int> { (int)ErrandKind.Dig, (int)ErrandKind.Dig });
			if (partial.Count != 1)
				return UnitTestResult.Fail("Mismatched lists not handled");

			return UnitTestResult.Pass("Record, forget, export/import and prune behave");
		}
	}
}
