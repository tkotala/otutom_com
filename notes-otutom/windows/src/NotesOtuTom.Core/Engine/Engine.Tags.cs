using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;

namespace NotesOtuTom.Core.Engine;

// Společné štítky mých zařízení (0.9.33), vzor: Engine.java, oddíl „společné štítky“; popis spec/07-stitky.md.
public sealed partial class Engine
{
    /// <summary>První verze se společnými štítky.</summary>
    private const string TagsSince = "0.9.33";
    /// <summary>První verze se štítky záznamů doplňků; starší o nich nesmí vědět, jinak by se součty nikdy neshodly.</summary>
    private const string PluginTagsSince = "0.9.37";

    /// <summary>Štítky jdou jen zařízení, které jsme si jako své označili navzájem.</summary>
    private bool SharesTags(string peerId) =>
        _db.GetContact(peerId)?.Accepted() == true && _db.MyDevice(peerId) == 1 && _db.MarkedByPeer(peerId)
        && !AppInfo.VersionOlder(_db.GetContactAppVersion(peerId), TagsSince);

    private bool SharesPluginTags(string? peerId) => peerId != null && !AppInfo.VersionOlder(_db.GetContactAppVersion(peerId), PluginTagsSince);

    /// <summary>Odpověď uživatele „je to moje zařízení“; druhé straně se řekne hned, nebo po spojení.</summary>
    public void SetMyDevice(string peerId, bool mine)
    {
        Dictionary<string, long> before = MineSince();
        _db.SetMyDevice(peerId, mine);
        if (mine) KeepDirect(before);
        else DropFromMine(peerId);
        _ = Task.Run(() =>
        {
            foreach (Connection x in AllConnections(peerId)) SendMyDevice(x);
            if (AnyConnection(peerId) is not { } c) return;
            StartTagSync(c);
            StartSetSync(c);
        });
        SchedulePluginMerge();
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Zařízení už není moje: ze společné sestavy je hned venku.</summary>
    private void DropFromMine(string peerId)
    {
        lock (_rosterLock)
        {
            SetRoster.State s = SetRoster.Evaluate(_db.RosterItems(DeviceSets.Mine));
            if (!s.Members.Contains(peerId) && !s.Proposed.Contains(peerId)) return;
            RemoveFromRoster(DeviceSets.Mine, new[] { peerId });
            SettleRoster(DeviceSets.Mine);
        }
        AfterRoster(new[] { DeviceSets.Mine }, null);
    }

    private void SendMyDevice(Connection c)
    {
        if (c.PeerId is not { } peer || AppInfo.VersionOlder(_db.GetContactAppVersion(peer), TagsSince)) return;
        c.Send(Protocol.MyDevice, CodecUtil.DropType(new BufOut(0).U8(1).U8(_db.MyDevice(peer) == 1 ? 1 : 0).Finish()));
    }

    private void HandleMyDevice(Connection c, byte[] payload)
    {
        var r = new BufIn(payload);
        if (r.U8() != 1) return;
        bool on = r.U8() == 1;
        if (c.PeerId is not { } peer || _db.GetContact(peer)?.Accepted() != true) return;
        Dictionary<string, long> before = MineSince();
        _db.SetMarkedByPeer(peer, on);
        if (on) KeepDirect(before);
        else if (!SharesRoster(peer)) DropFromMine(peer);
        StartTagSync(c);
        StartSetSync(c);
        if (on) SchedulePluginMerge();
    }

    /// <summary>Porovnání začíná vždy zařízení s menším ID, aby neběželo dvakrát.</summary>
    private void StartTagSync(Connection c)
    {
        if (c.PeerId is not { } peer || string.CompareOrdinal(EnsureIdentity().Id, peer) >= 0 || !SharesTags(peer)) return;
        c.Send(Protocol.TagState, TagSync.EncodeSums(new[] { Total(_db.TagSums(SharesPluginTags(peer))) }));
    }

    private static long Total(long[] sums) => sums.Aggregate(0L, (a, b) => a ^ b);

    private void HandleTagState(Connection c, byte[] payload)
    {
        if (c.PeerId is not { } peer || !SharesTags(peer)) return;
        TagSync.State s = TagSync.DecodeState(payload);
        bool plugins = SharesPluginTags(peer);
        switch (s.What)
        {
            case TagSync.Sum:
            {
                long[] mine = _db.TagSums(plugins);
                if (Total(mine) != s.SumValues[0]) c.Send(Protocol.TagState, TagSync.EncodeSums(mine));
                break;
            }
            case TagSync.Sums:
            {
                long[] mine = _db.TagSums(plugins);
                for (int i = 0; i < mine.Length; i++)
                    if (mine[i] != s.SumValues[i]) c.Send(Protocol.TagState, TagSync.EncodeKnown(i, _db.TagKnown(i, plugins)));
                break;
            }
            case TagSync.KnownList:
            {
                var theirs = new Dictionary<string, TagSync.Known>();
                foreach (TagSync.Known k in s.KnownRows) theirs[k.Pos] = k;
                List<string> send = new(), want = new();
                foreach (TagSync.Known k in _db.TagKnown(s.Bucket, plugins))
                {
                    theirs.Remove(k.Pos, out TagSync.Known? t);
                    if (t != null && t.Hash == k.Hash) continue;
                    if (t == null || t.Updated <= k.Updated) send.Add(k.Pos);
                    if (t != null && t.Updated >= k.Updated) want.Add(k.Pos);
                }
                want.AddRange(theirs.Keys);
                SendTags(c, _db.TagRows(send));
                if (want.Count > 0) c.Send(Protocol.TagState, TagSync.EncodeWant(want));
                break;
            }
            default:
                SendTags(c, _db.TagRows(s.WantRows));
                break;
        }
    }

    private void SendTags(Connection c, List<TagSync.Row> rows)
    {
        if (!SharesPluginTags(c.PeerId)) rows = rows.Where(r => r.Kind != TagSync.Plugin).ToList();
        foreach (TagSync.Row[] part in rows.Chunk(TagSync.DataRows))
            if (!c.Send(Protocol.TagData, TagSync.EncodeRows(part))) return;
    }

    private void HandleTagData(Connection c, byte[] payload)
    {
        if (c.PeerId is not { } peer || !SharesTags(peer)) return;
        List<TagSync.Row> rows = TagSync.DecodeRows(payload), changed = _db.ApplyTags(rows);
        if (changed.Count == 0) return;
        // Co z přijatého teprve vyplynulo (přejmenování starších přiřazení), musí znát i odesílatel.
        HashSet<(string, long)> came = rows.Select(r => (r.Pos(), r.Hash())).ToHashSet();
        SendTags(c, changed.Where(r => !came.Contains((r.Pos(), r.Hash()))).ToList());
        ShareTags(changed, peer);
        if (changed.Any(r => r.Kind == TagSync.Plugin && _db.PluginSpaceMerged(r.Id[..32]))) SchedulePluginMerge();
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Změny pošle ostatním mým připojeným zařízením; nepřipojená je dostanou při spojení.</summary>
    private void ShareTags(List<TagSync.Row> rows, string? except)
    {
        try
        {
            foreach (DataContact ct in _db.GetContacts())
            {
                if (ct.Id == except || !SharesTags(ct.Id)) continue;
                if (AnyConnection(ct.Id) is { } c) SendTags(c, rows);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "štítky ostatním zařízením", t);
        }
    }
}
