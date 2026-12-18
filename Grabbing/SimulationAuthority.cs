using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Grabbing
{
    /// <summary>
    /// Client-side helper for taking a replicated element: a grab, a driven
    /// vehicle, a worn tool. The host is the authority even for an object a
    /// player is using: the client asks to become the element's simulating user,
    /// and the host either grants it (first claim wins) or ignores it. A granted
    /// element ticks, steps and replicates on the using client; on release the
    /// host takes it back.
    /// </summary>
    public static class SimulationAuthority
    {
        public static WorldSession? SessionFor(GameRoot root, IWorldElement element)
        {
            if (root is null || element is null) return null;
            var world = root.GetWorldForElement(element);
            return world is null ? null : root.FindWorldSession(world);
        }

        public static NetworkWorldLink? LinkFor(GameRoot root, IWorldElement element)
            => SessionFor(root, element)?.Link as NetworkWorldLink;

        /// <summary>
        /// True when this peer currently simulates <paramref name="element"/>.
        /// A solo or hosted world with no session simulates everything.
        /// </summary>
        public static bool IsLocalSimulator(GameRoot root, IWorldElement element)
        {
            var session = SessionFor(root, element);
            return session is null || session.IsSimulatedLocally(element);
        }

        /// <summary>
        /// True when another peer (or the host) is simulating this element, so a
        /// local grab has to go through an authority request. False in a solo or
        /// hosted world, where the local peer already simulates everything.
        /// </summary>
        public static bool NeedsClaim(GameRoot root, IWorldElement element)
        {
            var session = SessionFor(root, element);
            return session is not null && !session.IsSimulatedLocally(element);
        }

        /// <summary>
        /// Ask to simulate <paramref name="element"/>: the same action on every
        /// peer, resolved by the authority that owns the session. A client sends
        /// a claim to the host; the host (the arbiter) reclaims directly instead
        /// of asking itself over the network. Returns true when this peer is the
        /// simulating user afterwards, or when the request was accepted.
        /// </summary>
        public static bool Claim(GameRoot root, IWorldElement element)
        {
            var session = SessionFor(root, element);
            if (session is null || session.LocalPlayerId == 0) return false;
            if (session.IsSimulatedLocally(element)) return false;

            // Host/local session: it arbitrates, so taking the element back is a
            // local assignment. Sending a request to itself can never succeed.
            if (session.Authority != WorldAuthority.Remote)
                return session.Link is NetworkWorldLink hostLink
                       && hostLink.AssignSimulatingUser(element, 0);

            return (session.Link as NetworkWorldLink)?.RequestSimulatingUser(element) == true;
        }

        /// <summary>Give the element back, but only if this peer actually owns it.</summary>
        public static void Release(GameRoot root, IWorldElement element)
        {
            var session = SessionFor(root, element);
            if (session is null || session.LocalPlayerId == 0) return;
            if (session.Authorities.GetSimulatingPlayer(session.World, element) != session.LocalPlayerId)
                return;

            (session.Link as NetworkWorldLink)?.ReleaseSimulatingUser(element);
        }
    }
}
