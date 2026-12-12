using System.Collections.Generic;
using System.Linq;

namespace ONI_Together.Networking.SplitResearch
{
	/// <summary>
	/// One player's research: what is complete, what is queued, and the points put into each tech.
	/// </summary>
	/// <remarks>
	/// Plain data plus the rules vanilla Research applies to it, re-implemented without touching the
	/// game so the host can run them for players whose research is not the one loaded into
	/// Research.Instance. Each rule names the vanilla method it mirrors; when Klei changes one of
	/// those, this is the place that has to follow.
	/// <para>
	/// The queue keeps vanilla's shape: ordered by tier, the active tech is the first entry and the
	/// target the player clicked is the last.
	/// </para>
	/// </remarks>
	public sealed class PlayerResearchState
	{
		private readonly HashSet<string> _completed = new HashSet<string>();
		private readonly List<string> _queue = new List<string>();
		private readonly Dictionary<string, Dictionary<string, float>> _progress = new Dictionary<string, Dictionary<string, float>>();

		public IEnumerable<string> Completed => _completed;

		public IReadOnlyList<string> Queue => _queue;

		/// <summary>Techs with any points recorded against them, complete or not.</summary>
		public IEnumerable<string> TechsWithProgress => _progress.Keys;

		/// <summary>The tech points go into, as Research.GetActiveResearch.</summary>
		public string ActiveTechId => _queue.Count > 0 ? _queue[0] : null;

		/// <summary>The tech the player chose, as Research.GetTargetResearch.</summary>
		public string TargetTechId => _queue.Count > 0 ? _queue[_queue.Count - 1] : null;

		public bool IsComplete(string techId) => techId != null && _completed.Contains(techId);

		public void MarkComplete(string techId)
		{
			if (!string.IsNullOrEmpty(techId))
				_completed.Add(techId);
		}

		public float GetPoints(string techId, string researchType)
		{
			if (techId == null || researchType == null)
				return 0f;

			return _progress.TryGetValue(techId, out var byType) && byType.TryGetValue(researchType, out var points)
				? points
				: 0f;
		}

		public IEnumerable<KeyValuePair<string, float>> GetProgress(string techId)
		{
			if (techId != null && _progress.TryGetValue(techId, out var byType))
				return byType;

			return Enumerable.Empty<KeyValuePair<string, float>>();
		}

		public void SetPoints(string techId, string researchType, float points)
		{
			if (string.IsNullOrEmpty(techId) || string.IsNullOrEmpty(researchType))
				return;

			if (!_progress.TryGetValue(techId, out var byType))
			{
				// Do not create entries just to hold a zero; keeps the saved record small.
				if (points == 0f)
					return;

				byType = new Dictionary<string, float>();
				_progress[techId] = byType;
			}

			byType[researchType] = points;
		}

		/// <summary>
		/// Replaces the queue verbatim, for loading. Use <see cref="Select"/> for a player's choice.
		/// </summary>
		public void SetQueue(IEnumerable<string> techIds)
		{
			_queue.Clear();
			foreach (var id in techIds)
			{
				if (!string.IsNullOrEmpty(id) && !_queue.Contains(id))
					_queue.Add(id);
			}
		}

		/// <summary>
		/// The player picked a research target. Mirrors Research.SetActiveResearch(tech, clearQueue: true)
		/// followed by its CheckBuyResearch.
		/// </summary>
		/// <returns>Techs completed as a consequence (points already banked may cover the new active tech).</returns>
		public List<string> Select(string techId, ITechCatalog catalog)
		{
			_queue.Clear();

			if (techId != null && catalog.Exists(techId))
			{
				AddToQueue(techId, catalog, new HashSet<string>());
				SortQueue(catalog);
			}

			return BuyAffordable(catalog);
		}

		/// <summary>
		/// Mirrors Research.CancelResearch: if the tech is queued at all, the whole queue goes, because
		/// vanilla starts that method with SetActiveResearch(null), which clears it. Banked points stay.
		/// </summary>
		/// <returns>Whether anything changed.</returns>
		public bool Cancel(string techId)
		{
			if (techId == null || !_queue.Contains(techId))
				return false;

			_queue.Clear();
			return true;
		}

		/// <summary>
		/// Credits points to the active tech. Mirrors Research.AddResearchPoints and CheckBuyResearch,
		/// including vanilla dropping the points when nothing is being researched.
		/// </summary>
		/// <returns>Techs completed by these points, in completion order.</returns>
		public List<string> AddPoints(string researchType, float points, ITechCatalog catalog)
		{
			var active = ActiveTechId;
			if (active == null || string.IsNullOrEmpty(researchType))
				return new List<string>();

			SetPoints(active, researchType, GetPoints(active, researchType) + points);
			return BuyAffordable(catalog);
		}

		public bool CanAfford(string techId, ITechCatalog catalog)
		{
			foreach (var cost in catalog.Costs(techId))
			{
				if (GetPoints(techId, cost.Key) < cost.Value)
					return false;
			}

			return true;
		}

		/// <summary>Whether this player has researched what unlocks the item. Ungated items are always unlocked.</summary>
		public bool IsItemUnlocked(string itemId, ITechCatalog catalog)
		{
			if (!catalog.TryGetUnlockingTech(itemId, out var techId))
				return true;

			return IsComplete(techId);
		}

		/// <summary>Mirrors ResearchCenter.IsAllResearchComplete.</summary>
		public bool IsAllComplete(ITechCatalog catalog)
		{
			foreach (var id in catalog.AllTechIds)
			{
				if (!IsComplete(id))
					return false;
			}

			return true;
		}

		public void Clear()
		{
			_completed.Clear();
			_queue.Clear();
			_progress.Clear();
		}

		public PlayerResearchState Clone()
		{
			var copy = new PlayerResearchState();
			copy.CopyFrom(this);
			return copy;
		}

		public void CopyFrom(PlayerResearchState other)
		{
			Clear();
			if (other == null)
				return;

			foreach (var id in other._completed)
				_completed.Add(id);

			_queue.AddRange(other._queue);

			foreach (var tech in other._progress)
				_progress[tech.Key] = new Dictionary<string, float>(tech.Value);
		}

		/// <summary>Mirrors Research.AddTechToQueue: incomplete techs join, prerequisites are followed regardless.</summary>
		private void AddToQueue(string techId, ITechCatalog catalog, HashSet<string> visited)
		{
			// Vanilla recurses without a visited set; the tree is shared by many paths, so this only
			// saves repeat work and does not change the result.
			if (!visited.Add(techId))
				return;

			if (!IsComplete(techId) && !_queue.Contains(techId))
				_queue.Add(techId);

			foreach (var required in catalog.RequiredTechs(techId))
				AddToQueue(required, catalog, visited);
		}

		private void SortQueue(ITechCatalog catalog)
		{
			// Stable, so equal tiers keep the order they were added in.
			var sorted = _queue.OrderBy(catalog.Tier).ToList();
			_queue.Clear();
			_queue.AddRange(sorted);
		}

		/// <summary>
		/// Mirrors CheckBuyResearch and the GetNextTech/SetActiveResearch chain it starts: while the
		/// active tech can be paid for, pay, complete it and move on to the next one.
		/// </summary>
		private List<string> BuyAffordable(ITechCatalog catalog)
		{
			var completed = new List<string>();

			while (_queue.Count > 0)
			{
				var active = _queue[0];
				if (!CanAfford(active, catalog))
					break;

				foreach (var cost in catalog.Costs(active))
					SetPoints(active, cost.Key, GetPoints(active, cost.Key) - cost.Value);

				_completed.Add(active);
				completed.Add(active);
				_queue.RemoveAt(0);
				SortQueue(catalog);
			}

			return completed;
		}
	}
}
