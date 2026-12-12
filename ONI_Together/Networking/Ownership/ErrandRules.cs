namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Which player-issued order an errand target carries. Stored as a byte in saves, so values must
	/// never be renumbered.
	/// </summary>
	public enum ErrandKind : byte
	{
		None = 0,
		Build = 1,
		Dig = 2,
		Mop = 3,
		Clear = 4,
		Harvest = 5,
		Uproot = 6,
		Capture = 7,
		Attack = 8,
		Disinfect = 9,
		EmptyPipe = 10,
	}

	/// <summary>
	/// Pure rules behind errand isolation (plan §2.1) and building ownership (§2.3). No game state is
	/// read here, so everything in this class is covered by unit tests; the Harmony patches only gather
	/// the inputs and act on the answer.
	/// </summary>
	public static class ErrandRules
	{
		/// <summary>
		/// Chore types anyone may do whoever owns the target. Deconstruction is open by design
		/// (plan §2.1 exceptions): taking a building down must never be blocked by its owner being away.
		/// </summary>
		public static bool IsExemptChoreType(string choreTypeId)
		{
			switch (choreTypeId)
			{
				case "Deconstruct":
				case "Demolish":
					return true;
				default:
					return false;
			}
		}

		/// <summary>
		/// The core rule: a duplicant may take an errand only when every claim on it belongs to the
		/// duplicant's owner. Unowned duplicants, exempt errands and unclaimed targets are open.
		/// </summary>
		/// <remarks>Fixed arity rather than params: this runs inside chore selection for every candidate.</remarks>
		public static bool MayPerform(PlayerId duplicantOwner, bool exempt, PlayerId claimA, PlayerId claimB = default, PlayerId claimC = default)
		{
			if (!duplicantOwner.IsValid || exempt)
				return true;

			return Agrees(duplicantOwner, claimA) && Agrees(duplicantOwner, claimB) && Agrees(duplicantOwner, claimC);
		}

		/// <summary>An unowned claim agrees with everyone.</summary>
		public static bool Agrees(PlayerId duplicantOwner, PlayerId claim) => !claim.IsValid || claim == duplicantOwner;

		/// <summary>
		/// Whether an order of <paramref name="kind"/> recorded on a target governs a chore of the given type.
		/// </summary>
		/// <remarks>
		/// Orders only bind the errand they created. A building that was once disinfected on Alice's
		/// order is still Bob's building for every other errand, and a plant Alice marked for harvest
		/// does not make her the owner of its tending.
		/// </remarks>
		public static bool OrderApplies(ErrandKind kind, string choreTypeId)
		{
			switch (kind)
			{
				case ErrandKind.Build: return choreTypeId == "Build" || choreTypeId == "BuildFetch";
				case ErrandKind.Dig: return choreTypeId == "Dig";
				case ErrandKind.Mop: return choreTypeId == "Mop";
				case ErrandKind.Harvest: return choreTypeId == "Harvest";
				case ErrandKind.Uproot: return choreTypeId == "Uproot";
				case ErrandKind.Capture: return choreTypeId == "Capture";
				case ErrandKind.Attack: return choreTypeId == "Attack";
				case ErrandKind.Disinfect: return choreTypeId == "Disinfect";
				case ErrandKind.EmptyPipe: return choreTypeId == "EmptyStorage";
				// Sweeping is a fetch whose source is the marked item; it is matched on the item, not the chore type.
				case ErrandKind.Clear: return true;
				default: return false;
			}
		}

		/// <summary>
		/// The claim an errand's target puts on it: the order that created the errand if there is one,
		/// otherwise the target's owner (building operation, fetch destination).
		/// </summary>
		public static PlayerId TargetClaim(PlayerId applicableOrderer, PlayerId targetOwner)
		{
			return applicableOrderer.IsValid ? applicableOrderer : targetOwner;
		}

		/// <summary>
		/// Who an order is attributed to on the host: the remote sender of the packet being dispatched,
		/// else the host itself when the order came from the host's own input, else nobody (an order
		/// the game raised on its own stays unattributed and therefore open).
		/// </summary>
		public static PlayerId ResolveOrderer(bool isHostInSession, PlayerId packetSender, bool localInputActive, PlayerId localPlayer)
		{
			if (!isHostInSession)
				return PlayerId.None;

			if (packetSender.IsValid)
				return packetSender;

			return localInputActive ? localPlayer : PlayerId.None;
		}

		/// <summary>
		/// Whether a finished building of this shape gets an owner. Pipes, wires, bridges and tiles stay
		/// public so a shared network never belongs to one player (plan §2.1 exceptions).
		/// </summary>
		public static bool IsOwnableBuilding(bool isUtility, bool isTilePiece, bool isBridge)
		{
			return !isUtility && !isTilePiece && !isBridge;
		}

		/// <summary>Storage buildings are recorded as <see cref="OwnershipType.Storage"/>.</summary>
		public static OwnershipType BuildingOwnershipType(bool isStorage)
		{
			return isStorage ? OwnershipType.Storage : OwnershipType.Building;
		}

		/// <summary>
		/// Whether a duplicant may take an item out of a storage owned by <paramref name="sourceOwner"/>
		/// (eating from a fridge, fetching out of a locker).
		/// </summary>
		public static bool MayTakeFromSource(PlayerId duplicantOwner, PlayerId sourceOwner)
		{
			return !duplicantOwner.IsValid || Agrees(duplicantOwner, sourceOwner);
		}

		/// <summary>
		/// Ownership types that make a target claim an errand. A duplicant's own ownership is not a
		/// claim: chores aimed at a duplicant are its own needs or a rescue, which stay open.
		/// </summary>
		public static bool IsClaimingType(OwnershipType type)
		{
			return type != OwnershipType.None && type != OwnershipType.Duplicant;
		}
	}
}
