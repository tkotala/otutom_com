using System.Security.Cryptography;
using System.Text;
using NotesOtuTom.Core;
using Xunit;

namespace NotesOtuTom.Core.Tests;

public class CodecTests
{
    [Fact]
    public void Str_Emoji_Fixed_Vector()
    {
        // Stejný vektor jako CoreTest.java: max 5 UTF-16 jednotek, 4bajtové emoji se vejde.
        byte[] emoji = new BufOut(0).Str("😀😀😀", 5).Finish();
        Assert.Equal(new byte[] { 0x00, 0x04, 0xF0, 0x9F, 0x98, 0x80 }, emoji);

        var input = new BufIn(emoji[1..]);
        Assert.Equal("😀", input.Str(5));
        input.RequireEnd();

        // lstr ořezává podle UTF-16 jednotek; osamocený surrogate se kóduje jako '?'.
        byte[] lstr = new BufOut(0).LStr("😀", 1).Finish();
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x01, 0x3F }, lstr);
    }

    [Fact]
    public void DiscoveryPacket_Fixed_Vector_RoundTrip_And_Validation()
    {
        const string peerId = "fb3fa1051c8e5e329a144256973a8a78";
        const string expectedHex =
            "5641545201fb3fa1051c8e5e329a144256973a8a7803546f6d0000bacd0000018bcfe56800010b3139322e3136382e312e35";

        var packet = new DiscoveryPacket(peerId, "Tom", 47821, 1_700_000_000_000L,
            new[] { "192.168.1.5" });
        byte[] bytes = packet.Encode();
        Assert.Equal(expectedHex, Crypto.Hex(bytes));
        Assert.Equal(expectedHex, Crypto.Hex(packet.ToBytes()));

        DiscoveryPacket? decoded = DiscoveryPacket.Decode(bytes, "192.168.1.10");
        Assert.NotNull(decoded);
        DiscoveryPacket d = decoded!;
        Assert.Equal(peerId, d.PeerId);
        Assert.Equal("Tom", d.Name);
        Assert.Equal(47821, d.Port);
        Assert.Equal(1_700_000_000_000L, d.Timestamp);
        Assert.Equal("192.168.1.10", d.Host);
        Assert.Equal(new[] { "192.168.1.5" }, d.Addresses);

        // Starší paket bez bloku adres (končí za timestampem) je stále platný.
        Assert.Equal(37, bytes.Length - 1 - 1 - 11); // počet + délka + "192.168.1.5"
        byte[] withoutAddresses = bytes[..37];
        DiscoveryPacket? old = DiscoveryPacket.Decode(withoutAddresses);
        Assert.NotNull(old);
        Assert.Empty(old!.Addresses);
        Assert.Equal("Tom", old.Name);

        // Poškozený blok adres: již načtené adresy zůstanou, peer se nepoloží.
        byte[] partialTail = new byte[40];
        Buffer.BlockCopy(withoutAddresses, 0, partialTail, 0, withoutAddresses.Length);
        partialTail[37] = 0x02; // n = 2
        partialTail[38] = 0x01; // první adresa: délka 1
        partialTail[39] = (byte)'a';
        DiscoveryPacket? partial = DiscoveryPacket.Decode(partialTail);
        Assert.NotNull(partial);
        Assert.Equal(new[] { "a" }, partial!.Addresses);

        // Magic, verze, port a truncation.
        byte[] badMagic = (byte[])bytes.Clone();
        badMagic[0] = (byte)'X';
        Assert.Null(DiscoveryPacket.Decode(badMagic));

        byte[] badVersion = (byte[])bytes.Clone();
        badVersion[4] = 0x02;
        Assert.Null(DiscoveryPacket.Decode(badVersion));

        byte[] badPort = (byte[])bytes.Clone();
        badPort[27] = 0x00;
        badPort[28] = 0x00;
        Assert.Null(DiscoveryPacket.Decode(badPort));

        Assert.Null(DiscoveryPacket.Decode(bytes[..20]));
        Assert.Null(DiscoveryPacket.Decode(null));

        // Encoder omezí počet adres na 8 a prázdné/duplicitní adresy decoder přeskočí.
        string[] many = Enumerable.Range(0, 10).Select(i => "10.0.0." + i).ToArray();
        byte[] capped = new DiscoveryPacket(peerId, "Tom", 47821, 1L, many).Encode();
        DiscoveryPacket? cappedDecoded = DiscoveryPacket.Decode(capped);
        Assert.NotNull(cappedDecoded);
        Assert.Equal(8, cappedDecoded!.Addresses.Count);
        Assert.Equal("10.0.0.7", cappedDecoded.Addresses[7]);
    }

    [Fact]
    public void Invite_Fixed_QR_Vectors_And_RoundTrip()
    {
        const string pubHex =
            "04c7ad0429af085da8a0e65cf64dade90cf7e0777435ed0cc19d0596789cc159" +
            "3c70720af9cd3f67874879b92c695cc9fa1b8d8c1bacf5fe32a95c8c0394762e07";
        const string peerId = "fb3fa1051c8e5e329a144256973a8a78";
        const string inviteCode =
            "notesotutom://i/AQTHrQQprwhdqKDmXPZNrekM9-B3dDXtDMGdBZZ4nMFZPHByCvnNP2eHSHm5LGlcyfobjYwbrPX-MqlcjAOUdi4HA1RvbQAAus0AAAGLz-VoABCgoaKjpKWmp6ipqqusra6vAgsxOTIuMTY4LjEuNQdmZDdhOjox";
        const string responseCode =
            "notesotutom://i/AQTHrQQprwhdqKDmXPZNrekM9-B3dDXtDMGdBZZ4nMFZPHByCvnNP2eHSHm5LGlcyfobjYwbrPX-MqlcjAOUdi4HA1RvbQAAus0AAAGLz-VoAAABCzE5Mi4xNjguMS41QlSgoaKjpKWmp6ipqqusra6v";

        byte[] pub = Crypto.Unhex(pubHex);
        byte[] token = Crypto.Unhex("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf");
        const long created = 1_700_000_000_000L;

        var invite = new Invite(peerId, pub, "Tom", 47821,
            new[] { "192.168.1.5", "fd7a::1" }, token, created);
        Assert.Equal(inviteCode, invite.Encode());
        Assert.Equal(peerId, Crypto.PeerId(pub));

        Invite parsed = Invite.Parse(inviteCode);
        Assert.Equal(pub, parsed.Pub);
        Assert.Equal(peerId, parsed.PeerId);
        Assert.Equal("Tom", parsed.Name);
        Assert.Equal(47821, parsed.Port);
        Assert.Equal(created, parsed.Created);
        Assert.Equal(token, parsed.Token);
        Assert.Equal(new[] { "192.168.1.5", "fd7a::1" }, parsed.Addresses);
        Assert.False(parsed.IsResponse());
        Assert.Null(parsed.ReplyToken);

        var response = new Invite(peerId, pub, "Tom", 47821,
            new[] { "192.168.1.5" }, null, created, token);
        Assert.True(response.IsResponse());
        Assert.Equal(responseCode, response.Encode());

        Invite parsedResponse = Invite.Parse(responseCode);
        Assert.True(parsedResponse.IsResponse());
        Assert.Equal(peerId, parsedResponse.PeerId);
        Assert.Equal(pub, parsedResponse.Pub);
        Assert.Equal("Tom", parsedResponse.Name);
        Assert.Equal(47821, parsedResponse.Port);
        Assert.Equal(created, parsedResponse.Created);
        Assert.NotNull(parsedResponse.Token);
        Assert.Empty(parsedResponse.Token!);
        Assert.Equal(token, parsedResponse.ReplyToken);
        Assert.Equal(new[] { "192.168.1.5" }, parsedResponse.Addresses);

        // Tolerantní prefix: text před notesotutom://i/ se přeskočí, okolní bílá se ořízne.
        Invite tolerant = Invite.Parse("  naskenováno: " + inviteCode + "  ");
        Assert.Equal(peerId, tolerant.PeerId);

        // Samotné base64 bez prefixu se odmítne.
        string bare = inviteCode[Invite.Prefix.Length..];
        Assert.Throws<ArgumentException>(() => Invite.Parse(bare));
        Assert.Throws<ArgumentException>(() => Invite.Parse(null));
        Assert.Throws<ArgumentException>(() => Invite.Parse("notesotutom://x/" + bare));

        // Příliš krátký či dlouhý blok a neplatná verze.
        Assert.Throws<ArgumentException>(() => Invite.Parse(Invite.Prefix + Crypto.B64(new byte[79])));
        Assert.Throws<ArgumentException>(() => Invite.Parse(Invite.Prefix + Crypto.B64(new byte[4097])));

        byte[] raw = Crypto.Unb64(bare);
        byte[] badVersion = (byte[])raw.Clone();
        badVersion[0] = 0x02;
        Assert.Throws<ArgumentException>(() => Invite.Parse(Invite.Prefix + Crypto.B64(badVersion)));

        // 18 bajtů za adresami: musí to být přesně 'B','T' + 16bajtový reply token.
        byte[] badTrailer = new byte[raw.Length + 18];
        Buffer.BlockCopy(raw, 0, badTrailer, 0, raw.Length);
        badTrailer[raw.Length] = (byte)'X';
        badTrailer[raw.Length + 1] = (byte)'T';
        Assert.Throws<ArgumentException>(() => Invite.Parse(Invite.Prefix + Crypto.B64(badTrailer)));

        // Jiná délka tailu se naopak tiše ignoruje (budoucí rozšíření formátu).
        byte[] futureTail = new byte[raw.Length + 5];
        Buffer.BlockCopy(raw, 0, futureTail, 0, raw.Length);
        futureTail[^1] = 0x7F;
        Invite future = Invite.Parse(Invite.Prefix + Crypto.B64(futureTail));
        Assert.False(future.IsResponse());
        Assert.Equal(peerId, future.PeerId);
    }

    [Fact]
    public void Invite_Create_Trim_Clean_And_Validation()
    {
        byte[] pub = Crypto.Unhex(
            "04c7ad0429af085da8a0e65cf64dade90cf7e0777435ed0cc19d0596789cc159" +
            "3c70720af9cd3f67874879b92c695cc9fa1b8d8c1bacf5fe32a95c8c0394762e07");
        byte[] token = Crypto.Random(16);
        byte[] replyToken = Crypto.Random(16);

        Invite inv = Invite.Create(pub, "  Telefon B  ", 47821,
            new[] { " 192.168.1.5 ", "192.168.1.5", "", "   ", "fd7a::1" }, token);
        Assert.Equal("Telefon B", inv.Name);
        Assert.Equal(2, inv.Addresses.Count);
        Assert.Equal(new[] { "192.168.1.5", "fd7a::1" }, inv.Addresses);
        Invite parsed = Invite.Parse(inv.Encode());
        Assert.Equal("Telefon B", parsed.Name);
        Assert.Equal(token, parsed.Token);
        Assert.False(parsed.IsResponse());

        Invite reply = Invite.Create(pub, "A", 47821, Array.Empty<string>(), null, replyToken);
        Invite parsedReply = Invite.Parse(reply.Encode());
        Assert.True(parsedReply.IsResponse());
        Assert.Equal(replyToken, parsedReply.ReplyToken);
        Assert.Empty(parsedReply.Token!);

        // Neplatná délka reply tokenu.
        Assert.Throws<ArgumentException>(() =>
            Invite.Create(pub, "A", 47821, Array.Empty<string>(), null, new byte[15]));

        // trim: Java String.trim() a max 64 UTF-16 jednotek bez půlení emoji.
        Assert.Equal("x", Invite.Trim("  x  "));
        Assert.Equal("", Invite.Trim(null));
        string exactly64 = new string('a', 64) + "x";
        Assert.Equal(64, Invite.Trim(exactly64).Length);
        string emojiBoundary = new string('a', 63) + "😀" + "b";
        string trimmedEmoji = Invite.Trim(emojiBoundary);
        Assert.Equal(63, trimmedEmoji.Length);
        Assert.Equal(new string('a', 63), trimmedEmoji);
    }

    [Fact]
    public void PairCodes_Fixed_Vector_And_Commit_Verification()
    {
        byte[] pub = Crypto.Unhex(
            "04c7ad0429af085da8a0e65cf64dade90cf7e0777435ed0cc19d0596789cc159" +
            "3c70720af9cd3f67874879b92c695cc9fa1b8d8c1bacf5fe32a95c8c0394762e07");
        byte[] zeroNonce = new byte[32];
        byte[] nonceI = Enumerable.Repeat((byte)1, 32).ToArray();
        byte[] nonceR = Enumerable.Repeat((byte)2, 32).ToArray();

        byte[] commit = PairCodes.Commit(pub, zeroNonce);
        Assert.Equal(
            "4e282b071e352a17b3c58f7b39e01201e83ebe47e0b744c4a5988243d626cb9f",
            Crypto.Hex(commit));
        Assert.True(PairCodes.VerifyCommit(pub, zeroNonce, commit));
        Assert.False(PairCodes.VerifyCommit(pub, nonceI, commit));
        Assert.False(PairCodes.VerifyCommit(pub, zeroNonce, null));

        byte[] hash = PairCodes.CodeHash(pub, pub, nonceI, nonceR);
        Assert.Equal(
            "69518f54cb9e43e505080365aac3b04dc28ec51385e935f71cbd01112da414a4",
            Crypto.Hex(hash));
        Assert.Equal("952788", PairCodes.SixDigits(hash, 0));
        Assert.Equal("146917", PairCodes.SixDigits(hash, 4));

        PairCodesResult initiator = PairCodes.Compute(pub, pub, nonceI, nonceR, true);
        Assert.Equal("952788", initiator.CodeI);
        Assert.Equal("146917", initiator.CodeR);
        Assert.Equal("952788", initiator.MyCode);
        Assert.Equal("146917", initiator.PeerCode);
        Assert.True(initiator.Initiator);

        PairCodesResult responder = PairCodes.Compute(pub, pub, nonceI, nonceR, false);
        Assert.Equal("146917", responder.MyCode);
        Assert.Equal("952788", responder.PeerCode);
        Assert.False(responder.Initiator);
    }

    [Fact]
    public void Payloads_Text_Receipt_Contacts_Profile_AppInfo_RoundTrip()
    {
        const string messageId = "0123456789abcdef0123456789abcdef";
        const string attachmentId = "fedcba9876543210fedcba9876543210";
        const long timestamp = 1_700_000_000_123L;

        var message = new Message(messageId, false, "peer", null, null, null,
            "Ahoj 😀", attachmentId, "soubor.txt", 12_345, "text/plain", null,
            timestamp, "reply-id", null, 0, false);
        byte[] textPayload = Payloads.EncodeText(message);
        Assert.Equal((byte)1, textPayload[0]);
        TextData text = Payloads.DecodeText(textPayload);
        Assert.Equal(messageId, text.Id);
        Assert.Equal("Ahoj 😀", text.Text);
        Assert.Equal(attachmentId, text.AttachmentId);
        Assert.Equal("soubor.txt", text.AttachmentName);
        Assert.Equal(12_345L, text.AttachmentSize);
        Assert.Equal("text/plain", text.AttachmentMime);
        Assert.Equal(timestamp, text.Timestamp);
        Assert.Equal("reply-id", text.ReplyTo);

        byte[] badTextVersion = (byte[])textPayload.Clone();
        badTextVersion[0] = 2;
        Assert.Throws<IOException>(() => Payloads.DecodeText(badTextVersion));
        byte[] badTextId = (byte[])textPayload.Clone();
        badTextId[2] = (byte)'Z';
        Assert.Throws<IOException>(() => Payloads.DecodeText(badTextId));
        Assert.ThrowsAny<IOException>(() => Payloads.DecodeText(textPayload[..^1]));

        // RECEIPT: BLE = 2, LAN/Tailscale/neznámé = 1; starý formát bez příznaku = LAN.
        byte[] receiptBt = Payloads.EncodeReceipt(messageId, "BLE");
        Assert.Equal((byte)0x20, receiptBt[0]);
        Assert.Equal((byte)Protocol.FlagBt, receiptBt[^1]);
        ReceiptData receipt = Payloads.DecodeReceipt(receiptBt);
        Assert.Equal(messageId, receipt.Id);
        Assert.Equal(Protocol.FlagBt, receipt.Flag);
        Assert.Equal(Protocol.FlagLan, Payloads.DecodeReceipt(Payloads.EncodeReceipt(messageId, "LAN")).Flag);
        Assert.Equal(Protocol.FlagLan, Payloads.DecodeReceipt(Payloads.EncodeReceipt(messageId, "Tailscale")).Flag);
        Assert.Equal(Protocol.FlagLan, Payloads.DecodeReceipt(Payloads.EncodeReceipt(messageId, (string?)null)).Flag);
        byte[] oldReceipt = Payloads.EncodeReceipt(messageId, Protocol.FlagLan)[..^1];
        Assert.Equal(Protocol.FlagLan, Payloads.DecodeReceipt(oldReceipt).Flag);

        byte[] token = Crypto.Random(16);
        List<string> manyAddresses = Enumerable.Range(0, 14).Select(i => "10.0.0." + i).ToList();
        byte[] requestPayload = Payloads.EncodeContactRequest(token, "Telefon A", 47821, manyAddresses);
        Assert.Equal((byte)1, requestPayload[0]);
        ContactRequestData request = Payloads.DecodeContactRequest(requestPayload);
        Assert.Equal(token, request.Token);
        Assert.Equal("Telefon A", request.Name);
        Assert.Equal(47821, request.Port);
        Assert.Equal(12, request.Addresses.Count);
        Assert.Equal("10.0.0.11", request.Addresses[11]);

        byte[] noTokenPayload = Payloads.EncodeContactRequest(null, "X", 1, Array.Empty<string>());
        Assert.Equal(0, noTokenPayload[2]);
        Assert.Equal(0, noTokenPayload[3]);
        Assert.Equal(0, noTokenPayload[4]);
        Assert.Empty(Payloads.DecodeContactRequest(noTokenPayload).Token);
        Assert.Empty(Payloads.DecodeContactRequest(noTokenPayload).Addresses);

        byte[] acceptPayload = Payloads.EncodeContactAccept("Telefon A", 47821, new[] { "192.168.1.5" });
        Assert.Equal((byte)1, acceptPayload[0]);
        ContactAcceptData accept = Payloads.DecodeContactAccept(acceptPayload);
        Assert.Equal("Telefon A", accept.Name);
        Assert.Equal(47821, accept.Port);
        Assert.Equal(new[] { "192.168.1.5" }, accept.Addresses);

        Assert.Equal(new byte[] { 0x01 }, Payloads.EncodeContactDecline());
        Assert.Equal(new byte[] { 0x01 }, Payloads.EncodeContactRemoved());
        Assert.Equal(new byte[] { 0x01 }, Payloads.EncodeContactRemovedFrame());

        byte[] profilePayload = Payloads.EncodeProfile("Nové jméno");
        Assert.Equal((byte)1, profilePayload[0]);
        Assert.Equal("Nové jméno", Payloads.DecodeProfile(profilePayload));
        Assert.Equal("", Payloads.DecodeProfile(Payloads.EncodeProfile(null)));

        byte[] appInfoPayload = Payloads.EncodeAppInfo("0.8.9", 44);
        Assert.Equal((byte)1, appInfoPayload[0]);
        AppInfoData? appInfo = Payloads.DecodeAppInfo(appInfoPayload);
        Assert.NotNull(appInfo);
        Assert.Equal("0.8.9", appInfo!.VersionName);
        Assert.Equal(44, appInfo.VersionCode);
        Assert.Null(Payloads.DecodeAppInfo(new byte[] { 0x02, 0xFF, 0xFF }));
    }

    [Fact]
    public void Payloads_File_And_NoteFile_RoundTrip()
    {
        const string messageId = "11111111111111111111111111111111";
        const string attachmentId = "22222222222222222222222222222222";
        byte[] chunk = Crypto.Random(128);
        string hash = Crypto.Hex(Crypto.Sha256(chunk));

        byte[] fileRequest = Payloads.EncodeFileRequest(messageId, attachmentId);
        Assert.Equal((byte)1, fileRequest[0]);
        FileRequestData fr = Payloads.DecodeFileRequest(fileRequest);
        Assert.Equal(messageId, fr.MessageId);
        Assert.Equal(attachmentId, fr.AttachmentId);

        byte[] fileChunk = Payloads.EncodeFileChunk(messageId, 7, chunk);
        Assert.Equal((byte)0x20, fileChunk[0]); // bez verze, rovnou str(64) messageId
        FileChunkData fc = Payloads.DecodeFileChunk(fileChunk);
        Assert.Equal(messageId, fc.MessageId);
        Assert.Equal(7, fc.Seq);
        Assert.Equal(chunk, fc.Chunk);

        byte[] fileEnd = Payloads.EncodeFileEnd(messageId, hash);
        FileEndData fe = Payloads.DecodeFileEnd(fileEnd);
        Assert.Equal(messageId, fe.MessageId);
        Assert.Equal(hash, fe.Hash);

        byte[] fileError = Payloads.EncodeFileError(messageId, "forbidden");
        Assert.Equal((byte)0x20, fileError[0]);
        FileErrorData ferr = Payloads.DecodeFileError(fileError);
        Assert.Equal(messageId, ferr.MessageId);
        Assert.Equal("forbidden", ferr.Reason);
        // FILE_ERROR handler nevolá requireEnd.
        byte[] fileErrorTrailing = fileError.Concat(new byte[] { 1, 2, 3 }).ToArray();
        Assert.Equal("forbidden", Payloads.DecodeFileError(fileErrorTrailing).Reason);
        Assert.Equal("", Payloads.DecodeFileError(Payloads.EncodeFileError(null, "x")).MessageId);

        byte[] noteRequest = Payloads.EncodeNoteFileRequest(attachmentId);
        Assert.Equal((byte)1, noteRequest[0]);
        NoteFileRequestData nfr = Payloads.DecodeNoteFileRequest(noteRequest);
        Assert.Equal(attachmentId, nfr.AttachmentId);
        Assert.Throws<IOException>(() =>
            Payloads.DecodeNoteFileRequest(Payloads.EncodeNoteFileRequest("zz")));

        byte[] noteChunk = Payloads.EncodeNoteFileChunk(attachmentId, 3, chunk);
        Assert.Equal((byte)0x20, noteChunk[0]);
        NoteFileChunkData nfc = Payloads.DecodeNoteFileChunk(noteChunk);
        Assert.Equal(attachmentId, nfc.AttachmentId);
        Assert.Equal(3, nfc.Seq);
        Assert.Equal(chunk, nfc.Chunk);
        Assert.Throws<IOException>(() =>
            Payloads.DecodeNoteFileChunk(Payloads.EncodeNoteFileChunk("zz", 0, Array.Empty<byte>())));

        byte[] noteEnd = Payloads.EncodeNoteFileEnd(attachmentId, hash);
        NoteFileEndData nfe = Payloads.DecodeNoteFileEnd(noteEnd);
        Assert.Equal(attachmentId, nfe.AttachmentId);
        Assert.Equal(hash, nfe.Hash);

        byte[] noteError = Payloads.EncodeNoteFileError(attachmentId, "missing");
        Assert.Equal((byte)0x20, noteError[0]);
        NoteFileErrorData nferr = Payloads.DecodeNoteFileError(noteError);
        Assert.Equal(attachmentId, nferr.AttachmentId);
        Assert.Equal("missing", nferr.Reason);
        Assert.Equal("", Payloads.DecodeNoteFileError(Payloads.EncodeNoteFileError(null, "x")).AttachmentId);
        Assert.Throws<IOException>(() =>
            Payloads.DecodeNoteFileError(noteError.Concat(new byte[] { 9 }).ToArray()));
    }

    [Fact]
    public void Payloads_Pairing_RoundTrip_And_Tolerant_Addresses()
    {
        byte[] commit = Crypto.Sha256(Crypto.Utf8("commit"));
        byte[] nonce = Crypto.Random(32);

        byte[] commitPayload = Payloads.EncodePairCommit(commit,
            new[] { " 10.0.0.1 ", "", "10.0.0.1", " 10.0.0.1 ", "10.0.0.2" });
        Assert.Equal((byte)1, commitPayload[0]);
        PairCommitData pc = Payloads.DecodePairCommit(commitPayload);
        Assert.Equal(commit, pc.Commit);
        Assert.Equal(new[] { "10.0.0.1", "10.0.0.2" }, pc.Addresses);

        // withAddresses vždy zapíše i n = 0.
        byte[] commitNoAddresses = Payloads.EncodePairCommit(commit);
        Assert.Equal(1 + 4 + 32 + 1, commitNoAddresses.Length);
        Assert.Equal((byte)0, commitNoAddresses[^1]);
        Assert.Empty(Payloads.DecodePairCommit(commitNoAddresses).Addresses);

        // Starší zpráva bez bloku adres (končí hned za commit) je také přijatá.
        Assert.Empty(Payloads.DecodePairCommit(commitNoAddresses[..^1]).Addresses);

        // Poškozený tail: vrátí se již načtené adresy, zbytek se spolkne.
        byte[] partialTail = commitNoAddresses[..^1].Concat(new byte[] { 0x02, 0x01, (byte)'a' }).ToArray();
        PairCommitData partial = Payloads.DecodePairCommit(partialTail);
        Assert.Equal(commit, partial.Commit);
        Assert.Equal(new[] { "a" }, partial.Addresses);

        // Další bajty za blokem adres se ignorují (requireEnd se nevolá).
        byte[] trailing = commitNoAddresses.Concat(new byte[] { 1, 2, 3 }).ToArray();
        Assert.Empty(Payloads.DecodePairCommit(trailing).Addresses);

        string[] fourteen = Enumerable.Range(0, 14).Select(i => "10.1.0." + i).ToArray();
        byte[] noncePayload = Payloads.EncodePairNonce(nonce, fourteen);
        Assert.Equal((byte)1, noncePayload[0]);
        PairNonceData pn = Payloads.DecodePairNonce(noncePayload);
        Assert.Equal(nonce, pn.Nonce);
        Assert.Equal(12, pn.Addresses.Count);
        Assert.Equal("10.1.0.11", pn.Addresses[11]);
        Assert.Empty(Payloads.DecodePairNonce(Payloads.EncodePairNonce(nonce)).Addresses);

        byte[] revealPayload = Payloads.EncodePairReveal(nonce);
        Assert.Equal((byte)1, revealPayload[0]);
        Assert.Equal(1 + 4 + 32, revealPayload.Length);
        PairRevealData pr = Payloads.DecodePairReveal(revealPayload);
        Assert.Equal(nonce, pr.Nonce);

        Assert.Equal(new byte[] { 0x01 }, Payloads.EncodePairCancel());
        Assert.Equal(new byte[] { 0x01 }, Payloads.EncodePairConfirm());

        byte[] badVersion = (byte[])commitNoAddresses.Clone();
        badVersion[0] = 2;
        Assert.Throws<IOException>(() => Payloads.DecodePairCommit(badVersion));
    }

    [Fact]
    public void Codec_RoundTrip_All_Types_And_Signatures()
    {
        using var alice = Crypto.GenerateKeyPair();
        using var bob = Crypto.GenerateKeyPair();
        byte[] ap = Crypto.EncodePublic(alice);
        byte[] bp = Crypto.EncodePublic(bob);
        string aid = Crypto.PeerId(ap);
        string bid = Crypto.PeerId(bp);
        const long now = 1_700_000_000_000L;

        var g = new Group("0123456789abcdef0123456789abcdef", "Test skupina",
            Crypto.Random(32), aid, "Alice", now, null, 0, 0, 2, now);
        var members = new List<Member>
        {
            new Member(g.Id, aid, "Alice", ap, Protocol.MemberJoined, now),
            new Member(g.Id, bid, "Bob", bp, Protocol.MemberInvited, now)
        };

        // GROUP_INVITE
        byte[] invitePayload = Codec.EncodeInvite(g, members, "Ahoj", alice);
        Assert.Equal((byte)1, invitePayload[0]);
        InviteData inv = Codec.DecodeInvite(invitePayload);
        Assert.Equal("Test skupina", inv.Group.Name);
        Assert.Equal(g.Id, inv.Group.Id);
        Assert.Equal(2, inv.Members.Count);
        Assert.Equal("Ahoj", inv.Intro);
        Assert.Equal(now, inv.Updated);
        Assert.False(inv.Group.Notebook());
        Assert.True(Codec.VerifyInvite(inv, alice));
        Assert.False(Codec.VerifyInvite(inv, bob));

        // Poznámkový sešit (kind = 1) v pozvánce.
        var nb = new Group("fedcba9876543210fedcba9876543210", "Sešit",
            Crypto.Random(32), aid, "Alice", now, null, 0, 0, 1, now, 1);
        byte[] nbInvitePayload = Codec.EncodeInvite(nb, members, "Sešit", alice);
        InviteData nbInv = Codec.DecodeInvite(nbInvitePayload);
        Assert.True(nbInv.Group.Notebook());
        Assert.True(nbInv.Group.IsNotebook);
        Assert.Equal(1, nbInv.Group.Kind);
        Assert.True(Codec.VerifyInvite(nbInv, alice));
        // kind je součástí podepisovaných dat.
        nbInv.Group.Kind = 0;
        Assert.False(Codec.VerifyInvite(nbInv, alice));

        // GROUP_POST
        var m = new Message("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true, null, g.Id, aid,
            "Alice", "Ahoj všem", null, null, 0, null, null, now, "", null,
            Protocol.StateSent, false);
        Assert.Throws<ArgumentException>(() => Codec.EncodePostPayload(m));
        byte[] postPayload = Codec.EncodePostPayload(m, alice);
        Assert.Equal((byte)1, postPayload[0]);
        Message m2 = Codec.DecodePost(postPayload);
        Assert.Equal("Ahoj všem", m2.Text);
        Assert.Equal(aid, m2.AuthorId);
        Assert.Equal(g.Id, m2.GroupId);
        Assert.True(m2.Group);
        Assert.Null(m2.AttachmentId);
        Assert.True(m2.Incoming);
        Assert.Equal(Protocol.StateIncoming, m2.State);
        Assert.NotNull(m2.Signature);
        Assert.True(Codec.VerifyPost(m2, alice));
        Assert.False(Codec.VerifyPost(m2, bob));

        byte[] rawPost = Codec.EncodePost(m, alice);
        Assert.Equal((byte)Protocol.GroupPost, rawPost[0]);
        Message rawPostDecoded = Codec.DecodePost(rawPost[1..]);
        Assert.True(Codec.VerifyPost(rawPostDecoded, alice));

        byte[] sig = Codec.SignPost(m, alice);
        Assert.True(Crypto.Verify(alice, Codec.CanonicalPost(m), sig));
        byte[] payloadWithSig = Codec.EncodePostPayload(m, sig);
        Message m3 = Codec.DecodePost(payloadWithSig);
        Assert.Equal(sig, m3.Signature);
        Assert.True(Codec.VerifyPost(m3, alice));
        m.Signature = sig;
        Assert.Equal(payloadWithSig, Codec.EncodePostPayload(m));
        Assert.True(Codec.VerifyPost(m, alice));

        // GROUP_ACCEPT
        byte[] acceptPayload = Codec.EncodeAccept(g, members[1], bob);
        Assert.Equal((byte)1, acceptPayload[0]);
        AcceptData ad = Codec.DecodeAccept(acceptPayload);
        Assert.Equal(bid, ad.Member.PeerId);
        Assert.Equal("Bob", ad.Member.Name);
        Assert.Equal(Protocol.MemberJoined, ad.Member.Status);
        Assert.Equal(now, ad.Member.Joined);
        Assert.Equal(g.Id, ad.GroupId);
        Assert.True(Codec.VerifyAccept(ad));

        // GROUP_MEMBERS
        byte[] membersPayload = Codec.EncodeMembers(g, members, alice);
        Assert.Equal((byte)1, membersPayload[0]);
        MembersData md = Codec.DecodeMembers(membersPayload);
        Assert.Equal(g.Id, md.GroupId);
        Assert.Equal(now, md.Updated);
        Assert.Equal(2, md.Members.Count);
        Assert.Equal(0, md.Kind);
        Assert.Equal("Test skupina", md.Name);
        Assert.True(Codec.VerifyMembers(md, alice));
        Assert.False(Codec.VerifyMembers(md, bob));

        byte[] nbMembersPayload = Codec.EncodeMembers(nb, members, alice);
        MembersData nbm = Codec.DecodeMembers(nbMembersPayload);
        Assert.Equal(1, nbm.Kind);
        Assert.Equal("Sešit", nbm.Name);
        Assert.True(Codec.VerifyMembers(nbm, alice));

        // GROUP_LEAVE
        byte[] leavePayload = Codec.EncodeLeave(g.Id, bid, now + 1, bob);
        Assert.Equal((byte)1, leavePayload[0]);
        LeaveData ld = Codec.DecodeLeave(leavePayload);
        Assert.Equal(g.Id, ld.GroupId);
        Assert.Equal(bid, ld.PeerId);
        Assert.Equal(now + 1, ld.Timestamp);
        Assert.True(Codec.VerifyLeave(ld, bob));
        Assert.False(Codec.VerifyLeave(ld, alice));

        // GROUP_KICK + tamper
        byte[] kickPayload = Codec.EncodeKick(g.Id, bid, aid, now + 2, alice);
        Assert.Equal((byte)1, kickPayload[0]);
        KickData kd = Codec.DecodeKick(kickPayload);
        Assert.Equal(g.Id, kd.GroupId);
        Assert.Equal(bid, kd.TargetId);
        Assert.Equal(aid, kd.ActorId);
        Assert.Equal(now + 2, kd.Timestamp);
        Assert.True(Codec.VerifyKick(kd, alice));
        Assert.False(Codec.VerifyKick(kd, bob));
        byte[] kickTampered = (byte[])kickPayload.Clone();
        kickTampered[5] ^= 0x01;
        bool kickRejected;
        try
        {
            KickData tk = Codec.DecodeKick(kickTampered);
            kickRejected = !Codec.VerifyKick(tk, alice);
        }
        catch (Exception)
        {
            kickRejected = true;
        }
        Assert.True(kickRejected);

        // MESSAGE_DELETE (skupina i přímá)
        byte[] deletePayload = Codec.EncodeDelete(true, g.Id, m.Id, aid, now + 3, alice);
        Assert.Equal((byte)1, deletePayload[0]);
        DeleteData dd = Codec.DecodeDelete(deletePayload);
        Assert.True(dd.Group);
        Assert.Equal(g.Id, dd.ConvId);
        Assert.Equal(m.Id, dd.MessageId);
        Assert.Equal(aid, dd.ActorId);
        Assert.Equal(now + 3, dd.Timestamp);
        Assert.True(Codec.VerifyDelete(dd, alice));
        Assert.False(Codec.VerifyDelete(dd, bob));

        byte[] directDelete = Codec.EncodeDelete(false, bid, m.Id, aid, now + 4, alice);
        DeleteData dd2 = Codec.DecodeDelete(directDelete);
        Assert.False(dd2.Group);
        Assert.Equal(bid, dd2.ConvId);
        byte[] badDeleteFlag = (byte[])deletePayload.Clone();
        badDeleteFlag[1] = 2;
        Assert.Throws<IOException>(() => Codec.DecodeDelete(badDeleteFlag));

        // SYNC_REQUEST
        byte[] syncPayload = Codec.EncodeSyncRequest(
            new List<string> { g.Id },
            new List<List<string>> { new List<string> { m.Id } });
        Assert.Equal((byte)1, syncPayload[0]);
        List<SyncData> sd = Codec.DecodeSyncRequest(syncPayload);
        Assert.Single(sd);
        Assert.Equal(g.Id, sd[0].GroupId);
        Assert.Equal(m.Id, sd[0].KnownIds[0]);

        // Filtr délek: jen 32znakové ID se zapíší; velká písmena se dekódují malými.
        byte[] syncUpper = Codec.EncodeSyncRequest(
            new List<string> { g.Id },
            new List<List<string>> { new List<string> { "short", m.Id.ToUpperInvariant(), new string('x', 33) } });
        List<SyncData> sdUpper = Codec.DecodeSyncRequest(syncUpper);
        Assert.Equal(new[] { m.Id }, sdUpper[0].KnownIds);
        Assert.Throws<ArgumentException>(() => Codec.EncodeSyncRequest(
            new List<string> { g.Id },
            new List<List<string>> { new List<string> { new string('z', 32) } }));

        // GROUP_HISTORY_BEGIN / END
        byte[] historyPayload = Codec.EncodeHistoryMarker(g.Id, 42);
        Assert.Equal((byte)1, historyPayload[0]);
        HistoryData hd = Codec.DecodeHistoryMarker(historyPayload);
        Assert.Equal(g.Id, hd.GroupId);
        Assert.Equal(42, hd.Count);

        // NOTE_DATA
        const string noteId = "11111111111111111111111111111111";
        const string content =
            "Ahoj **světe**\n[[o|22222222222222222222222222222222|dGVzdA|dGV4dC9wbGFpbg|5]]";
        var note = new Note(noteId, nb.Id, "Nápad", content, aid, "Alice", now, now + 5, false);
        byte[] notePayload = Codec.EncodeNote(note, alice);
        Assert.Equal((byte)1, notePayload[0]);
        NoteData nd = Codec.DecodeNote(notePayload);
        Assert.Equal(noteId, nd.Note.Id);
        Assert.Equal(nb.Id, nd.Note.NotebookId);
        Assert.Equal("Nápad", nd.Note.Title);
        Assert.Equal(content, nd.Note.Content);
        Assert.Equal(aid, nd.Note.AuthorId);
        Assert.Equal("Alice", nd.Note.AuthorName);
        Assert.Equal(now, nd.Note.Created);
        Assert.Equal(now + 5, nd.Note.Updated);
        Assert.False(nd.Note.Deleted);
        Assert.True(Codec.VerifyNote(nd, alice));
        Assert.False(Codec.VerifyNote(nd, bob));

        var deletedNote = new Note(noteId, nb.Id, "Nápad", content, aid, "Alice",
            now, now + 6, true);
        byte[] deletedPayload = Codec.EncodeNote(deletedNote, alice);
        NoteData deletedData = Codec.DecodeNote(deletedPayload);
        Assert.True(deletedData.Note.Deleted);
        Assert.True(Codec.VerifyNote(deletedData, alice));

        // NOTE_SYNC_REQUEST
        byte[] noteSyncPayload = Codec.EncodeNoteSyncRequest(new List<NoteSync>
        {
            new NoteSync(nb.Id, new List<string> { note.Id }, new List<long> { note.Updated })
        });
        Assert.Equal((byte)1, noteSyncPayload[0]);
        List<NoteSync> ns = Codec.DecodeNoteSyncRequest(noteSyncPayload);
        Assert.Single(ns);
        Assert.Equal(nb.Id, ns[0].NotebookId);
        Assert.Equal(note.Id, ns[0].Ids[0]);
        Assert.Equal(note.Updated, ns[0].Updated[0]);

        // Kanonické bloky pro podpis začínají vždy bajtem 0x00 a doménou.
        AssertCanonical(Codec.CanonicalPost(m), "vatra/post/1");
        AssertCanonical(Codec.InviteCanonical(g, members, "Ahoj"), "vatra/invite/1");
        AssertCanonical(Codec.MembersCanonical(g, members), "vatra/members/1");
        AssertCanonical(Codec.AcceptCanonical(g.Id, members[1]), "vatra/accept/1");
        AssertCanonical(Codec.LeaveCanonical(g.Id, bid, now), "vatra/leave/1");
        AssertCanonical(Codec.KickCanonical(g.Id, bid, aid, now), "vatra/kick/1");
        AssertCanonical(Codec.DeleteCanonical(true, g.Id, m.Id, aid, now), "vatra/delete/1");
        AssertCanonical(Codec.NoteCanonical(note), "vatra/note/1");
    }

    private static void AssertCanonical(byte[] canonical, string domain)
    {
        Assert.Equal((byte)0x00, canonical[0]);
        Assert.Equal((byte)domain.Length, canonical[1]);
        Assert.Equal(domain, Encoding.ASCII.GetString(canonical, 2, domain.Length));
    }
}
