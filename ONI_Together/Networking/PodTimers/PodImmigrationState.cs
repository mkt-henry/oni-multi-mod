using KSerialization;

namespace ONI_Together.Networking.PodTimers
{
	/// <summary>
	/// The printing timer of one printing pod, stored on the pod itself.
	/// </summary>
	/// <remarks>
	/// Vanilla keeps one timer and one spawn index on the <c>Immigration</c> singleton
	/// (Immigration.cs: <c>timeBeforeSpawn</c>, <c>bImmigrantAvailable</c>, <c>spawnIdx</c>). With a pod
	/// per player that would make every player wait for everyone else's prints, so each owned pod
	/// carries its own copy here, and <see cref="PodImmigrationService"/> swaps it into the singleton
	/// whenever game code asks about that pod.
	/// <para>
	/// Serialised with KSerialization so the timers survive save/load, and so a client receiving the
	/// host's save (join or hard sync) starts from the host's values. Put on the pod prefab by
	/// <c>PodImmigrationPrefabPatch</c> for the same reason <c>OwnershipComponent</c> is: saved values
	/// only load into components that already exist on the instantiated prefab.
	/// </para>
	/// <para>
	/// Inert on unowned pods and outside a session - nothing reads it, and vanilla's colony-wide timer
	/// runs untouched.
	/// </para>
	/// </remarks>
	[SerializationConfig(MemberSerialization.OptIn)]
	public class PodImmigrationState : KMonoBehaviour
	{
		/// <summary>False until the pod has a timer of its own; the first split-mode tick sets it up.</summary>
		[Serialize]
		public bool Initialized;

		[Serialize]
		public float TimeBeforeSpawn;

		[Serialize]
		public bool ImmigrantAvailable;

		[Serialize]
		public int SpawnIdx;

		/// <summary>Whether the owner has had a living duplicant since the last wipe recovery.</summary>
		[Serialize]
		public bool HadDuplicants;

		public PodTimerState Timer
		{
			get => new PodTimerState
			{
				Initialized = Initialized,
				TimeBeforeSpawn = TimeBeforeSpawn,
				Available = ImmigrantAvailable,
				SpawnIdx = SpawnIdx,
			};
			set
			{
				Initialized = value.Initialized;
				TimeBeforeSpawn = value.TimeBeforeSpawn;
				ImmigrantAvailable = value.Available;
				SpawnIdx = value.SpawnIdx;
			}
		}

		public override void OnCleanUp()
		{
			PodImmigrationService.Forget(this);
			base.OnCleanUp();
		}
	}
}
