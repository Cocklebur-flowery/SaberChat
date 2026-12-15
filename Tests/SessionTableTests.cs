using System;
using System.Net;
using NUnit.Framework;

namespace SaberChat.Tests
{
    [TestFixture]
    public sealed class SessionTableTests
    {
        [Test]
        public void RepeatJoinFromSameEndpointRefreshesActivityWithoutAllocatingSecondSlot()
        {
            var sessions = new SessionTable(capacity: 2);
            const long firstJoinTime = 1_000, repeatJoinTime = 2_500;

            var first = sessions.Join(new IPEndPoint(IPAddress.Loopback, 40123), firstJoinTime, out bool createdFirst);
            Assert.That(createdFirst, Is.True);
            Assert.That(first, Is.Not.Null);
            Assert.That(first.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(first.Slot, Is.EqualTo((byte)1));
            Assert.That(first.Membership, Is.Not.EqualTo(0u));
            Assert.That(first.LastActivity, Is.EqualTo(firstJoinTime));
            Assert.That(sessions.Directory.Rooms.Count, Is.EqualTo(1));
            var lobby = sessions.Directory.Rooms[0];
            Assert.That(lobby.Id, Is.EqualTo(WorldDirectory.Lobby));
            Assert.That(first.Room, Is.SameAs(lobby));
            Assert.That(lobby.Count, Is.EqualTo(1));

            uint membership = first.Membership;
            var repeated = sessions.Join(new IPEndPoint(IPAddress.Loopback, 40123), repeatJoinTime, out bool createdSecond);
            Assert.That(createdSecond, Is.False, "Duplicate Join packets must reuse the existing session.");
            Assert.That(repeated, Is.SameAs(first));
            Assert.That(repeated.Membership, Is.EqualTo(membership));
            Assert.That(repeated.Room, Is.SameAs(lobby));
            Assert.That(repeated.LastActivity, Is.EqualTo(repeatJoinTime));
            Assert.That(lobby.Count, Is.EqualTo(1));
            Assert.That(sessions.Find(first.Id), Is.SameAs(first));
            Assert.That(sessions[first.Slot], Is.SameAs(first));
            Assert.That(sessions[2], Is.Null, "Repeat Join must not consume another slot.");
        }
    }
}
