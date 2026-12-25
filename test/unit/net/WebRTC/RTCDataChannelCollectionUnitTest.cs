//-----------------------------------------------------------------------------
// Filename: RTCDataChannelCollectionUnitTest.cs
//
// Description: Unit tests for the collection of a peer connection's data channels.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCDataChannelCollectionUnitTest
    {
        /// <summary>
        /// Tests that a channel is in the collection all the while it goes from waiting for the SCTP association
        /// to active. An offer made while it was in neither had no data channel m-line.
        /// </summary>
        [Fact]
        public async Task ChannelBeingActivatedIsAlwaysThere()
        {
            RTCDataChannelCollection channels = null;
            Task<(int Count, int Listed)> seen = null;

            // Asked for as the channel gets its ID: out of the pending ones, and not yet active.
            channels = new RTCDataChannelCollection(useEvenIds: () =>
            {
                seen = Task.Run(() => (channels.Count, channels.Count()));
                seen.Wait(TimeSpan.FromMilliseconds(200));
                return true;
            });

            var channel = new RTCDataChannel(null);
            channels.AddPendingChannel(channel);

            Assert.Same(channel, Assert.Single(channels.ActivatePendingChannels()));
            Assert.Equal((1, 1), await seen);
        }
    }
}
