using System.Collections.Generic;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// The parts of the tech tree that per-player research bookkeeping needs.
	/// </summary>
	/// <remarks>
	/// Kept behind an interface so <see cref="PlayerResearchState"/> can be exercised by unit tests
	/// with a hand-made tree instead of the game database.
	/// <para>
	/// The namespace is deliberately not called "Research": a namespace of that name anywhere under
	/// ONI_Together.Networking would shadow the game's global Research class in every file of the
	/// enclosing namespaces.
	/// </para>
	/// </remarks>
	public interface ITechCatalog
	{
		bool Exists(string techId);

		/// <summary>Same meaning as Tech.tier; the queue is ordered by it.</summary>
		int Tier(string techId);

		IEnumerable<string> RequiredTechs(string techId);

		/// <summary>Points needed per research type, as Tech.costsByResearchTypeID.</summary>
		IDictionary<string, float> Costs(string techId);

		/// <summary>
		/// The tech that unlocks this item (a building PrefabID or any other tech item id).
		/// False means the item is not gated by research at all.
		/// </summary>
		bool TryGetUnlockingTech(string itemId, out string techId);

		IEnumerable<string> AllTechIds { get; }
	}

	/// <summary>
	/// <see cref="ITechCatalog"/> backed by Db.Get().Techs and Db.Get().TechItems.
	/// </summary>
	public sealed class GameTechCatalog : ITechCatalog
	{
		public static readonly GameTechCatalog Instance = new GameTechCatalog();

		private static readonly Dictionary<string, float> NoCosts = new Dictionary<string, float>();

		private GameTechCatalog()
		{
		}

		private static Tech Get(string techId)
		{
			if (string.IsNullOrEmpty(techId))
				return null;

			return Db.Get().Techs.TryGet(techId);
		}

		public bool Exists(string techId) => Get(techId) != null;

		public int Tier(string techId) => Get(techId)?.tier ?? 0;

		public IEnumerable<string> RequiredTechs(string techId)
		{
			var tech = Get(techId);
			if (tech == null)
				yield break;

			foreach (var required in tech.requiredTech)
				yield return required.Id;
		}

		public IDictionary<string, float> Costs(string techId) => Get(techId)?.costsByResearchTypeID ?? NoCosts;

		public bool TryGetUnlockingTech(string itemId, out string techId)
		{
			techId = null;
			if (string.IsNullOrEmpty(itemId))
				return false;

			// Mirrors TechItems.IsTechItemComplete: an id with no TechItem is not gated.
			var item = Db.Get().TechItems.TryGet(itemId);
			if (item == null || string.IsNullOrEmpty(item.parentTechId))
				return false;

			techId = item.parentTechId;
			return true;
		}

		public IEnumerable<string> AllTechIds
		{
			get
			{
				foreach (var tech in Db.Get().Techs.resources)
					yield return tech.Id;
			}
		}
	}
}
