using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Vložený objekt v poznámce (obdoba NoteMarkup.ObjectData.java).</summary>
public sealed class NoteObjectData
{
    public string Id { get; }
    public string Name { get; }
    public string Mime { get; }
    public long Size { get; }

    public NoteObjectData(string id, string name, string mime, long size)
    {
        Id = id ?? "";
        Name = name ?? "";
        Mime = mime ?? "";
        Size = size;
    }

    public bool Image() => AttachmentStore.IsImage(Mime, Name);

    public string Token() =>
        "[[o|" + Id + "|" + NoteMarkup.Encode(Name) + "|" + NoteMarkup.Encode(Mime)
        + "|" + Size + "]]";
}

/// <summary>Vzhled editoru poznámek podle nastavení (Prefs note*).</summary>
public sealed class NoteStyle
{
    public double FontPx { get; }
    public double HeadingStep { get; }
    public double HeadingSpace { get; }
    public double BlockSpace { get; }

    public NoteStyle(int fontPx, int headingStep, int headingSpace, int blockSpace)
    {
        FontPx = Math.Max(10, fontPx);
        HeadingStep = Math.Max(0, headingStep);
        HeadingSpace = Math.Max(0, headingSpace);
        BlockSpace = Math.Max(0, blockSpace);
    }

    public double HeadingPx(int level)
    {
        int l = Math.Max(1, Math.Min(4, level));
        return FontPx + (4 - l) * HeadingStep;
    }

    public static NoteStyle FromPrefs(Prefs prefs) =>
        new(prefs.NoteFontSp(), prefs.NoteHeadingStep(),
            prefs.NoteHeadingSpace(), prefs.NoteBlockSpace());

    public static NoteStyle Default() => new(16, 4, 12, 8);
}

/// <summary>
/// Lehké značkování poznámek ve stejném formátu jako Android NoteMarkup.java.
/// Do textu se ukládají jen čitelné značky, formátování se při otevření převede
/// na WPF FlowDocument elementy a při uložení zpět na značky.
/// </summary>
public static class NoteMarkup
{
    public const char TaskOpen = '\u2610';
    public const char TaskDone = '\u2611';
    private const string ObjectPrefix = "[[o|";
    private const string ObjectSuffix = "]]";
    public const string TaskDoneTag = "NotesOtuTom.TaskDone";

    private static readonly Regex NumberPrefixRegex =
        new(@"^(\d{1,4})\. ", RegexOptions.Compiled);

    private static readonly Regex HeadingPrefixRegex =
        new(@"(?m)^#{1,4} ", RegexOptions.Compiled);

    // ---------------------------------------------------------------- objekty

    public static string Encode(string? s)
    {
        if (s == null) s = "";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(s))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string Decode(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        try
        {
            string v = s.Replace('-', '+').Replace('_', '/');
            switch (v.Length % 4)
            {
                case 2: v += "=="; break;
                case 3: v += "="; break;
            }
            return Encoding.UTF8.GetString(Convert.FromBase64String(v));
        }
        catch
        {
            return "";
        }
    }

    private static NoteObjectData? ParseObject(string body)
    {
        string[] parts = body.Split('|');
        if (parts.Length < 4) return null;
        string id = parts[0];
        if (!Regex.IsMatch(id, "^[0-9a-f]{32}$")) return null;
        string name = Decode(parts[1]);
        string mime = Decode(parts[2]);
        long.TryParse(parts[3], out long size);
        return new NoteObjectData(id, name, mime, size);
    }

    public static List<NoteObjectData> ObjectsIn(string? markup)
    {
        var list = new List<NoteObjectData>();
        if (markup == null) return list;
        int i = 0;
        while (true)
        {
            int start = markup.IndexOf(ObjectPrefix, i, StringComparison.Ordinal);
            if (start < 0) break;
            int end = markup.IndexOf(ObjectSuffix, start + ObjectPrefix.Length,
                StringComparison.Ordinal);
            if (end < 0) break;
            NoteObjectData? d = ParseObject(markup.Substring(
                start + ObjectPrefix.Length, end - start - ObjectPrefix.Length));
            if (d != null) list.Add(d);
            i = end + ObjectSuffix.Length;
        }
        return list;
    }

    // ---------------------------------------------------------------- čistý text

    /// <summary>Čistý text bez značek – pro náhled v seznamu poznámek.</summary>
    public static string Plain(string? markup)
    {
        if (markup == null) return "";
        string s = markup;
        s = HeadingPrefixRegex.Replace(s, "");
        s = Regex.Replace(s, @"(?m)^\[ \] ", TaskOpen + " ");
        s = Regex.Replace(s, @"(?m)^\[[xX]\] ", TaskDone + " ");
        s = s.Replace("**", "").Replace("~~", "");
        s = Regex.Replace(s, @"(?<!\w)_(.*?)_(?!\w)", "$1");
        s = Regex.Replace(s, @"\[(.*?)\]\((.*?)\)", "$1");
        foreach (NoteObjectData d in ObjectsIn(markup))
            s = s.Replace(d.Token(), d.Name);
        s = s.Replace("\n", " ").Replace('\uFFFC', ' ');
        return s.Trim();
    }

    // ---------------------------------------------------------------- parsování

    public static FlowDocument Parse(string? markup, NoteStyle style,
        Func<NoteObjectData, Inline> objectFactory)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = style.FontPx,
            TextAlignment = TextAlignment.Left,
            Background = Brushes.Transparent
        };
        string src = (markup ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        int pos = 0;
        while (pos <= src.Length)
        {
            int nl = src.IndexOf('\n', pos);
            int end = nl < 0 ? src.Length : nl;
            Paragraph p = ParseLine(src, pos, end, style, objectFactory);
            doc.Blocks.Add(p);
            if (nl < 0) break;
            pos = nl + 1;
        }
        return doc;
    }

    private static Paragraph ParseLine(string src, int start, int end, NoteStyle style,
        Func<NoteObjectData, Inline> objectFactory)
    {
        int contentStart = start;
        int level = 0;
        int hashes = 0;
        while (contentStart + hashes < end && src[contentStart + hashes] == '#' && hashes < 4)
            hashes++;
        if (hashes > 0 && contentStart + hashes < end
            && src[contentStart + hashes] == ' ')
        {
            level = hashes;
            contentStart += hashes + 1;
        }

        var p = new Paragraph();
        ApplyParagraphPaper(p, level, style);

        bool task = false;
        bool done = false;
        if (end - contentStart >= 4 && src[contentStart] == '['
            && src[contentStart + 2] == ']' && src[contentStart + 3] == ' ')
        {
            char mark = src[contentStart + 1];
            if (mark == ' ' || mark == 'x' || mark == 'X')
            {
                task = true;
                done = mark != ' ';
                contentStart += 4;
            }
        }
        else if (end - contentStart == 3 && string.CompareOrdinal(src, contentStart, "[ ]", 0, 3) == 0)
        {
            task = true;
            contentStart = end;
        }

        if (task)
        {
            p.Inlines.Add(new Run((done ? TaskDone : TaskOpen) + " "));
        }
        ParseInline(src, contentStart, end, p.Inlines, objectFactory);
        if (task) RefreshTaskVisual(p);
        return p;
    }

    private static void ParseInline(string s, int from, int to, InlineCollection target,
        Func<NoteObjectData, Inline> objectFactory)
    {
        int i = from;
        var buffer = new StringBuilder();
        void Flush()
        {
            if (buffer.Length == 0) return;
            target.Add(new Run(buffer.ToString()));
            buffer.Clear();
        }

        while (i < to)
        {
            if (i + 1 < to && s[i] == '*' && s[i + 1] == '*')
            {
                int close = s.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close >= 0 && close < to)
                {
                    Flush();
                    var bold = new Bold();
                    ParseInline(s, i + 2, close, bold.Inlines, objectFactory);
                    if (bold.Inlines.Count > 0) target.Add(bold);
                    i = close + 2;
                    continue;
                }
            }
            if (i + 1 < to && s[i] == '~' && s[i + 1] == '~')
            {
                int close = s.IndexOf("~~", i + 2, StringComparison.Ordinal);
                if (close >= 0 && close < to)
                {
                    Flush();
                    var strike = new Span
                    {
                        TextDecorations = TextDecorations.Strikethrough
                    };
                    ParseInline(s, i + 2, close, strike.Inlines, objectFactory);
                    if (strike.Inlines.Count > 0) target.Add(strike);
                    i = close + 2;
                    continue;
                }
            }
            if (s[i] == '_' && (i == from || !char.IsLetterOrDigit(s[i - 1])))
            {
                int close = s.IndexOf('_', i + 1);
                if (close > i + 1 && close < to)
                {
                    Flush();
                    var italic = new Italic();
                    ParseInline(s, i + 1, close, italic.Inlines, objectFactory);
                    if (italic.Inlines.Count > 0) target.Add(italic);
                    i = close + 1;
                    continue;
                }
            }
            if (s[i] == '[')
            {
                int rb = s.IndexOf("](", i + 1, StringComparison.Ordinal);
                int rp = rb >= 0 ? s.IndexOf(')', rb + 2) : -1;
                if (rb > 0 && rp > rb && rp < to)
                {
                    string url = s.Substring(rb + 2, rp - rb - 2);
                    Flush();
                    var link = new Hyperlink
                    {
                        Tag = url,
                        ToolTip = url,
                        Foreground = UiHelpers.Brush("LinkBrush")
                    };
                    if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
                        link.NavigateUri = uri;
                    ParseInline(s, i + 1, rb, link.Inlines, objectFactory);
                    if (link.Inlines.Count == 0) link.Inlines.Add(new Run(url));
                    target.Add(link);
                    i = rp + 1;
                    continue;
                }
            }
            if (string.CompareOrdinal(s, i, ObjectPrefix, 0, ObjectPrefix.Length) == 0
                && i + ObjectPrefix.Length <= to)
            {
                int close = s.IndexOf(ObjectSuffix, i + ObjectPrefix.Length,
                    StringComparison.Ordinal);
                if (close > 0 && close < to)
                {
                    NoteObjectData? data = ParseObject(s.Substring(
                        i + ObjectPrefix.Length, close - i - ObjectPrefix.Length));
                    if (data != null)
                    {
                        Flush();
                        target.Add(objectFactory(data));
                        i = close + ObjectSuffix.Length;
                        continue;
                    }
                }
            }
            buffer.Append(s[i]);
            i++;
        }
        Flush();
    }

    // ---------------------------------------------------------------- vzhled odstavců

    public static void ApplyParagraphPaper(Paragraph p, int headingLevel, NoteStyle style)
    {
        int level = headingLevel >= 1 && headingLevel <= 4 ? headingLevel : 0;
        p.Tag = level > 0 ? level : null;
        p.FontFamily = new FontFamily("Segoe UI");
        p.FontSize = level > 0 ? style.HeadingPx(level) : style.FontPx;
        p.FontWeight = level > 0 ? FontWeights.Bold : FontWeights.Normal;
        p.Margin = level > 0
            ? new Thickness(0, style.HeadingSpace, 0, style.BlockSpace)
            : new Thickness(0, 0, 0, style.BlockSpace);
        p.TextAlignment = TextAlignment.Left;
    }

    public static int HeadingLevel(Paragraph? p)
    {
        if (p?.Tag is int level && level >= 1 && level <= 4) return level;
        return 0;
    }

    public static string ParagraphPlainText(Paragraph p)
    {
        var sb = new StringBuilder();
        AppendPlain(p.Inlines, sb);
        return sb.ToString();
    }

    private static void AppendPlain(InlineCollection inlines, StringBuilder sb)
    {
        foreach (Inline inline in inlines)
        {
            switch (inline)
            {
                case Run run:
                    sb.Append(run.Text);
                    break;
                case InlineUIContainer _:
                    sb.Append('\uFFFC');
                    break;
                case LineBreak _:
                    sb.Append('\n');
                    break;
                case Span span:
                    AppendPlain(span.Inlines, sb);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- úkoly

    public static bool IsTaskStart(string text, int i)
    {
        if (text == null || i < 0 || i + 1 >= text.Length) return false;
        if (i > 0 && text[i - 1] != '\n') return false;
        return (text[i] == TaskOpen || text[i] == TaskDone) && text[i + 1] == ' ';
    }

    /// <summary>Dorovná vzhled úkolu (přeškrtnutí splněné položky) podle textu.</summary>
    public static void RefreshTaskVisual(Paragraph p)
    {
        ClearTaskVisual(p.Inlines);
        string text = ParagraphPlainText(p);
        if (text.Length >= 2 && text[1] == ' ' && text[0] == TaskDone)
        {
            int skip = 2;
            ApplyDoneToInlines(p.Inlines, ref skip);
        }
    }

    private static void ClearTaskVisual(InlineCollection inlines)
    {
        foreach (Inline inline in inlines)
        {
            if (inline is Run run && Equals(run.Tag, TaskDoneTag))
            {
                run.Tag = null;
                run.ClearValue(TextElement.ForegroundProperty);
                run.ClearValue(Inline.TextDecorationsProperty);
            }
            else if (inline is Span span)
            {
                ClearTaskVisual(span.Inlines);
            }
        }
    }

    private static void ApplyDoneToInlines(InlineCollection inlines, ref int skip)
    {
        var snapshot = inlines.ToList();
        foreach (Inline inline in snapshot)
        {
            if (skip < 0) skip = 0;
            if (inline is Run run)
            {
                string t = run.Text ?? "";
                if (skip >= t.Length)
                {
                    skip -= t.Length;
                    continue;
                }
                if (skip > 0)
                {
                    string markerPart = t.Substring(0, skip);
                    string rest = t.Substring(skip);
                    run.Text = markerPart;
                    var restRun = new Run(rest);
                    CopyRunLocalFormatting(run, restRun);
                    inlines.InsertAfter(run, restRun);
                    ApplyDoneRun(restRun);
                    skip = 0;
                }
                else
                {
                    ApplyDoneRun(run);
                }
            }
            else if (inline is InlineUIContainer)
            {
                if (skip > 0) skip -= 1;
            }
            else if (inline is LineBreak)
            {
                if (skip > 0) skip -= 1;
            }
            else if (inline is Span span)
            {
                ApplyDoneToInlines(span.Inlines, ref skip);
            }
        }
    }

    private static void CopyRunLocalFormatting(Run from, Run to)
    {
        if (from.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue)
            to.SetValue(TextElement.FontWeightProperty, from.FontWeight);
        if (from.ReadLocalValue(TextElement.FontStyleProperty) != DependencyProperty.UnsetValue)
            to.SetValue(TextElement.FontStyleProperty, from.FontStyle);
        if (from.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue)
            to.SetValue(TextElement.FontFamilyProperty, from.FontFamily);
        if (from.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue)
            to.SetValue(TextElement.FontSizeProperty, from.FontSize);
        if (from.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue)
            to.SetValue(TextElement.ForegroundProperty, from.Foreground);
        if (from.ReadLocalValue(Inline.TextDecorationsProperty) != DependencyProperty.UnsetValue)
            to.SetValue(Inline.TextDecorationsProperty, from.TextDecorations);
    }

    private static void ApplyDoneRun(Run run)
    {
        run.Tag = TaskDoneTag;
        run.Foreground = NoteUi.Text2;
        run.TextDecorations = TextDecorations.Strikethrough;
    }

    public static bool ToggleTask(Paragraph p)
    {
        Run? first = FindFirstRun(p.Inlines);
        if (first == null || string.IsNullOrEmpty(first.Text)) return false;
        char c = first.Text[0];
        if (c != TaskOpen && c != TaskDone) return false;
        char repl = c == TaskDone ? TaskOpen : TaskDone;
        first.Text = repl + first.Text.Substring(1);
        RefreshTaskVisual(p);
        return true;
    }

    private static Run? FindFirstRun(InlineCollection inlines)
    {
        foreach (Inline inline in inlines)
        {
            if (inline is Run run && !string.IsNullOrEmpty(run.Text)) return run;
            if (inline is Span span)
            {
                Run? inner = FindFirstRun(span.Inlines);
                if (inner != null) return inner;
            }
        }
        return null;
    }

    public static int ListType(string line)
    {
        if (line.Length >= 2 && line[1] == ' ')
        {
            char c = line[0];
            if (c == '•') return 1;
            if (c == TaskOpen || c == TaskDone) return 3;
        }
        return NumberPrefixRegex.IsMatch(line) ? 2 : 0;
    }

    public static int PrefixLength(string line)
    {
        int type = ListType(line);
        if (type == 1 || type == 3) return 2;
        if (type == 2)
        {
            Match m = NumberPrefixRegex.Match(line);
            if (m.Success) return m.Length;
        }
        return 0;
    }

    public static int NextNumber(string line)
    {
        Match m = NumberPrefixRegex.Match(line);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int n)) return n + 1;
        return 1;
    }

    // ---------------------------------------------------------------- serializace

    private sealed class Piece
    {
        public string Text = "";
        public bool Bold;
        public bool Italic;
        public bool Strike;
        public string? Url;
        public NoteObjectData? Object;
        public bool IsObject => Object != null;

        public bool SameStyle(Piece other) =>
            Bold == other.Bold && Italic == other.Italic && Strike == other.Strike
            && Url == other.Url && IsObject == other.IsObject && !IsObject;
    }

    /// <summary>Převede FlowDocument zpět na značkovaný text shodný s Androidem.</summary>
    public static string Serialize(FlowDocument? doc)
    {
        if (doc == null) return "";
        var lines = new List<string>();
        SerializeBlocks(doc.Blocks, lines);
        return string.Join("\n", lines);
    }

    private static void SerializeBlocks(BlockCollection blocks, List<string> lines)
    {
        foreach (Block block in blocks)
        {
            if (block is Paragraph p)
            {
                lines.Add(SerializeParagraph(p));
            }
            else if (block is Section section)
            {
                SerializeBlocks(section.Blocks, lines);
            }
            else if (block is List list)
            {
                foreach (ListItem item in list.ListItems)
                    SerializeBlocks(item.Blocks, lines);
            }
            else if (block is BlockUIContainer buc && buc.Child is FrameworkElement fe
                     && fe.Tag is NoteObjectData data)
            {
                lines.Add(data.Token());
            }
        }
    }

    private static string SerializeParagraph(Paragraph p)
    {
        var pieces = new List<Piece>();
        FlattenInlines(p.Inlines, false, false, false, null, pieces);
        MergePieces(pieces);

        var plain = new StringBuilder();
        foreach (Piece piece in pieces)
            plain.Append(piece.IsObject ? '\uFFFC' : piece.Text);
        string plainText = plain.ToString();

        var sb = new StringBuilder();
        int level = HeadingLevel(p);
        if (level > 0)
        {
            sb.Append('#', level).Append(' ');
        }

        int skip = 0;
        if (IsTaskStart(plainText, 0))
        {
            sb.Append(plainText[0] == TaskDone ? "[x] " : "[ ] ");
            skip = 2;
        }

        // Emit pieces with optional leading skip (task marker).
        foreach (Piece piece in pieces)
        {
            if (piece.IsObject)
            {
                if (skip > 0)
                {
                    skip--;
                    continue;
                }
                sb.Append(piece.Object!.Token());
                continue;
            }

            string text = piece.Text;
            if (skip > 0)
            {
                if (skip >= text.Length)
                {
                    skip -= text.Length;
                    continue;
                }
                text = text.Substring(skip);
                skip = 0;
            }
            if (text.Length == 0) continue;

            if (!string.IsNullOrEmpty(piece.Url))
            {
                string inner = WrapStyle(text, piece.Bold, piece.Italic, piece.Strike);
                sb.Append('[').Append(inner).Append("](").Append(piece.Url).Append(')');
            }
            else
            {
                sb.Append(WrapStyle(text, piece.Bold, piece.Italic, piece.Strike));
            }
        }
        return sb.ToString();
    }

    private static string WrapStyle(string text, bool bold, bool italic, bool strike)
    {
        if (text.Length == 0) return "";
        var open = new StringBuilder();
        var close = new StringBuilder();
        if (strike) { open.Append("~~"); }
        if (bold) { open.Append("**"); }
        if (italic) { open.Append('_'); }
        if (italic) { close.Append('_'); }
        if (bold) { close.Append("**"); }
        if (strike) { close.Append("~~"); }
        return open + text + close;
    }

    private static void MergePieces(List<Piece> pieces)
    {
        for (int i = pieces.Count - 1; i > 0; i--)
        {
            Piece cur = pieces[i];
            Piece prev = pieces[i - 1];
            if (!cur.IsObject && !prev.IsObject && prev.SameStyle(cur))
            {
                prev.Text += cur.Text;
                pieces.RemoveAt(i);
            }
        }
    }

    private static void FlattenInlines(InlineCollection inlines, bool bold, bool italic,
        bool strike, string? url, List<Piece> pieces)
    {
        foreach (Inline inline in inlines)
        {
            bool b = bold || IsLocalBold(inline);
            bool it = italic || IsLocalItalic(inline);
            bool st = strike || IsLocalStrike(inline);
            if (inline is Bold) b = true;
            if (inline is Italic) it = true;

            if (inline is Run run)
            {
                if (Equals(run.Tag, TaskDoneTag))
                {
                    st = strike;
                    b = bold || IsLocalBold(run);
                    it = italic || IsLocalItalic(run);
                }
                if (!string.IsNullOrEmpty(run.Text))
                {
                    pieces.Add(new Piece
                    {
                        Text = run.Text,
                        Bold = b,
                        Italic = it,
                        Strike = st,
                        Url = GetHyperlink(inline) ?? url
                    });
                }
            }
            else if (inline is InlineUIContainer container)
            {
                if (container.Tag is NoteObjectData data)
                {
                    pieces.Add(new Piece { Object = data });
                }
            }
            else if (inline is LineBreak)
            {
                pieces.Add(new Piece
                {
                    Text = "\n",
                    Bold = b,
                    Italic = it,
                    Strike = st,
                    Url = url
                });
            }
            else if (inline is Hyperlink link)
            {
                string? linkUrl = link.Tag as string ?? link.NavigateUri?.OriginalString;
                FlattenInlines(link.Inlines, b, it, st, linkUrl ?? url, pieces);
            }
            else if (inline is Span span)
            {
                FlattenInlines(span.Inlines, b, it, st, GetHyperlink(inline) ?? url, pieces);
            }
        }
    }

    private static string? GetHyperlink(Inline inline)
    {
        if (inline is Hyperlink link)
            return link.Tag as string ?? link.NavigateUri?.OriginalString;
        return null;
    }

    private static bool IsLocalBold(Inline inline)
    {
        object v = inline.ReadLocalValue(TextElement.FontWeightProperty);
        return v != DependencyProperty.UnsetValue && v is FontWeight w
            && w == FontWeights.Bold;
    }

    private static bool IsLocalItalic(Inline inline)
    {
        object v = inline.ReadLocalValue(TextElement.FontStyleProperty);
        return v != DependencyProperty.UnsetValue && v is FontStyle s
            && s == FontStyles.Italic;
    }

    private static bool IsLocalStrike(Inline inline)
    {
        object v = inline.ReadLocalValue(Inline.TextDecorationsProperty);
        if (v == DependencyProperty.UnsetValue || v is not TextDecorationCollection tdc)
            return false;
        foreach (TextDecoration d in tdc)
        {
            if (d.Location == TextDecorationLocation.Strikethrough) return true;
        }
        return false;
    }
}
