using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>JwServer shodně s Javou (tests/JwServerTest.java): windows/vectors/jwserver.json.</summary>
public class JwServerTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string? Text(JsonNode? n) => n?.GetValue<string>();
    private static string Str(JsonNode? n) => n is null ? "" : n.GetValue<string>();

    /// <summary>Číslo z JSON: celé přesně, 5.0 přes double.</summary>
    private static long Long(JsonNode? n)
    {
        if (n is null) return 0;
        if (n.GetValueKind() != JsonValueKind.Number) throw new InvalidOperationException("čekáno číslo");
        string s = n.ToJsonString();
        if (long.TryParse(s, NumberStyles.AllowLeadingSign, Inv, out long v)) return v;
        return (long)n.GetValue<double>();
    }

    private static int Int(JsonNode? n) => unchecked((int)Long(n));

    private static byte[] Hex(string s) => Convert.FromHexString(s);

    /// <summary>[číslo, název, otisk, den změny, nový]</summary>
    private static JwServer.Article Art(JsonNode o)
    {
        JsonArray r = o.AsArray();
        var a = new JwServer.Article { Id = Long(r[0]), Title = Str(r[1]), Print = Str(r[2]) };
        if (r.Count > 3)
        {
            a.Changed = Str(r[3]);
            a.Added = Int(r[4]) == 1;
        }
        return a;
    }

    private static List<JwServer.Article> Arts(JsonNode? l)
    {
        var o = new List<JwServer.Article>();
        foreach (JsonNode? x in l!.AsArray()) o.Add(Art(x!));
        return o;
    }

    private static JwServer.Publication? Pub(JsonNode? o)
    {
        JsonArray r = o!.AsArray();
        JwServer.Publication? p = JwServer.ReadPublication(Text(r[0]), Int(r[1]), Int(r[2]), Text(r[3]), Text(r[4]), Text(r[5]), Text(r[6]), Int(r[7]));
        if (p != null && r.Count > 8)
        {
            p.Articles = Int(r[8]);
            p.Changed = Str(r[9]);
        }
        return p;
    }

    private static List<JwServer.Publication> Pubs(JsonNode? l)
    {
        var o = new List<JwServer.Publication>();
        foreach (JsonNode? x in l!.AsArray()) o.Add(Pub(x)!);
        return o;
    }

    private static JsonNode? PubNode(JwServer.Publication? p) => p is null ? null : new JsonObject
    {
        ["symbol"] = p.Symbol, ["issue"] = p.Issue, ["type"] = p.Type, ["year"] = p.Year,
        ["title"] = p.Title, ["series"] = p.Series, ["cover"] = p.Cover,
        ["articles"] = p.Articles, ["changed"] = p.Changed
    };

    private static JsonObject Records(List<KeyValuePair<string, string>> m)
    {
        var o = new JsonObject();
        foreach (KeyValuePair<string, string> e in m) o[e.Key] = JsonNode.Parse(e.Value);
        return o;
    }

    /// <summary>DateTime jako LocalDateTime.toString(): sekundy jen když nejsou nula.</summary>
    private static string Local(DateTime t) =>
        t.ToString("yyyy-MM-dd'T'HH:mm", Inv) + (t.Second != 0 ? ":" + t.ToString("ss", Inv) : "");

    private static JsonNode? Run(string op, JsonNode? v, PluginPackage pkg)
    {
        switch (op)
        {
            case "otisk":
            {
                var p = new JwServer.Prints();
                try
                {
                    foreach (JsonNode? o in v!.AsArray())
                    {
                        JsonArray r = o!.AsArray();
                        p.Word(Str(r[0]), Hex(Str(r[1])), Hex(Str(r[2])), Hex(Str(r[3])));
                    }
                }
                catch (FormatException) { return null; }
                var res = new JsonObject();
                for (int i = 0; i < 1000; i++)
                {
                    string? x = p.Of(i);
                    if (x != null) res[i.ToString(Inv)] = x;
                }
                return res;
            }
            case "obsah":
                return JwServer.ContentPrint(Hex(Str(v)));
            case "sloucit":
            {
                JsonObject m = v!.AsObject();
                List<JwServer.Article> now = Arts(m["nove"]);
                bool any = JwServer.Merge(Arts(m["stare"]), now, m["sledovat"]!.GetValue<bool>(), "2027-01-02");
                var l = new JsonArray();
                foreach (JwServer.Article a in now) l.Add(new JsonArray(a.Changed, a.Added ? 1.0 : 0.0));
                return new JsonArray(any, l);
            }
            case "clanek":
            {
                JsonArray r = v!.AsArray();
                JwServer.Article? a = JwServer.ReadArticle(Long(r[0]), Text(r[1]), Text(r[2]), Text(r[3]), Text(r[4]), "x");
                return a == null ? null : new JsonArray(a.Title, a.Above);
            }
            case "zaznamy":
            {
                JsonObject m = v!.AsObject();
                var p = new Dictionary<string, List<JwServer.Article>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, JsonNode?> e in m["pub"]!.AsObject()) p[e.Key] = Arts(e.Value);
                return Records(JwServer.ArticleRecords(Str(m["soubor"]), p));
            }
            case "rozsahy":
            {
                var t = new SortedDictionary<long, string>();
                foreach (KeyValuePair<string, JsonNode?> e in v!.AsObject())
                    t[long.Parse(e.Key, Inv)] = Str(e.Value);
                return JsonNode.Parse(JwServer.Ranges(t));
            }
            case "katalog":
                return Records(JwServer.CatalogRecords(Pubs(v)));
            case "katalog-radek":
                return PubNode(Pub(v));
            case "poradi":
            {
                JsonObject m = v!.AsObject();
                var reading = new HashSet<string>();
                foreach (JsonNode? o in m["rozectene"]!.AsArray()) reading.Add(Str(o));
                var l = new JsonArray();
                foreach (JwServer.Publication p in JwServer.Order(Pubs(m["pub"]), reading)) l.Add(p.Key());
                return l;
            }
            case "adresa-katalogu":
                return JwServer.CatalogUrl(Text(v));
            case "adresa-odkazu":
            {
                JsonArray r = v!.AsArray();
                return JwServer.LinkUrl(Str(r[0]), Int(r[1]));
            }
            case "adresa-souboru":
                return JwServer.FileUrl(Text(v));
            case "nahrazen":
            {
                JsonArray r = v!.AsArray();
                return JwServer.Replaced(JwServer.Parse(Text(r[0]))!, Text(r[1]));
            }
            case "pristi":
            {
                JsonArray r = v!.AsArray();
                var c = new JwServer.Config { Time = TimeOnly.Parse(Str(r[0]), Inv) };
                return Local(c.NextAfter(DateTime.Parse(Str(r[1]), Inv)));
            }
            case "nastaveni":
            {
                JsonArray r = v!.AsArray();
                try { return JsonNode.Parse(JwServer.Normalize(pkg, Str(r[0]), JwServer.Parse(Text(r[1])), "n", 77).Json()); }
                catch (IOException) { return null; }
            }
            case "uplny":
            {
                JsonArray r = v!.AsArray();
                return JwServer.Complete(Int(r[0]), Int(r[1]));
            }
            case "rozectena":
                return JwServer.Reading(Text(v));
            default:
                throw new InvalidOperationException("neznámý op " + op);
        }
    }

    /// <summary>Stejná čísla jako double (5 = 5.0), objekty podle klíčů, pole podle pořadí.</summary>
    private static bool Same(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is JsonObject oa && b is JsonObject ob)
        {
            if (oa.Count != ob.Count) return false;
            foreach (KeyValuePair<string, JsonNode?> e in oa)
                if (!ob.TryGetPropertyValue(e.Key, out JsonNode? v) || !Same(e.Value, v)) return false;
            return true;
        }
        if (a is JsonArray aa && b is JsonArray ab)
        {
            if (aa.Count != ab.Count) return false;
            for (int i = 0; i < aa.Count; i++) if (!Same(aa[i], ab[i])) return false;
            return true;
        }
        JsonValueKind ka = a.GetValueKind(), kb = b.GetValueKind();
        if (ka != kb) return false;
        if (ka == JsonValueKind.Number) return a.GetValue<double>() == b.GetValue<double>();
        if (ka == JsonValueKind.String) return string.Equals(a.GetValue<string>(), b.GetValue<string>(), StringComparison.Ordinal);
        if (ka is JsonValueKind.True or JsonValueKind.False) return true;
        return string.Equals(a.ToJsonString(), b.ToJsonString(), StringComparison.Ordinal);
    }

    private static string Show(JsonNode? n) => n is null ? "null" : n.ToJsonString();

    [Fact]
    public void CasesMatchJava()
    {
        PluginPackage pkg = PluginPackage.BuiltIn(Encoding.UTF8.GetBytes(
            """{"id":"otutom.a","nazev":"A","verze":"1","autor":"A","minAplikace":"0.9.10","platformy":["android"],"opravneni":["data","json","jwpub"],"vstup":"main.js","kolekce":[{"id":"seznamy","nazev":"S"},{"id":"stav","nazev":"T"}]}"""),
            "main.js", Array.Empty<byte>());
        JsonArray cases = JsonNode.Parse(File.ReadAllText(PluginStoreTests.VectorFile("jwserver.json")))!.AsArray();
        Assert.Equal(73, cases.Count);
        int i = 0;
        foreach (JsonNode? c in cases)
        {
            JsonObject m = c!.AsObject();
            string op = Str(m["op"]);
            JsonNode? got = null;
            try { got = Run(op, m["vstup"], pkg); }
            catch (Exception e)
            {
                Assert.Fail("případ " + i + " " + op + ": vyjímka " + e.GetType().Name + ": " + e.Message);
                continue;
            }
            JsonNode? want = m["vystup"];
            if (!Same(got, want))
                Assert.Fail("případ " + i + " " + op + ": " + Show(got) + " místo " + Show(want));
            i++;
        }
        Assert.Equal(73, i);
    }

    /// <summary>Velký seznam se rozdělí a po spojení v něm nic nechybí.</summary>
    [Fact]
    public void SplitKeepsEveryArticle()
    {
        var l = new List<JwServer.Article>();
        for (int i = 1; i <= 6000; i++)
            l.Add(new JwServer.Article { Id = i, Title = "Článek s delším názvem číslo " + i });
        var p = new Dictionary<string, List<JwServer.Article>>(StringComparer.Ordinal)
        {
            ["it"] = l,
            ["zz"] = l.GetRange(0, 2)
        };
        List<KeyValuePair<string, string>> r = JwServer.ArticleRecords("it", p);
        int n = 0;
        foreach (KeyValuePair<string, string> e in r)
        {
            Assert.True(e.Value.Length <= JwServer.MaxRecord + 100, "dlouhý záznam " + e.Value.Length);
            JsonNode? d = JsonNode.Parse(e.Value)?["d"];
            JsonNode? part = d?["it"];
            if (part != null)
                foreach (JsonNode? x in part.AsArray())
                    if (Int(x?["i"]) != ++n) Assert.Fail("pořadí " + n);
        }
        string? first = r.FirstOrDefault(x => x.Key == "c.it").Value;
        int dal = first == null ? -1 : Int(JsonNode.Parse(first)!["dal"]);
        Assert.True(n == 6000 && r.Count >= 2 && first != null && dal == r.Count - 1,
            "dělení " + n + " " + string.Join(",", r.Select(x => x.Key)));
    }
}
