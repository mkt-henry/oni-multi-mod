using ONI_Together.Networking.Ownership;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// Build unlocks read from a <see cref="PlayerResearchBook"/>. Pure, so the R2 rule is unit testable.
	/// </summary>
	/// <remarks>
	/// A player with no research recorded has researched nothing, so only ungated buildings are open
	/// to them - the same as a fresh vanilla colony.
	/// </remarks>
	public sealed class BookBuildUnlockSource : IBuildUnlockSource
	{
		private readonly PlayerResearchBook _book;
		private readonly ITechCatalog _catalog;

		public BookBuildUnlockSource(PlayerResearchBook book, ITechCatalog catalog)
		{
			_book = book;
			_catalog = catalog;
		}

		public bool IsUnlockedFor(PlayerId actor, string buildingDefId)
		{
			if (!_catalog.TryGetUnlockingTech(buildingDefId, out var techId))
				return true;

			return _book.TryGet(actor, out var state) && state.IsComplete(techId);
		}
	}

	/// <summary>
	/// Build unlocks as the host sees them in a running game.
	/// </summary>
	/// <remarks>
	/// The player whose research is loaded into vanilla Research (the host, on the host) is answered
	/// by vanilla TechItems.IsTechItemComplete, exactly what that player's own build menu shows.
	/// Everyone else is answered from the book. Outside a session everything is allowed, so single
	/// player keeps vanilla's own gate (PlanScreen) and nothing else.
	/// </remarks>
	public sealed class GameBuildUnlockSource : IBuildUnlockSource
	{
		public static readonly GameBuildUnlockSource Instance = new GameBuildUnlockSource();

		private GameBuildUnlockSource()
		{
		}

		public bool IsUnlockedFor(PlayerId actor, string buildingDefId)
		{
			if (!PlayerResearchService.SplitActive)
				return true;

			// Sandbox and debug instant build bypass research in vanilla PlanScreen.TechRequirementsMet too.
			if (Game.Instance != null && Game.Instance.SandboxModeActive)
				return true;

			if (DebugHandler.InstantBuildMode)
				return true;

			if (Db.Get() == null)
				return true;

			if (!actor.IsValid || PlayerResearchService.IsLocalResearch(actor))
				return Db.Get().TechItems.IsTechItemComplete(buildingDefId);

			var item = Db.Get().TechItems.TryGet(buildingDefId);
			if (item == null)
				return true;

			// POI unlocks (DLC) are stored on vanilla TechInstances and stay world-wide.
			if (item.isPOIUnlock && IsPoiUnlocked(item))
				return true;

			var store = PlayerResearchStore.Instance;
			if (store == null)
				return false;

			PlayerResearchService.EnsureHostOwnership();
			return new BookBuildUnlockSource(store.Book, GameTechCatalog.Instance).IsUnlockedFor(actor, buildingDefId);
		}

		private static bool IsPoiUnlocked(TechItem item)
		{
			var tech = Db.Get().Techs.TryGet(item.parentTechId);
			var instance = tech != null && Research.Instance != null ? Research.Instance.Get(tech) : null;
			return instance != null && instance.UnlockedPOITechIds.Contains(item.Id);
		}
	}
}
