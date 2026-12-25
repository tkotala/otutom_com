using NotesOtuTom.Core.Engine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Data = NotesOtuTom.Core.Data;
using Protocol = NotesOtuTom.Core.Protocol;

namespace NotesOtuTom.Core.Tests;

public class DbTests
{
    private static string TempPath()
    {
        return Path.Combine(Path.GetTempPath(), "notesotutom-db-test-" + Guid.NewGuid().ToString("N") + ".db");
    }

    private static void Cleanup(string path)
    {
        foreach (string p in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                File.Delete(p);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void Contacts_PendingRequests_And_Invites_RoundTrip()
    {
        string path = TempPath();
        try
        {
            using var db = new Data.Db(path);
            byte[] pub = { 1, 2, 3 };
            byte[] token = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();

            db.AddPendingRequest("p1", "Alice", pub, "10.0.0.1:1\n10.0.0.2:2");
            Data.PendingRequest? pending = db.GetPendingRequest("p1");
            Assert.NotNull(pending);
            Assert.Equal("Alice", pending!.Name);
            Assert.Equal(pub, pending.Pub);
            Assert.Equal("10.0.0.1:1\n10.0.0.2:2", pending.Addresses);
            Assert.Single(db.GetPendingRequests());

            db.AddContact("p1", "Alice", pub, Protocol.ContactPending,
                new List<string> { " 10.0.0.1:1 ", "" }, "bt-1", token);
            db.AcceptContact("p1", "Alice Auto", new List<string> { "10.0.0.3:3" }, null);

            Data.Contact? accepted = db.GetContact("p1");
            Assert.NotNull(accepted);
            Assert.Equal(Protocol.ContactAccepted, accepted!.Status);
            Assert.True(accepted.Accepted());
            Assert.False(accepted.Removed());
            Assert.Equal("Alice Auto", accepted.Name);
            Assert.Equal(new[] { "10.0.0.3:3" }, accepted.Addresses);
            Assert.Equal("bt-1", accepted.BtAddress);
            Assert.Equal(token, accepted.Token);
            Assert.Equal("10.0.0.3:3", accepted.FirstAddress());
            Assert.Null(db.GetPendingRequest("p1"));
            Assert.Single(db.GetContacts());

            db.UpdateContactName("p1", "Moje Alice");
            db.TouchContact("p1", "Jiné jméno");
            Assert.Equal("Moje Alice", db.GetContact("p1")!.Name);

            db.MergeContactEndpoints("p1",
                new List<string> { "10.0.0.3:3", " 10.0.0.4:4 " }, " bt-2 ");
            Data.Contact merged = db.GetContact("p1")!;
            Assert.Equal(new[] { "10.0.0.3:3", "10.0.0.4:4" }, merged.Addresses);
            Assert.Equal("bt-2", merged.BtAddress);

            db.SetSavedAddresses("p1", new List<string> { "domov.local", "100.64.0.1" });
            Assert.Equal(new[] { "domov.local", "100.64.0.1" }, db.GetContact("p1")!.Saved);

            db.SetContactStatus("p1", Protocol.ContactRemoved);
            Assert.True(db.GetContact("p1")!.Removed());
            Assert.Empty(db.GetContacts());
            Assert.Contains(db.GetDeviceList(), c => c.Id == "p1");

            db.AddContact("p2", "Bob", pub, Protocol.ContactPending, null, null);
            Assert.Single(db.GetPendingContacts());
            db.DeleteContact("p2");
            Assert.Null(db.GetContact("p2"));
            Assert.Empty(db.GetPendingContacts());

            byte[] inviteToken = Enumerable.Range(0, 16).Select(i => (byte)(i + 1)).ToArray();
            db.AddInvite(inviteToken, "Pozvi");
            Assert.True(db.HasInvite(inviteToken));
            db.CleanupInvites();
            Assert.True(db.HasInvite(inviteToken));
            db.RemoveInvite(inviteToken);
            Assert.False(db.HasInvite(inviteToken));
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void Messages_Tags_Search_Receipts_And_Tombstones()
    {
        string path = TempPath();
        try
        {
            using var db = new Data.Db(path);
            byte[] pub = { 1, 2, 3 };
            db.AddContact("p1", "Alice", pub, Protocol.ContactAccepted,
                new List<string> { "10.0.0.1:1" }, null, null);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long tQueued = now - 500;
            long tIncoming = now - 400;
            long tSent = now - 300;
            long tHistorical = now - 200;

            var queued = new Data.Message("m2", false, "p1", null, "self", "Já",
                "Odpověď", null, null, 0, null, null, tQueued, null, null,
                Protocol.StateQueued, false);
            var incoming = new Data.Message("m1", false, "p1", null, "p1", "Alice",
                "Ahoj světe", null, null, 0, null, null, tIncoming, null, null,
                Protocol.StateIncoming, true);
            var sent = new Data.Message("m4", false, "p1", null, "self", "Já",
                "Odpověď 2", null, null, 0, null, null, tSent, null, null,
                Protocol.StateSent, false);
            var historical = new Data.Message("m3", false, "p1", null, "p1", "Alice",
                "Historická", null, null, 0, null, null, tHistorical, null, null,
                Protocol.StateIncoming, true);

            Assert.True(db.InsertMessage(queued));
            Assert.True(db.InsertMessage(incoming));
            Assert.True(db.InsertMessage(sent));
            Assert.True(db.InsertMessage(historical, true));
            Assert.False(db.InsertMessage(incoming));

            Data.Contact contact = db.GetContact("p1")!;
            Assert.Equal("Historická", contact.LastMessage);
            Assert.Equal(tHistorical, contact.LastMessageTime);
            Assert.Equal(1, contact.Unread);

            Assert.Equal(new[] { "m2", "m1", "m4", "m3" },
                db.GetMessages(false, "p1", 10).Select(m => m.Id).ToArray());
            Assert.Equal(new[] { "m2", "m4" },
                db.GetOutgoingMessages("p1", 10).Select(m => m.Id).ToArray());
            Assert.Equal(new[] { "m2" },
                db.GetOutgoingQueue(false, "p1", 10).Select(m => m.Id).ToArray());
            Assert.Equal(1, db.CountOutgoingQueue(false, "p1"));
            Assert.Equal(new[] { "m4" },
                db.GetUnconfirmedOutgoing(10).Select(m => m.Id).ToArray());
            Assert.Contains(db.GetMessagesBeside(false, "p1", tIncoming, "m1", true, 10),
                m => m.Id == "m2");
            Assert.Equal(new[] { "m1", "m4" },
                db.GetMessagesRange(false, "p1", tIncoming, "m1", tSent, "m4", 10)
                    .Select(m => m.Id).ToArray());
            Assert.Null(db.GetMessagesAround(false, "p2", "m1", 10));
            List<Data.Message>? around = db.GetMessagesAround(false, "p1", "m1", 4);
            Assert.NotNull(around);
            Assert.Equal(new[] { "m2", "m1", "m4", "m3" },
                around!.Select(m => m.Id).ToArray());

            db.SetTags("m1", new List<string> { "  Novinky  ", "Fotky", "novinky", "  " });
            Assert.Equal(new[] { "Fotky", "Novinky" }, db.GetTags("m1"));
            db.AddTagsToMessages(new List<string> { "m2", "m3" },
                new List<string> { "Novinky", "Důležité" });
            Assert.Equal(new[] { "Důležité", "Novinky" }, db.GetTags("m2"));
            Assert.Equal(new[] { "Důležité", "Fotky", "Novinky" },
                db.GetConversationTags(false, "p1"));

            Dictionary<string, int> counts = db.GetConversationTagCounts(false, "p1");
            Assert.Equal(2, counts["Důležité"]);
            Assert.Equal(1, counts["Fotky"]);
            Assert.Equal(3, counts["Novinky"]);

            Dictionary<string, List<string>> forMessages =
                db.GetTagsForMessages(new List<string> { "m1", "m2" });
            Assert.Equal(new[] { "Fotky", "Novinky" }, forMessages["m1"]);
            Assert.Equal(new[] { "Důležité", "Novinky" }, forMessages["m2"]);

            List<Data.SearchResult> found =
                db.SearchConversationMessages(false, "p1", "ahoj", null, 10);
            Assert.Single(found);
            Assert.Equal("m1", found[0].Message.Id);
            Assert.Equal("Alice", found[0].GroupName);
            Assert.Contains("Fotky", found[0].Tags!);

            List<Data.SearchResult> byTag =
                db.SearchConversationMessages(false, "p1", "", "fotky", 10);
            Assert.Single(byTag);
            Assert.Equal("m1", byTag[0].Message.Id);

            List<Data.SearchResult> byQuery =
                db.SearchConversationMessages(false, "p1", "dulezite", null, 10);
            Assert.Equal(new[] { "m3", "m2" }, byQuery.Select(r => r.Message.Id).ToArray());

            List<Data.SearchResult> limited =
                db.SearchConversationMessages(false, "p1", "", null, 1);
            Assert.Single(limited);
            Assert.Equal("m3", limited[0].Message.Id);

            // Okno štítků: počty, založení, výběr u více zpráv, přejmenování, sloučení a smazání.
            string scope = Data.Db.TagScope(false, "p1");
            int before = db.CountUntagged(scope);
            db.AddTagName("Čtení");
            Assert.Equal(new[] { new TagList.Entry("Čtení", 0), new TagList.Entry("Důležité", 2), new TagList.Entry("Fotky", 1), new TagList.Entry("Novinky", 3) },
                db.TagEntries(scope));
            Assert.True(db.SetTag(scope, new[] { "m1", "m2" }, "Čtení", true));
            Assert.Equal(new[] { "m2" }, db.SearchConversationMessages(false, "p1", "",
                new List<string> { "ČTENÍ", "důležité" }, 10, null).Select(r => r.Message.Id));
            Assert.Equal(before, db.SearchConversationMessages(false, "p1", "", new List<string> { TagList.None }, 100, null).Count);
            db.ReplaceTag("čtení", "Četba");
            Assert.Equal(new TagList.Entry("Četba", 2), db.TagEntries(scope)[0]);
            db.ReplaceTag("Četba", "Novinky");
            Assert.Equal(new[] { "Důležité", "Novinky" }, db.GetTags("m2"));
            db.SetTag(scope, new[] { "m2" }, "NOVINKY", false);
            Assert.Equal(new[] { "Důležité" }, db.GetTags("m2"));
            db.SetTag(scope, new[] { "m2" }, "Novinky", true);
            db.AddTagName("Navíc");
            db.ReplaceTag("Navíc", null);
            Assert.DoesNotContain(db.TagEntries(scope), e => e.Name == "Navíc");
            for (int i = 0; i < Data.Db.MaxTags; i++) db.SetTag(scope, new[] { "m3" }, "T" + i, true);
            Assert.False(db.SetTag(scope, new[] { "m3" }, "Přes limit", true));
            Assert.Equal(Data.Db.MaxTags, db.GetTags("m3").Count);
            db.SetTags("m3", new List<string> { "Novinky", "Důležité" });

            db.AddPostReceipt("m1", "p1");
            db.AddPostReceipt("m1", "p1");
            Assert.True(db.HasPostReceipt("m1", "p1"));
            Assert.False(db.HasPostReceipt("m1", "p2"));
            Assert.Equal(1, db.CountPostReceipts("m1"));

            string rev1 = db.ConversationRevision(false, "p1");
            string revQueue1 = db.QueueRevision();
            db.UpdateMessageText("m1", "Nový text");
            Assert.Equal("Nový text", db.GetMessage("m1")!.Text);
            db.UpdateMessageState("m2", Protocol.StateSent);
            string rev2 = db.ConversationRevision(false, "p1");
            Assert.NotEqual(rev1, rev2);
            Assert.Equal(rev2, db.ConversationRevision(false, "p1"));
            Assert.NotEqual(revQueue1, db.QueueRevision());

            db.MarkMessageDeleted("ghost", false, "p1");
            db.MarkMessageDeleted("localghost", false, "p1", 123L, true);
            Assert.True(db.IsMessageDeleted("ghost"));
            Assert.True(db.IsMessageDeleted("localghost"));
            List<Data.DeletedRef> deleted = db.GetDeletedRefs(10);
            Assert.Contains(deleted, d => d.Id == "ghost" && !d.Group && d.ConvId == "p1");
            Assert.DoesNotContain(deleted, d => d.Id == "localghost");

            db.DeleteMessage("m3");
            Assert.Null(db.GetMessage("m3"));
            Assert.True(db.IsMessageDeleted("m3"));
            contact = db.GetContact("p1")!;
            Assert.Equal("Odpověď 2", contact.LastMessage);
            Assert.Equal(tSent, contact.LastMessageTime);

            string revUi1 = db.UiRevision();
            string revNotes1 = db.NotesRevision();
            db.SetContactStatus("p1", Protocol.ContactPending);
            Assert.NotEqual(revUi1, db.UiRevision());
            Assert.Equal(revNotes1, db.NotesRevision());
            Assert.Equal(3, db.CountMessages());
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void ClearConversation_RemovesMessages_ReturnsAttachments_And_ResetsPreview()
    {
        string path = TempPath();
        try
        {
            using var db = new Data.Db(path);
            byte[] pub = { 4, 5, 6 };
            db.AddContact("p2", "Bob", pub, Protocol.ContactAccepted,
                new List<string> { "10.0.0.2:1" }, null, null);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var first = new Data.Message("a1", false, "p2", null, "p2", "Bob",
                "Fotka", "att-1", "foto.jpg", 100, "image/jpeg", null,
                now - 10, null, null, Protocol.StateIncoming, true);
            var second = new Data.Message("a2", false, "p2", null, "p2", "Bob",
                "Soubor", "att-2", "dokument.pdf", 200, "application/pdf", null,
                now - 5, null, null, Protocol.StateIncoming, true);
            var plain = new Data.Message("a3", false, "p2", null, "p2", "Bob",
                "Text", null, null, 0, null, null, now, null, null,
                Protocol.StateIncoming, true);
            Assert.True(db.InsertMessage(first));
            Assert.True(db.InsertMessage(second));
            Assert.True(db.InsertMessage(plain));
            Assert.True(first.HasAttachment());
            Assert.True(first.IsImage());
            Assert.False(plain.HasAttachment());
            Assert.Equal("c:p2", first.ConversationKey());
            Assert.Equal("📷 Fotografie – Fotka", Data.Db.Preview(first));

            Assert.Empty(db.ClearConversation(false, null));
            List<string> attachments = db.ClearConversation(false, "p2");
            Assert.Equal(2, attachments.Count);
            Assert.Contains("att-1", attachments);
            Assert.Contains("att-2", attachments);
            Assert.Empty(db.GetMessages(false, "p2", 10));
            Assert.Equal(0, db.CountMessages());
            Assert.True(db.IsMessageDeleted("a1"));
            Assert.True(db.IsMessageDeleted("a2"));
            Assert.True(db.IsMessageDeleted("a3"));
            Assert.DoesNotContain(db.GetDeletedRefs(10), d => d.Id == "a1");
            Data.Contact contact = db.GetContact("p2")!;
            Assert.Equal("", contact.LastMessage);
            Assert.Equal(0L, contact.LastMessageTime);
            Assert.Equal(0, contact.Unread);
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void Groups_Members_ReplaceAndMerge_GroupMessages_And_Invites()
    {
        string path = TempPath();
        try
        {
            using var db = new Data.Db(path);
            byte[] key = { 1, 2, 3 };
            var group = new Data.Group("g1", "Tým", key, "creator", "Zakladatel",
                100L, null, 0, 0, 0, 0, 0);
            db.UpsertGroup(group);
            Data.Group loaded = db.GetGroup("g1")!;
            Assert.Equal("Tým", loaded.Name);
            Assert.Equal(key, loaded.Key);
            Assert.Equal("creator", loaded.CreatorId);
            Assert.Equal("Zakladatel", loaded.CreatorName);
            Assert.False(loaded.Notebook());
            Assert.Equal(0, loaded.Kind);

            db.UpsertMember(new Data.Member("g1", "self", "Já", new byte[] { 1 },
                Protocol.MemberJoined, 10));
            db.UpsertMember(new Data.Member("g1", "bob", "Bob", new byte[] { 2 },
                Protocol.MemberInvited, 20));
            db.UpsertMember(new Data.Member("g1", "carol", "Carol", new byte[] { 3 },
                Protocol.MemberJoined, 5));
            db.UpsertMember(new Data.Member("g1", "left", "Odešel", new byte[] { 4 },
                Protocol.MemberLeft, 1));

            Assert.Equal(3, db.GetMembers("g1").Count);
            Assert.Equal(3, db.GetActiveMembers("g1").Count);
            Assert.Equal(Protocol.MemberLeft, db.GetMember("g1", "left")!.Status);
            Assert.Equal(new[] { "bob" },
                db.GetMemberIdsByStatus("g1", Protocol.MemberInvited).ToArray());
            Assert.Equal(new[] { "carol", "self" },
                db.GetMemberIds("g1").OrderBy(x => x).ToArray());
            Assert.Equal(new[] { "g1" }, db.GetGroupsForMember("self").ToArray());
            Assert.Empty(db.GetGroupsForMember("bob"));
            Assert.Equal(new[] { "g1" },
                db.GetGroupsForMember("bob", Protocol.MemberInvited).ToArray());
            Assert.Equal(2, db.GetGroups(0).Single(g => g.Id == "g1").MemberCount);
            Assert.Empty(db.GetGroups(1));

            db.ReplaceMembers("g1", new List<Data.Member>
            {
                new Data.Member("ignored", "self", "Já", new byte[] { 1 },
                    Protocol.MemberJoined, 10),
                new Data.Member("ignored", "dave", "Dave", new byte[] { 5 },
                    Protocol.MemberJoined, 30)
            }, 777L);
            Assert.Null(db.GetMember("g1", "bob"));
            Data.Member dave = db.GetMember("g1", "dave")!;
            Assert.Equal("g1", dave.GroupId);
            Assert.Equal(777L, db.GetGroup("g1")!.MembersUpdated);
            Assert.Equal(2, db.GetMembers("g1").Count);

            db.RemoveMember("g1", "dave", 900L);
            Data.Member leftDave = db.GetMember("g1", "dave")!;
            Assert.Equal(Protocol.MemberLeft, leftDave.Status);
            Assert.Equal(900L, leftDave.Joined);
            Assert.Single(db.GetActiveMembers("g1"));
            Assert.Equal(new[] { "self" }, db.GetMemberIds("g1").ToArray());

            var a = new List<Data.Member>
            {
                new Data.Member("g1", "x", "X", new byte[] { 9 }, Protocol.MemberJoined, 100L),
                new Data.Member("g1", "y", "Y", new byte[] { 8 }, Protocol.MemberInvited, 50L),
                new Data.Member("g1", "z", "Z", new byte[] { 7 }, Protocol.MemberJoined, 60L)
            };
            var b = new List<Data.Member>
            {
                new Data.Member("g1", "x", "Xleft", null, Protocol.MemberLeft, 100L),
                new Data.Member("g1", "y", "Ynew", new byte[] { 6 }, Protocol.MemberJoined, 80L),
                new Data.Member("g1", "w", "W", new byte[] { 5 }, Protocol.MemberInvited, 70L)
            };
            List<Data.Member> merged = Data.Db.MergeMembers(a, b);
            Assert.Equal(new[] { "x", "y", "z", "w" }, merged.Select(m => m.PeerId).ToArray());
            Data.Member mx = merged.Single(m => m.PeerId == "x");
            Assert.Equal(Protocol.MemberLeft, mx.Status);
            Assert.Equal("Xleft", mx.Name);
            Assert.Equal(new byte[] { 9 }, mx.Pub);
            Data.Member my = merged.Single(m => m.PeerId == "y");
            Assert.Equal(Protocol.MemberJoined, my.Status);
            Assert.Equal(80L, my.Joined);
            Assert.Equal(new byte[] { 6 }, my.Pub);
            Assert.Equal("Z", merged.Single(m => m.PeerId == "z").Name);

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var gm1 = new Data.Message("gm1", true, null, "g1", "self", "Já",
                "Ahoj skupino", null, null, 0, null, null, now - 100, null, null,
                Protocol.StateSent, false);
            var gm2 = new Data.Message("gm2", true, null, "g1", "self", "Já",
                "Odpověď", null, null, 0, null, null, now, null, null,
                Protocol.StateIncoming, true);
            Assert.True(db.InsertMessage(gm1));
            Assert.True(db.InsertMessage(gm2, true));
            Data.Group afterMessages = db.GetGroup("g1")!;
            Assert.Equal("Odpověď", afterMessages.LastMessage);
            Assert.Equal(now, afterMessages.LastMessageTime);
            Assert.Equal(0, afterMessages.Unread);
            Assert.Equal("g:g1", gm1.ConversationKey());

            db.SetTags("gm1", new List<string> { "Důležité", "tým" });
            Assert.Equal(new[] { "Důležité", "tým" }, db.GetAllGroupTags());
            List<Data.SearchResult> allSearch = db.SearchAllGroupMessages("dulezite", null, 10);
            Assert.Single(allSearch);
            Assert.Equal("gm1", allSearch[0].Message.Id);
            Assert.Equal("Tým", allSearch[0].GroupName);
            Assert.Contains("Důležité", allSearch[0].Tags!);
            List<Data.SearchResult> tagSearch = db.SearchAllGroupMessages("", "tým", 10);
            Assert.Single(tagSearch);
            Assert.Equal("gm1", tagSearch[0].Message.Id);
            List<Data.SearchResult> groupSearch =
                db.SearchGroupMessages("g1", "odpoved", null, 10);
            Assert.Single(groupSearch);
            Assert.Equal("gm2", groupSearch[0].Message.Id);
            Assert.Equal("Tým", groupSearch[0].GroupName);

            Assert.Equal(new[] { "gm2", "gm1" },
                db.GetGroupMessageIds("g1", 10).ToArray());
            Assert.Equal(new[] { "gm2" },
                db.GetGroupPostsForSync("g1", new List<string> { "gm1" }, 10)
                    .Select(m => m.Id).ToArray());
            Assert.Equal(new[] { "gm2" },
                db.GetGroupPostsMissingNewest("g1", new List<string> { "gm1" }, 10, true)
                    .Select(m => m.Id).ToArray());
            Assert.Equal(new[] { "gm1", "gm2" },
                db.GetAllGroupPosts("g1", 10).Select(m => m.Id).ToArray());

            byte[] payload = { 7, 8 };
            db.PutGroupInvite("inv1", "peer1", "inv-msg1", "Pozvi do sešitu",
                1, payload, 1234L);
            Data.GroupInvite? invite = db.GetGroupInvite("inv1");
            Assert.NotNull(invite);
            Assert.Equal("inv1", invite!.GroupId);
            Assert.Equal("peer1", invite.PeerId);
            Assert.Equal("inv-msg1", invite.MsgId);
            Assert.Equal("Pozvi do sešitu", invite.Name);
            Assert.Equal(1, invite.Kind);
            Assert.True(invite.Notebook());
            Assert.Equal(payload, invite.Payload);
            Assert.Equal(1234L, invite.Updated);
            Assert.Equal(Data.GroupInvite.InvitePending, invite.State);
            Dictionary<string, Data.GroupInvite> forPeer = db.GetGroupInvitesFor("peer1");
            Assert.True(forPeer.ContainsKey("inv-msg1"));
            Assert.Equal("inv1", forPeer["inv-msg1"].GroupId);
            db.SetGroupInviteState("inv1", Data.GroupInvite.InviteAccepted);
            Assert.Equal(Data.GroupInvite.InviteAccepted, db.GetGroupInvite("inv1")!.State);
            db.PutGroupInvite("inv1", "peer1", "inv-msg2", "Nová",
                0, new byte[] { 1 }, 2345L);
            Data.GroupInvite replaced = db.GetGroupInvite("inv1")!;
            Assert.Equal("inv-msg2", replaced.MsgId);
            Assert.Equal(Data.GroupInvite.InvitePending, replaced.State);
            Assert.False(replaced.Notebook());
        }
        finally
        {
            Cleanup(path);
        }
    }

    [Fact]
    public void Notes_BaseUpdated_Payload_Tags_Filter_And_GroupCleanup()
    {
        string path = TempPath();
        try
        {
            using var db = new Data.Db(path);
            byte[] key = { 4, 5, 6 };
            var notebook = new Data.Group("nb1", "Sešit", key, "self", "Já",
                500L, null, 0, 0, 0, 0, 1);
            db.UpsertGroup(notebook);
            Data.Group loaded = db.GetGroup("nb1")!;
            Assert.True(loaded.Notebook());
            Assert.Equal(1, loaded.Kind);
            Assert.Single(db.GetGroups(1));
            Assert.Empty(db.GetGroups(0));

            var note = new Data.Note("n1", "nb1", null, "Tělo poznámky",
                "self", "Já", 0L, 1000L, false);
            Assert.True(db.PutNote(note, false));
            Data.Note saved = db.GetNote("n1")!;
            Assert.Equal("", saved.Title);
            Assert.Equal("Tělo poznámky", saved.Content);
            Assert.Equal(1000L, saved.Created);
            Assert.Equal(0L, db.GetNoteBase("n1"));

            db.SetNoteBase("n1", 1500L);
            Assert.Equal(1500L, db.GetNoteBase("n1"));
            db.SetNoteBase("n1", 1200L);
            Assert.Equal(1500L, db.GetNoteBase("n1"));
            Assert.False(db.PutNote(new Data.Note("n1", "nb1", "Starší", "x",
                "self", "Já", 0L, 900L, false), true));
            Assert.Equal("Tělo poznámky", db.GetNote("n1")!.Content);
            Assert.Equal(1500L, db.GetNoteBase("n1"));

            Assert.True(db.PutNote(new Data.Note("n1", "nb1", "Nový titulek", "Nové tělo",
                "self", "Já", 1100L, 2000L, false), true));
            Data.Note newer = db.GetNote("n1")!;
            Assert.Equal("Nový titulek", newer.Title);
            Assert.Equal(2000L, newer.Updated);
            Assert.Equal(1100L, newer.Created);
            Assert.Equal(0L, db.GetNoteBase("n1"));

            db.SetNoteTags("n1", new List<string> { "  Práce ", "", "Doma" });
            Assert.Equal(new[] { "Doma", "Práce" }, db.GetNoteTags("n1"));
            Assert.Equal(new[] { "Doma", "Práce" }, db.GetAllNoteTags());
            Dictionary<string, List<string>> tagsFor = db.GetNoteTagsFor("nb1");
            Assert.True(tagsFor.ContainsKey("n1"));
            Assert.Equal(new[] { "Doma", "Práce" }, tagsFor["n1"]);
            Dictionary<string, List<string>> allTags = db.GetNoteTagsFor(null);
            Assert.True(allTags.ContainsKey("n1"));

            // Okno štítků u poznámek (společné všem sešitům).
            Assert.Equal(new[] { "n1" }, db.GetNotes(null, null, new List<string> { "PRÁCE", "doma" }, true, 10).Select(n => n.Id));
            Assert.Empty(db.GetNotes(null, null, new List<string> { TagList.None }, true, 10));
            Assert.Equal(0, db.CountUntagged(Data.Db.NoteTagScope));
            db.ReplaceTag("Práce", "Doma");
            Assert.Equal(new[] { "Doma" }, db.GetNoteTags("n1"));
            Assert.Equal(new[] { new TagList.Entry("Doma", 1) }, db.TagEntries(Data.Db.NotebookTagScope("nb1")));
            Assert.Equal(new[] { new TagList.Entry("Doma", 1) }, db.TagEntries(Data.Db.AllTagScope));

            byte[] payload = { 10, 11, 12 };
            db.PutNotePayload("n1", payload);
            Assert.Equal(payload, db.GetNotePayload("n1"));
            Assert.Equal(1, db.CountNotes("nb1"));
            Assert.Equal(1, db.CountNotes(null));

            List<Data.Note> listed = db.GetNotes("nb1", "Nový", new List<string> { "Doma" }, true, 10);
            Assert.Single(listed);
            Assert.Equal("n1", listed[0].Id);
            Assert.Empty(db.GetNotes("nb1", "%", null, true, 10));
            Assert.Empty(db.GetNotes("nb1", "_", null, true, 10));

            var deletedNote = new Data.Note("n2", "nb1", "Smazaná", "x",
                "self", "Já", 100L, 2500L, true);
            Assert.True(db.PutNote(deletedNote, false));
            Assert.Equal(1, db.CountNotes("nb1"));
            Assert.Equal(new[] { "n1", "n2" },
                db.GetAllNotes("nb1", 10).Select(n => n.Id).ToArray());

            string rev = db.NotesRevision();
            Assert.True(db.PutNote(new Data.Note("n1", "nb1", "Nový titulek", "Nové tělo",
                "self", "Já", 1100L, 3000L, false), true));
            Assert.NotEqual(rev, db.NotesRevision());

            db.DeleteGroup("nb1");
            Assert.Null(db.GetGroup("nb1"));
            Assert.Null(db.GetNote("n1"));
            Assert.Empty(db.GetAllNotes("nb1", 10));
            // Štítek zůstává ve společném seznamu a přiřazení ve stavu pro jiná zařízení, tady už ho ale nic nemá.
            Assert.Equal(new[] { new TagList.Entry("Doma", 0) }, db.TagEntries(Data.Db.NoteTagScope));
            Assert.Null(db.GetNotePayload("n1"));
        }
        finally
        {
            Cleanup(path);
        }
    }

    /// <summary>Databáze z 0.9.32 (verze 10): štítky a založené názvy přejdou do společného seznamu s nejstarším časem.</summary>
    [Fact]
    public void Tags_Migrate_From_Version_10()
    {
        string path = TempPath();
        try
        {
            using (var db = new Data.Db(path)) db.SetTags("jiná", new List<string> { "smaže se" });
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + path + ";Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DROP TABLE tag_state; DROP TABLE my_devices; DELETE FROM tags;" +
                    "CREATE TABLE tag_names(scope TEXT NOT NULL, tag TEXT NOT NULL, PRIMARY KEY(scope, tag));" +
                    "INSERT INTO tag_names VALUES('g:x','Nepoužitý'),('n','VÍRA');" +
                    "INSERT INTO tags VALUES('m1','Víra'),('m2','Víra'),('m3','víra');" +
                    "INSERT INTO note_tags VALUES('n1','Práce'); PRAGMA user_version=10";
                cmd.ExecuteNonQuery();
            }
            using (var db = new Data.Db(path))
            {
                Assert.Equal(new[] { "Nepoužitý", "Práce", "Víra" }, db.TagEntries(Data.Db.AllTagScope).Select(e => e.Name));
                Assert.Equal(new[] { "Víra" }, db.GetTags("m3"));
                Assert.Equal(new[] { "Práce" }, db.GetNoteTags("n1"));
                List<TagSync.Known> rows = Enumerable.Range(0, TagSync.Buckets).SelectMany(b => db.TagKnown(b)).ToList();
                Assert.Equal(7, rows.Count); // 3 názvy, 3 zprávy, 1 poznámka
                Assert.All(rows, r => Assert.Equal(TagSync.Legacy, r.Updated));
                Assert.Equal(0, db.MyDevice("p1"));
            }
            // Podruhé se už nic nepřevádí.
            using (var db = new Data.Db(path)) Assert.Equal(new[] { "Víra" }, db.GetTags("m1"));
        }
        finally
        {
            Cleanup(path);
        }
    }
}
