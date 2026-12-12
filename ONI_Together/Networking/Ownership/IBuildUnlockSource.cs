namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Answers whether a player has researched what a building needs.
	/// </summary>
	/// <remarks>
	/// Separate from <see cref="IOwnershipRegistry"/> because research is per player, not per object,
	/// and separate from the research code itself so <see cref="PermissionService"/> stays testable
	/// without the game database.
	/// </remarks>
	public interface IBuildUnlockSource
	{
		bool IsUnlockedFor(PlayerId actor, string buildingDefId);
	}
}
