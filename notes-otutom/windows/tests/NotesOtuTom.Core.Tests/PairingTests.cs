using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using Xunit;
using EngineType = NotesOtuTom.Core.Engine.Engine;
using Pairing = NotesOtuTom.Core.Engine.Engine.Pairing;

namespace NotesOtuTom.Core.Tests;

/// <summary>Jednotkové testy jednostranného párování (Android 0.9.3).</summary>
public class PairingTests
{
    private const string PeerId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string PeerId2 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public void Responder_Accept_Before_Codes_Sends_Confirm_After_Codes()
    {
        using var env = new TestEnv();
        Pairing p = NewPairing(PeerId, "Peer", initiator: false);
        p.State = Pairing.Waiting;
        env.AddPairing(p);
        env.AddConnection(PeerId, out CaptureStream output, out byte[] key);

        env.Engine.ConfirmPairing(p);
        Assert.True(p.LocalConfirmed);
        Assert.Equal(Pairing.Waiting, p.State);
        AssertNoFrame(output);

        byte[] pubI = Enumerable.Repeat((byte)1, 65).ToArray();
        byte[] pubR = Enumerable.Repeat((byte)2, 65).ToArray();
        byte[] nI = Enumerable.Repeat((byte)3, 32).ToArray();
        byte[] nR = Enumerable.Repeat((byte)4, 32).ToArray();
        InvokePrivate(env.Engine, "ComputePairCodes", p, pubI, pubR, nI, nR);

        Assert.Equal(Pairing.Codes, p.State);
        Assert.NotNull(p.MyCode);
        Assert.NotNull(p.PeerCode);
        Assert.True(p.LocalConfirmed);
        Frame? frame = ReadFrame(output, key);
        Assert.NotNull(frame);
        Assert.Equal(Protocol.PairConfirm, frame!.Type);
        Assert.Equal(Payloads.EncodePairConfirm(), frame.Payload);
    }

    [Fact]
    public void Responder_Ignores_Confirm_Before_Accept()
    {
        using var env = new TestEnv();
        Pairing p = NewPairing(PeerId, "Peer", initiator: false);
        p.State = Pairing.Codes;
        p.MyCode = "123456";
        p.PeerCode = "654321";
        env.AddPairing(p);
        (Connection conn, _, _) = env.AddConnection(PeerId, out CaptureStream output, out byte[] key);
        _ = output;
        _ = key;

        InvokePrivate(env.Engine, "HandlePairConfirm", conn);
        Assert.False(p.LocalConfirmed);
        Assert.False(p.PeerConfirmed);
        Assert.Equal(Pairing.Codes, p.State);

        // Opakované předčasné potvrzení se stále ignoruje.
        InvokePrivate(env.Engine, "HandlePairConfirm", conn);
        Assert.False(p.PeerConfirmed);
    }

    [Fact]
    public void Initiator_Without_CodeOk_Does_Nothing()
    {
        using var env = new TestEnv();
        Pairing p = NewPairing(PeerId, "Peer", initiator: true);
        p.State = Pairing.Codes;
        p.MyCode = "123456";
        p.PeerCode = "654321";
        p.CodeOk = false;
        env.AddPairing(p);
        env.AddConnection(PeerId, out CaptureStream output, out byte[] key);

        env.Engine.ConfirmPairing(p);
        Assert.False(p.LocalConfirmed);
        AssertNoFrame(output);

        // Ani v jiném stavu než CODES (i s CodeOk) se iniciátor nepotvrdí.
        Pairing waiting = NewPairing(PeerId2, "Peer2", initiator: true);
        waiting.State = Pairing.Waiting;
        waiting.CodeOk = true;
        env.AddPairing(waiting);
        env.Engine.ConfirmPairing(waiting);
        Assert.False(waiting.LocalConfirmed);

        // Po správném kódu už iniciátor potvrzení odešle.
        p.CodeOk = true;
        env.Engine.ConfirmPairing(p);
        Assert.True(p.LocalConfirmed);
        Frame? frame = ReadFrame(output, key);
        Assert.NotNull(frame);
        Assert.Equal(Protocol.PairConfirm, frame!.Type);
    }

    [Fact]
    public void Only_Initiator_Checks_Code()
    {
        using var env = new TestEnv();
        Pairing responder = NewPairing(PeerId, "Peer", initiator: false);
        responder.State = Pairing.Codes;
        responder.PeerCode = "123456";
        Assert.False(env.Engine.CheckPairCode(responder, "123456"));
        Assert.False(responder.CodeOk);
        Assert.Equal(0, responder.Wrong);

        Pairing initiator = NewPairing(PeerId2, "Peer2", initiator: true);
        initiator.State = Pairing.Codes;
        initiator.PeerCode = "123456";
        Assert.False(env.Engine.CheckPairCode(initiator, "000000"));
        Assert.Equal(1, initiator.Wrong);
        Assert.False(initiator.CodeOk);
        Assert.True(env.Engine.CheckPairCode(initiator, "12 34 56"));
        Assert.True(initiator.CodeOk);
    }

    // ------------------------------------------------------------------ pomocníci

    private static Pairing NewPairing(string? peerId, string? name, bool initiator)
    {
        ConstructorInfo ctor = typeof(Pairing).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            new[] { typeof(string), typeof(string), typeof(bool), typeof(string) },
            null)!;
        return (Pairing)ctor.Invoke(new object?[] { peerId, name, initiator, null });
    }

    private static void InvokePrivate(object target, string method, params object?[] args)
    {
        MethodInfo? mi = target.GetType().GetMethod(
            method, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(mi);
        mi!.Invoke(target, args);
    }

    private static void SetField(object target, string name, object? value)
    {
        FieldInfo? fi = target.GetType().GetField(
            name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(fi);
        fi!.SetValue(target, value);
    }

    private static Frame? ReadFrame(CaptureStream output, byte[] key, int timeoutMs = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            byte[] all = output.Snapshot();
            if (all.Length >= 4)
            {
                int len = (all[0] << 24) | (all[1] << 16) | (all[2] << 8) | all[3];
                if (len > 0 && len <= Wire.MaxFrame && all.Length >= 4 + len)
                    return Session.DecryptFrame(key, all[4..(4 + len)]);
            }
            Thread.Sleep(10);
        }
        return null;
    }

    private static void AssertNoFrame(CaptureStream output)
    {
        Thread.Sleep(150);
        Assert.Empty(output.Snapshot());
    }

    private sealed class TestEnv : IDisposable
    {
        private readonly string _dir;
        private readonly List<Connection> _connections = new();

        public EngineType Engine { get; }

        public TestEnv()
        {
            _dir = Path.Combine(
                Path.GetTempPath(), "notesotutom-pairing-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            Engine = new EngineType(new Prefs(_dir));
        }

        public void AddPairing(Pairing p)
        {
            var pairs = (ConcurrentDictionary<string, Pairing>)GetField(Engine, "_pairings");
            pairs[p.PeerId!] = p;
        }

        public (Connection Connection, CaptureStream Output, byte[] Key) AddConnection(
            string peerId, out CaptureStream output, out byte[] key)
        {
            var link = new CaptureLink();
            output = link.Output;
            var identity = ConnectionIdentity.Generate();
            var conn = new Connection(link, identity);
            key = Crypto.Random(32);
            SetField(conn, "_peerId", peerId);
            SetField(conn, "_handshaken", true);
            SetField(conn, "_outKey", key);
            var connections = (ConcurrentDictionary<string, Connection>)GetField(Engine, "_connections");
            connections[peerId] = conn;
            _connections.Add(conn);
            return (conn, output, key);
        }

        private static object GetField(object target, string name)
        {
            FieldInfo? fi = target.GetType().GetField(
                name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(fi);
            return fi!.GetValue(target)!;
        }

        public void Dispose()
        {
            foreach (Connection c in _connections)
            {
                try { c.Close(); } catch { }
            }
            try { Engine.Db.Dispose(); } catch { }
            try { Directory.Delete(_dir, true); } catch { }
        }
    }

    private sealed class CaptureLink : ITransportLink
    {
        public Stream Input { get; } = new MemoryStream();
        public CaptureStream Output { get; } = new();
        Stream ITransportLink.Output => Output;
        public string Transport => "LAN";
        public bool Initiator => false;
        public void Close() { }
    }

    private sealed class CaptureStream : Stream
    {
        private readonly object _gate = new();
        private readonly MemoryStream _inner = new();

        public byte[] Snapshot()
        {
            lock (_gate)
                return _inner.ToArray();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_gate)
                _inner.Write(buffer, offset, count);
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            lock (_gate)
                _inner.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
