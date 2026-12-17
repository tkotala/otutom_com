using System.Net;
using System.Net.Sockets;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Net;
using Xunit;

namespace NotesOtuTom.Core.Tests;

public class NetTests
{
    [Fact]
    public async Task Connection_Loopback_Handshake_And_Encrypted_Frames()
    {
        using ConnectionIdentity aliceId = ConnectionIdentity.Generate();
        using ConnectionIdentity bobId = ConnectionIdentity.Generate();
        Assert.NotEqual(aliceId.Id, bobId.Id);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task<Socket> acceptTask = listener.AcceptSocketAsync();
            using Socket clientSocket =
                new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await clientSocket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port));
            using Socket serverSocket = await acceptTask;

            using var clientLink = new TcpTransportLink(
                clientSocket, true, "LAN", "127.0.0.1");
            using var serverLink = new TcpTransportLink(
                serverSocket, false, "LAN", "127.0.0.1");
            using var alice = new Connection(clientLink, aliceId);
            using var bob = new Connection(serverLink, bobId);

            var aliceHandshake = new TaskCompletionSource<Hello>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var bobHandshake = new TaskCompletionSource<Hello>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var aliceFrame = new TaskCompletionSource<byte[]>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var bobFrame = new TaskCompletionSource<byte[]>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            alice.OnHandshake += (c, h) => { aliceHandshake.TrySetResult(h); };
            bob.OnHandshake += (c, h) => { bobHandshake.TrySetResult(h); };
            alice.OnFrame += (c, type, payload) =>
            {
                if (type == Protocol.Text)
                    aliceFrame.TrySetResult(payload);
            };
            bob.OnFrame += (c, type, payload) =>
            {
                if (type == Protocol.Text)
                    bobFrame.TrySetResult(payload);
            };

            Hello aliceHello = new(
                aliceId.Pub, "Alice", NetInfo.DEFAULT_PORT, Crypto.Random(16), Protocol.FlagLan);
            Hello bobHello = new(
                bobId.Pub, "Bob", NetInfo.DEFAULT_PORT, Crypto.Random(16), Protocol.FlagLan);
            Task aliceStart = alice.StartWithHelloAsync(aliceHello);
            Task bobStart = bob.StartWithHelloAsync(bobHello);
            await Task.WhenAll(aliceStart, bobStart).WaitAsync(TimeSpan.FromSeconds(10));

            Hello aliceSeesBob = await aliceHandshake.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Hello bobSeesAlice = await bobHandshake.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(alice.Handshaken);
            Assert.True(bob.Handshaken);
            Assert.True(alice.Initiator);
            Assert.False(bob.Initiator);
            Assert.Equal(bobId.Id, alice.PeerId);
            Assert.Equal(aliceId.Id, bob.PeerId);
            Assert.Equal(bobId.Id, Crypto.PeerId(aliceSeesBob.Pub));
            Assert.Equal(aliceId.Id, Crypto.PeerId(bobSeesAlice.Pub));
            Assert.Equal("Bob", aliceSeesBob.Name);
            Assert.Equal("Alice", bobSeesAlice.Name);
            Assert.Equal("Bob", alice.PeerName);
            Assert.Equal("Alice", bob.PeerName);
            Assert.Equal(NetInfo.DEFAULT_PORT, alice.PeerPort);

            byte[] aliceText = Crypto.Utf8("Ahoj Bobe, přes šifrované TCP!");
            byte[] bobText = Crypto.Utf8("Ahoj Alis, odpověď funguje.");
            Assert.True(await alice.SendAsync(Protocol.Text, aliceText));
            Assert.True(bob.Send(Protocol.Text, bobText));

            byte[] gotByBob = await bobFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
            byte[] gotByAlice = await aliceFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(aliceText, gotByBob);
            Assert.Equal(bobText, gotByAlice);

            alice.Close();
            bob.Close();
            Assert.True(alice.IsClosed);
            Assert.True(bob.IsClosed);
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// Odchozí spojení nesmí začít handshake dřív, než se volající přihlásí k událostem;
    /// jinak se při zdržení vlákna OnHandshake ztratilo a párování zůstalo viset.
    /// </summary>
    [Fact]
    public async Task Outgoing_Connection_Waits_For_Event_Subscription()
    {
        using ConnectionIdentity aliceId = ConnectionIdentity.Generate();
        using ConnectionIdentity bobId = ConnectionIdentity.Generate();
        var server = new LanTransport(bobId, listenPort: 0);
        var client = new LanTransport(aliceId, listenPort: 0);
        server.Start();
        try
        {
            var handshake = new TaskCompletionSource<Hello>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            bool early = false;
            using Connection c = await client.ConnectAsync("127.0.0.1", server.LocalPort, x =>
            {
                Thread.Sleep(300);
                early = x.Handshaken;
                x.OnHandshake += (_, h) => handshake.TrySetResult(h);
            });
            Hello hello = await handshake.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(early, "handshake proběhl před přihlášením k událostem");
            Assert.Equal(bobId.Id, Crypto.PeerId(hello.Pub));
        }
        finally
        {
            server.Stop();
        }
    }

    [Fact]
    public void DiscoveryPacket_RoundTrip()
    {
        using ConnectionIdentity id = ConnectionIdentity.Generate();
        string[] addresses = { "192.168.1.10", "100.64.0.5", "fd7a:115c:a1e0::1" };
        long timestamp = 1_700_000_000_000L;

        byte[] packet = DiscoveryPacket.Encode(
            id.Id, "Tom", NetInfo.DEFAULT_PORT, timestamp, addresses);
        Assert.Equal(new byte[] { (byte)'V', (byte)'A', (byte)'T', (byte)'R' }, packet[..4]);
        Assert.Equal((byte)1, packet[4]);

        DiscoveryPacket? decoded = DiscoveryPacket.Decode(packet, "192.168.1.10");
        Assert.NotNull(decoded);
        DiscoveryPacket actual = decoded!;
        Assert.Equal(id.Id, actual.PeerId);
        Assert.Equal("Tom", actual.Name);
        Assert.Equal(NetInfo.DEFAULT_PORT, actual.Port);
        Assert.Equal(timestamp, actual.Timestamp);
        Assert.Equal(addresses.ToList(), actual.Addresses);
        Assert.Equal("192.168.1.10", actual.Host);
    }
}
