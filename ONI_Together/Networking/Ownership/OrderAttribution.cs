using System;

namespace ONI_Together.Networking.Ownership
{
	/// <summary>
	/// Answers "which player issued the order being carried out right now" on the host.
	/// </summary>
	/// <remarks>
	/// Remote orders arrive as packets (or OxySync commands) and are attributed through
	/// <see cref="PacketContext"/>. The host's own orders never pass through a packet, so the patches in
	/// <c>OrderAttributionPatches</c> open a <see cref="LocalInput"/> scope around the host's mouse,
	/// keyboard and menu-button handling. Anything outside both - the game re-marking a plant on load,
	/// a sandbox tool, an automation - stays unattributed and therefore open to everyone.
	/// </remarks>
	public static class OrderAttribution
	{
		[ThreadStatic]
		private static int _localInputDepth;

		public static bool LocalInputActive => _localInputDepth > 0;

		/// <summary>The orderer for a mark or placement happening now, or <see cref="PlayerId.None"/>.</summary>
		public static PlayerId Current =>
			ErrandRules.ResolveOrderer(MultiplayerSession.IsHostInSession, PlayerId.CurrentSender, LocalInputActive, PlayerId.Local);

		public static void EnterLocalInput() => _localInputDepth++;

		public static void ExitLocalInput()
		{
			if (_localInputDepth > 0)
				_localInputDepth--;
		}
	}
}
