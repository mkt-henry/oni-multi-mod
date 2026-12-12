namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Player-facing text for the ownership UI (owner labels, refusal notices).
	/// </summary>
	/// <remarks>
	/// Kept here rather than in the shared STRINGS.cs so this branch does not edit a file every other
	/// feature also edits. Plain English constants in the STRINGS style; move them into STRINGS.cs
	/// (as LocString) if translation is ever wanted.
	/// </remarks>
	public static class OwnershipStrings
	{
		// Owner label on the details panel and hover card.
		public const string OWNER_LABEL = "Owner: {0}";
		public const string OWNER_LABEL_OFFLINE = "Owner: {0} (offline)";
		public const string OWNER_TOOLTIP_DUPLICANT = "This duplicant belongs to {0}.\nOnly {0} can give it direct orders (move, skills, priorities).";
		public const string OWNER_TOOLTIP_OTHER = "This belongs to {0}.";
		public const string UNKNOWN_PLAYER = "Player #{0}";
		public const string HOVER_OWNER_TAG = "[{0}]";

		// Refusal notices. {0} = what was attempted, {1} = target, {2} = owner.
		public const string REFUSED = "Can't {0} {1}: owned by {2}.";
		public const string REFUSED_TARGET_FALLBACK = "that duplicant";
		public const string REFUSED_OWNER_FALLBACK = "another player";

		public const string ACTION_MOVE = "give move orders to";
		public const string ACTION_SKILL = "assign skills to";
		public const string ACTION_PRIORITY = "change the priorities of";
		public const string ACTION_GENERIC = "command";

		/// <summary>Verb phrase for a command id as used by the permission patches ("move", "skill", "priority").</summary>
		public static string ActionText(string command)
		{
			switch (command)
			{
				case "move": return ACTION_MOVE;
				case "skill": return ACTION_SKILL;
				case "priority": return ACTION_PRIORITY;
				default: return ACTION_GENERIC;
			}
		}
	}
}
