using System.Collections.Generic;
using System.IO;
using System.Text;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.World;
using UnityEngine;

namespace ONI_Together.DebugTools.UnitTests
{
	/// <summary>
	/// Pure logic behind the ownership UI and save/reconnect checks: player colours, the summary log
	/// line, the refusal notice packet and its text. Nothing here touches the live session.
	/// </summary>
	public static class OwnershipUiTests
	{
		private static readonly PlayerId Alice = new PlayerId(76561198000000001uL);
		private static readonly PlayerId Bob = new PlayerId(76561198000000002uL);

		[UnitTest(name: "Player colour is stable for the same id", category: "Ownership UI")]
		public static UnitTestResult ColorIsDeterministic()
		{
			var a1 = PlayerColors.ColorFor(Alice);
			var a2 = PlayerColors.ColorFor(new PlayerId(Alice.Value));

			if (a1 != a2)
				return UnitTestResult.Fail($"Same id gave {a1} then {a2}");

			if (PlayerColors.HexFor(Alice) != PlayerColors.HexFor(new PlayerId(Alice.Value)))
				return UnitTestResult.Fail("Hex differs for the same id");

			return UnitTestResult.Pass($"Alice is #{PlayerColors.HexFor(Alice)}");
		}

		[UnitTest(name: "Neighbouring ids get clearly different colours", category: "Ownership UI")]
		public static UnitTestResult NeighbouringIdsDiffer()
		{
			float ha = PlayerColors.HueFor(Alice);
			float hb = PlayerColors.HueFor(Bob);
			float distance = Mathf.Abs(ha - hb);
			distance = Mathf.Min(distance, 1f - distance);

			// Steam ids of two friends differ only in the low bits; a naive mapping puts them side by side.
			if (distance < 0.02f)
				return UnitTestResult.Fail($"Hues too close: {ha} vs {hb}");

			return UnitTestResult.Pass($"Hue distance {distance:0.000}");
		}

		[UnitTest(name: "Player colours are opaque, in range and readable", category: "Ownership UI")]
		public static UnitTestResult ColorInRange()
		{
			for (ulong id = 1; id < 200; id++)
			{
				var player = new PlayerId(76561198000000000uL + id * 7919uL);
				float hue = PlayerColors.HueFor(player);
				if (hue < 0f || hue >= 1f)
					return UnitTestResult.Fail($"Hue {hue} out of range for {player.Value}");

				var c = PlayerColors.ColorFor(player);
				if (c.a != 1f)
					return UnitTestResult.Fail($"Alpha {c.a} for {player.Value}");

				// Value is fixed at 1, so the brightest channel must be at full.
				if (Mathf.Max(c.r, Mathf.Max(c.g, c.b)) < 0.99f)
					return UnitTestResult.Fail($"Colour too dark for {player.Value}: {c}");
			}

			if (PlayerColors.ColorFor(PlayerId.None) != PlayerColors.Unowned)
				return UnitTestResult.Fail("No owner should be the neutral grey");

			return UnitTestResult.Pass("200 ids in range");
		}

		[UnitTest(name: "Summary counts per player per type", category: "Ownership UI")]
		public static UnitTestResult SummaryCounts()
		{
			var records = new List<OwnershipRecord>
			{
				new OwnershipRecord(1, Alice, OwnershipType.PrintingPod, 0),
				new OwnershipRecord(2, Alice, OwnershipType.Duplicant, 0),
				new OwnershipRecord(3, Alice, OwnershipType.Duplicant, 0),
				new OwnershipRecord(4, Bob, OwnershipType.Duplicant, 0),
				new OwnershipRecord(5, Bob, OwnershipType.Building, 0),
				new OwnershipRecord(6, PlayerId.None, OwnershipType.Duplicant, 0),
				new OwnershipRecord(7, Bob, OwnershipType.None, 0),
			};

			var counts = OwnershipSummary.Count(records);

			if (counts.Count != 2)
				return UnitTestResult.Fail($"Expected 2 players, got {counts.Count}");

			// Sorted by id: Alice first.
			if (counts[0].Owner != Alice || counts[0].Total != 3 || counts[0].Get(OwnershipType.Duplicant) != 2 || counts[0].Get(OwnershipType.PrintingPod) != 1)
				return UnitTestResult.Fail($"Alice counts wrong: {OwnershipSummary.FormatTypes(counts[0])}");

			if (counts[1].Owner != Bob || counts[1].Total != 2 || counts[1].Get(OwnershipType.Building) != 1)
				return UnitTestResult.Fail($"Bob counts wrong: {OwnershipSummary.FormatTypes(counts[1])}");

			var bobOnly = OwnershipSummary.CountFor(records, Bob);
			if (bobOnly.Total != 2)
				return UnitTestResult.Fail($"CountFor(Bob) gave {bobOnly.Total}");

			return UnitTestResult.Pass("Counts correct, invalid owners and type None skipped");
		}

		[UnitTest(name: "Summary log line has a stable shape", category: "Ownership UI")]
		public static UnitTestResult SummaryFormat()
		{
			var records = new List<OwnershipRecord>
			{
				new OwnershipRecord(2, Bob, OwnershipType.Duplicant, 0),
				new OwnershipRecord(1, Alice, OwnershipType.Duplicant, 0),
				new OwnershipRecord(3, Alice, OwnershipType.PrintingPod, 0),
			};

			string line = OwnershipSummary.Format("load-host", OwnershipSummary.Count(records),
				p => p == Alice ? "Alice" : "Bob", "added=0");

			string expected = "[Ownership] Summary context=load-host total=3 players=2 added=0"
				+ $" | {Alice.Value}(Alice): PrintingPod=1 Duplicant=1"
				+ $" | {Bob.Value}(Bob): Duplicant=1";

			if (line != expected)
				return UnitTestResult.Fail($"Got: {line}");

			string empty = OwnershipSummary.Format("rebuild", OwnershipSummary.Count(new List<OwnershipRecord>()), null);
			if (empty != "[Ownership] Summary context=rebuild total=0 players=0")
				return UnitTestResult.Fail($"Empty got: {empty}");

			return UnitTestResult.Pass(line);
		}

		[UnitTest(name: "Refusal notice packet survives a roundtrip", category: "Ownership UI")]
		public static UnitTestResult RefusalPacketRoundtrip()
		{
			var input = new PermissionRefusedPacket { Command = "priority", NetId = -123456, OwnerId = Bob.Value };

			using var ms = new MemoryStream();
			using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
				input.Serialize(w);

			ms.Position = 0;
			var output = new PermissionRefusedPacket();
			using (var r = new BinaryReader(ms, Encoding.UTF8, true))
				output.Deserialize(r);

			if (output.Command != "priority") return UnitTestResult.Fail($"Command mismatch: {output.Command}");
			if (output.NetId != -123456) return UnitTestResult.Fail($"NetId mismatch: {output.NetId}");
			if (output.OwnerId != Bob.Value) return UnitTestResult.Fail($"OwnerId mismatch: {output.OwnerId}");
			if (ms.Position != ms.Length) return UnitTestResult.Fail("Trailing bytes left unread");

			// A null command must still serialise.
			using var ms2 = new MemoryStream();
			using (var w = new BinaryWriter(ms2, Encoding.UTF8, true))
				new PermissionRefusedPacket { Command = null }.Serialize(w);
			ms2.Position = 0;
			var output2 = new PermissionRefusedPacket();
			using (var r = new BinaryReader(ms2, Encoding.UTF8, true))
				output2.Deserialize(r);
			if (output2.Command != string.Empty) return UnitTestResult.Fail("Null command did not become empty");

			return UnitTestResult.Pass("Roundtrip ok");
		}

		[UnitTest(name: "Refusal notice text and throttle", category: "Ownership UI")]
		public static UnitTestResult RefusalText()
		{
			string move = RefusalNotice.Format("move", "Meep", "Bob");
			if (move != "Can't give move orders to Meep: owned by Bob.")
				return UnitTestResult.Fail($"Got: {move}");

			string fallback = RefusalNotice.Format("unknown", null, "");
			if (fallback != "Can't command that duplicant: owned by another player.")
				return UnitTestResult.Fail($"Got: {fallback}");

			var table = new Dictionary<string, float>();
			if (!RefusalNotice.ShouldShow(table, "move:1", 10f)) return UnitTestResult.Fail("First notice suppressed");
			if (RefusalNotice.ShouldShow(table, "move:1", 11f)) return UnitTestResult.Fail("Repeat within throttle shown");
			if (!RefusalNotice.ShouldShow(table, "skill:1", 11f)) return UnitTestResult.Fail("Different key suppressed");
			if (!RefusalNotice.ShouldShow(table, "move:1", 12.5f)) return UnitTestResult.Fail("Notice after throttle suppressed");

			if (OwnerLabels.FallbackName(new PlayerId(76561198000001234uL)) != "Player #1234")
				return UnitTestResult.Fail($"Fallback name: {OwnerLabels.FallbackName(new PlayerId(76561198000001234uL))}");

			return UnitTestResult.Pass("Text and throttle ok");
		}
	}
}
