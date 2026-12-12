using System.Collections.Generic;
using ONI_Together.DebugTools;
using ONI_Together.Networking.Components;
using ONI_Together.Networking.Ownership;
using ONI_Together.Networking.Packets.Architecture;
using Shared.Profiling;
using UnityEngine;

namespace ONI_Together.Networking.PodTimers
{
	/// <summary>
	/// Gives every owned printing pod its own printing timer (plan §2.5 G4) and offers a print at once
	/// to a player who has lost every duplicant (Phase 10, wipe recovery).
	/// </summary>
	/// <remarks>
	/// Vanilla has one timer for the colony, on the <c>Immigration</c> singleton, and every reader -
	/// <c>Telepad.Update</c>, the pod meter, <c>TelepadSideScreen</c>, <c>ImmigrantScreen</c>,
	/// <c>Telepad.OnAcceptDelivery</c>/<c>RejectAll</c> through <c>EndImmigration</c> - asks the
	/// singleton without saying which pod it means. Rewriting all of those would copy a lot of game
	/// code. Instead the singleton becomes a window onto one pod at a time:
	/// <list type="bullet">
	/// <item>Each owned pod keeps its timer in <see cref="PodImmigrationState"/>.</item>
	/// <item>Code that acts on a specific pod runs inside <see cref="Enter"/>/<see cref="Exit"/>, which
	/// loads that pod's values into the singleton and writes them back afterwards.</item>
	/// <item>Between scopes the singleton shows the local player's own pod, so anything that asks
	/// without a pod (the UI) sees "my pod".</item>
	/// <item><c>Immigration.Sim200ms</c> is replaced while split printing is on and ticks every pod.</item>
	/// </list>
	/// <para>
	/// Split printing is on only in a session where at least one pod has an owner. Unowned pods,
	/// singleplayer and legacy co-op saves never enter any of this and keep the vanilla timer.
	/// </para>
	/// <para>
	/// The host decides when a pod is ready and tells clients with <see cref="Packets.World.PodImmigrationSyncPacket"/>;
	/// clients only count down locally so their meters move.
	/// </para>
	/// </remarks>
	public static class PodImmigrationService
	{
		private const float HeartbeatSeconds = 5f;

		/// <summary>Pod whose values are currently held by the Immigration singleton, if any.</summary>
		private static PodImmigrationState _loaded;

		/// <summary>The singleton <see cref="_loaded"/> refers to; a new one means a new world.</summary>
		private static Immigration _loadedInto;

		/// <summary>
		/// True while the singleton still holds what the save gave it rather than any pod's values.
		/// The pod that inherits the colony's progress takes it from here.
		/// </summary>
		private static bool _globalsAreLegacy = true;

		private struct ScopeFrame
		{
			public PodImmigrationState Previous;
			public Telepad Pod;
		}

		private static readonly List<ScopeFrame> _scopes = new List<ScopeFrame>();
		private static readonly Dictionary<PodImmigrationState, float> _lastSent = new Dictionary<PodImmigrationState, float>();
		private static readonly Dictionary<ulong, int> _livingByOwner = new Dictionary<ulong, int>();

		private static int _splitFrame = -1;
		private static bool _splitCached;

		public static void Reset()
		{
			_loaded = null;
			_loadedInto = null;
			_globalsAreLegacy = true;
			_scopes.Clear();
			_lastSent.Clear();
			_splitFrame = -1;
			_splitCached = false;
		}

		public static void Forget(PodImmigrationState state)
		{
			if (ReferenceEquals(_loaded, state))
				_loaded = null;
			_lastSent.Remove(state);
		}

		/// <summary>
		/// Whether per-pod printing is in force: a live session with at least one owned pod.
		/// </summary>
		public static bool IsSplitMode
		{
			get
			{
				if (!MultiplayerSession.InActiveSession || Immigration.Instance == null)
					return false;

				int frame = Time.frameCount;
				if (frame == _splitFrame)
					return _splitCached;

				_splitFrame = frame;
				_splitCached = false;
				foreach (Telepad pod in global::Components.Telepads.Items)
				{
					if (OwnerOf(pod).IsValid)
					{
						_splitCached = true;
						break;
					}
				}
				return _splitCached;
			}
		}

		/// <summary>The pod the innermost scope is about, or null outside any scope.</summary>
		public static Telepad CurrentScopePod => _scopes.Count > 0 ? _scopes[_scopes.Count - 1].Pod : null;

		public static bool InScope => _scopes.Count > 0;

		public static PlayerId OwnerOf(Telepad pod)
		{
			if (pod == null) return PlayerId.None;
			var ownership = pod.GetComponent<OwnershipComponent>();
			return ownership != null && ownership.HasOwner ? ownership.Owner : PlayerId.None;
		}

		public static int NetIdOf(Telepad pod)
		{
			if (pod == null) return 0;
			var identity = pod.GetComponent<NetworkIdentity>();
			return identity != null ? identity.NetId : 0;
		}

		/// <summary>
		/// Whether the local player may open this pod's print screen. UI convenience only; the host
		/// checks again when the choice arrives.
		/// </summary>
		public static bool LocalPlayerMayPrintAt(Telepad pod)
		{
			if (!IsSplitMode) return true;

			int netId = NetIdOf(pod);
			if (netId != 0 && !PermissionService.Instance.CanPrint(PlayerId.Local, netId))
				return false;

			var owner = OwnerOf(pod);
			return !owner.IsValid || owner == PlayerId.Local;
		}

		/// <summary>
		/// True if game code running now is about the pod the local print screen shows, or about no
		/// particular pod. Used to keep one player's print from closing or wiping another player's
		/// open print screen.
		/// </summary>
		public static bool ScopeConcernsLocalScreen()
		{
			if (!IsSplitMode) return true;

			var pod = CurrentScopePod;
			if (pod == null) return true;

			var screen = ImmigrantScreen.instance;
			if (screen == null || screen.Telepad == null) return true;

			return screen.Telepad == pod;
		}

		// ---------------------------------------------------------------- scopes

		/// <summary>
		/// Points the Immigration singleton at <paramref name="pod"/> until the matching <see cref="Exit"/>.
		/// </summary>
		/// <returns>True if a scope was opened; only then must <see cref="Exit"/> be called.</returns>
		public static bool Enter(Telepad pod)
		{
			using var _ = Profiler.Scope();

			if (pod == null || !IsSplitMode) return false;

			var imm = Immigration.Instance;
			ValidateWorld(imm);

			var state = StateFor(pod, imm);
			if (state == null) return false;

			_scopes.Add(new ScopeFrame { Previous = _loaded, Pod = pod });
			Load(imm, state);
			return true;
		}

		/// <summary>Points the singleton at the local player's own pod, for calls that name no pod.</summary>
		public static bool EnterLocal()
		{
			if (!IsSplitMode) return false;
			var pod = LocalPod();
			return pod != null && Enter(pod);
		}

		public static void Exit()
		{
			using var _ = Profiler.Scope();

			if (_scopes.Count == 0) return;

			var frame = _scopes[_scopes.Count - 1];
			_scopes.RemoveAt(_scopes.Count - 1);

			var imm = Immigration.Instance;
			if (imm == null || imm != _loadedInto) return;

			Flush(imm);
			if (frame.Previous != null)
				Apply(imm, frame.Previous);
			else
				_loaded = null;

			if (_scopes.Count == 0)
				RefreshView(imm);
		}

		// ---------------------------------------------------------------- simulation

		/// <summary>
		/// Replacement for <c>Immigration.Sim200ms</c> while split printing is on.
		/// </summary>
		/// <returns>False when the vanilla method must be skipped.</returns>
		public static bool RunSim200ms(Immigration imm, float dt)
		{
			using var _ = Profiler.Scope();

			if (imm == null || !IsSplitMode) return true;

			ValidateWorld(imm);
			EnsureAllInitialized(imm);

			// Whatever game code did to the singleton since the last tick belongs to the loaded pod.
			Flush(imm);

			bool host = MultiplayerSession.IsHost;
			if (host)
				CountLivingDuplicantsByOwner();

			float now = Time.unscaledTime;

			foreach (Telepad pod in global::Components.Telepads.Items)
			{
				var owner = OwnerOf(pod);
				if (!owner.IsValid) continue;

				var state = pod.GetComponent<PodImmigrationState>();
				if (state == null || !state.Initialized) continue;

				var before = state.Timer;
				var timer = before;

				var operational = pod.GetComponent<Operational>();
				bool halted = operational == null || !operational.IsOperational;
				PodImmigrationTimer.Tick(ref timer, dt, halted, authoritative: host);

				if (host)
				{
					_livingByOwner.TryGetValue(owner.Value, out int living);
					bool had = state.HadDuplicants;
					PodImmigrationTimer.TrackDuplicants(ref had, living);

					if (PodImmigrationTimer.NeedsWipeRecovery(had, living, timer.Available))
					{
						PodImmigrationTimer.ForceReady(ref timer);
						had = false;
						OwnershipLog.Event("wipe-recovery", NetIdOf(pod), owner, OwnershipType.PrintingPod,
							pod.GetMyWorldId(), "ready");
					}

					state.HadDuplicants = had;
				}

				state.Timer = timer;

				if (host)
				{
					if (!_lastSent.TryGetValue(state, out float last))
						last = float.NegativeInfinity;

					if (before.Available != timer.Available && timer.Available)
						DebugConsole.Log($"[PodTimer] Pod netId={NetIdOf(pod)} owner={owner.Value} is ready to print (idx={timer.SpawnIdx}).");

					if (PodImmigrationTimer.ShouldBroadcast(before, timer, now - last, HeartbeatSeconds))
					{
						Broadcast(pod, state);
						_lastSent[state] = now;
					}
				}
			}

			// The loaded pod may just have ticked; give the singleton its new values.
			if (_loaded != null)
				Apply(imm, _loaded);
			if (_scopes.Count == 0)
				RefreshView(imm);

			return false;
		}

		/// <summary>Applies the host's view of one pod's timer on a client.</summary>
		public static void ApplyRemote(Telepad pod, PodTimerState timer)
		{
			using var _ = Profiler.Scope();

			var imm = Immigration.Instance;
			if (pod == null || imm == null) return;

			ValidateWorld(imm);
			Flush(imm);

			var state = pod.gameObject.AddOrGet<PodImmigrationState>();
			timer.Initialized = true;
			state.Timer = timer;

			if (_loaded != null)
				Apply(imm, _loaded);
			if (_scopes.Count == 0 && IsSplitMode)
				RefreshView(imm);
		}

		/// <summary>Sends one pod's timer to every client.</summary>
		public static void Broadcast(Telepad pod, PodImmigrationState state)
		{
			if (!MultiplayerSession.IsHostInSession) return;

			int netId = NetIdOf(pod);
			if (netId == 0) return;

			PacketSender.SendToAllClients(new Packets.World.PodImmigrationSyncPacket
			{
				PodNetId = netId,
				TimeBeforeSpawn = state.TimeBeforeSpawn,
				Available = state.ImmigrantAvailable,
				SpawnIdx = state.SpawnIdx,
			});
		}

		// ---------------------------------------------------------------- pod identity

		/// <summary>
		/// The NetId a printing pod should carry.
		/// </summary>
		/// <remarks>
		/// Upstream gave the pod <c>("Telepad_" + worldId).GetHashCode()</c>, one id per asteroid. With a
		/// pod per player two pods share an asteroid, so they collided: the OxySync commands of one pod
		/// were delivered to the other, and the ownership registry held only one of them. Each pod now
		/// takes the deterministic building id NetworkIdentity uses for every other building (cell,
		/// prefab and layer), which host and client compute identically.
		///
		/// This must not depend on whether a session is active: the host spawns its world before it
		/// starts hosting, while a client may load with the session already up, so a session-dependent
		/// choice gave the two machines different ids for the same pod. The NetId has no meaning
		/// outside a session, so single player is unaffected.
		/// </remarks>
		public static int ResolvePodNetId(GameObject pod)
		{
			int legacy = (nameof(Telepad) + "_" + pod.GetMyWorldId()).GetHashCode();
			int deterministic = NetIdHelper.GetDeterministicBuildingId(pod);
			return deterministic != 0 ? deterministic : legacy;
		}

		/// <summary>
		/// Gives the pod its NetId (see <see cref="ResolvePodNetId"/>) and moves its ownership record
		/// along if the id changed.
		/// </summary>
		public static void AssignPodNetId(GameObject pod)
		{
			using var _ = Profiler.Scope();

			var identity = pod.AddOrGet<NetworkIdentity>();
			int previous = identity.NetId;
			int target = ResolvePodNetId(pod);

			identity.OverrideNetId(target);

			if (previous != target)
			{
				var ownership = pod.GetComponent<OwnershipComponent>();
				if (ownership != null)
					ownership.RekeyRegistry(previous);

				if (MultiplayerSession.InActiveSession)
					DebugConsole.Log($"[PodTimer] Printing pod NetId {previous} -> {target} (cell-derived, unique per pod).");
			}
		}

		// ---------------------------------------------------------------- internals

		private static Telepad LocalPod()
		{
			var local = PlayerId.Local;
			foreach (Telepad pod in global::Components.Telepads.Items)
			{
				if (OwnerOf(pod) == local)
					return pod;
			}
			return null;
		}

		private static PodImmigrationState StateFor(Telepad pod, Immigration imm)
		{
			if (!OwnerOf(pod).IsValid) return null;

			var state = pod.gameObject.AddOrGet<PodImmigrationState>();
			if (!state.Initialized)
				EnsureAllInitialized(imm);
			return state;
		}

		/// <summary>
		/// Gives every owned pod a timer of its own.
		/// </summary>
		/// <remarks>
		/// Done for all pods together so the right one inherits: the first time split printing starts,
		/// one host-owned pod takes over the colony's existing timer and spawn index (so an existing
		/// colony does not lose its progress) and every other pod starts a fresh cycle, as a new colony
		/// would. Host and client apply the same rule to the same save, and the host's packets correct
		/// any difference.
		/// </remarks>
		private static void EnsureAllInitialized(Immigration imm)
		{
			bool anyInitialized = false;
			foreach (Telepad pod in global::Components.Telepads.Items)
			{
				if (!OwnerOf(pod).IsValid) continue;
				var existing = pod.GetComponent<PodImmigrationState>();
				if (existing != null && existing.Initialized)
				{
					anyInitialized = true;
					break;
				}
			}

			foreach (Telepad pod in global::Components.Telepads.Items)
			{
				var owner = OwnerOf(pod);
				if (!owner.IsValid) continue;

				var state = pod.gameObject.AddOrGet<PodImmigrationState>();
				if (state.Initialized) continue;

				bool inherit = !anyInitialized && _globalsAreLegacy && owner == PlayerId.Host;
				if (inherit)
				{
					state.Timer = PodImmigrationTimer.FromGlobal(imm.timeBeforeSpawn, imm.bImmigrantAvailable, imm.spawnIdx);
					anyInitialized = true;
				}
				else
				{
					state.Timer = PodImmigrationTimer.Fresh(imm.spawnInterval);
				}

				OwnershipLog.Event("pod-timer-init", NetIdOf(pod), owner, OwnershipType.PrintingPod,
					pod.GetMyWorldId(), inherit ? "inherited" : "fresh");
				DebugConsole.Log($"[PodTimer] Pod netId={NetIdOf(pod)} owner={owner.Value} timer {(inherit ? "inherited from colony" : "started fresh")}: {state.Timer}");

				if (MultiplayerSession.IsHost)
				{
					Broadcast(pod, state);
					_lastSent[state] = Time.unscaledTime;
				}
			}
		}

		private static void CountLivingDuplicantsByOwner()
		{
			_livingByOwner.Clear();
			foreach (MinionIdentity minion in global::Components.LiveMinionIdentities.Items)
			{
				if (minion == null) continue;
				var ownership = minion.GetComponent<OwnershipComponent>();
				if (ownership == null || !ownership.HasOwner) continue;

				ulong owner = ownership.OwnerId;
				_livingByOwner.TryGetValue(owner, out int count);
				_livingByOwner[owner] = count + 1;
			}
		}

		/// <summary>A new Immigration instance means a new world was loaded; nothing loaded carries over.</summary>
		private static void ValidateWorld(Immigration imm)
		{
			if (imm == _loadedInto) return;

			_loadedInto = imm;
			_loaded = null;
			_globalsAreLegacy = true;
			_scopes.Clear();
		}

		/// <summary>Copies the singleton back into the pod it is showing.</summary>
		private static void Flush(Immigration imm)
		{
			if (_loaded == null || imm == null) return;

			var timer = PodImmigrationTimer.FromGlobal(imm.timeBeforeSpawn, imm.bImmigrantAvailable, imm.spawnIdx);
			_loaded.Timer = timer;
		}

		private static void Apply(Immigration imm, PodImmigrationState state)
		{
			imm.timeBeforeSpawn = state.TimeBeforeSpawn;
			imm.bImmigrantAvailable = state.ImmigrantAvailable;
			imm.spawnIdx = state.SpawnIdx;
			_loaded = state;
			_globalsAreLegacy = false;
		}

		private static void Load(Immigration imm, PodImmigrationState state)
		{
			Flush(imm);
			Apply(imm, state);
		}

		/// <summary>Shows the local player's own pod in the singleton, for code that asks about no pod.</summary>
		private static void RefreshView(Immigration imm)
		{
			Flush(imm);

			var pod = LocalPod();
			var state = pod != null ? StateFor(pod, imm) : null;
			if (state != null)
			{
				Apply(imm, state);
				return;
			}

			// No pod of our own (yet): nothing should read as ready, but leave untouched values that
			// still belong to the save and may be inherited later.
			_loaded = null;
			if (!_globalsAreLegacy)
				imm.bImmigrantAvailable = false;
		}
	}
}
