using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace NotesOtuTom.App.Views.Other;

/// <summary>
/// Vyhledávání v Nastavení (obdoba ui/SettingsFilter.java): filtruje karty a jejich řádky
/// podle textu bez ohledu na diakritiku a velikost písmen. Obsah je sled nadpisů sekcí
/// (TextBlock) a karet (Border se StackPanelem); shoda v nadpisu ukáže celou kartu.
/// </summary>
public sealed class SettingsFilter
{
    private readonly Panel _box;
    private readonly Dictionary<UIElement, Visibility> _original = new();

    public SettingsFilter(Panel box) => _box = box;

    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        var b = new StringBuilder(s.Length);
        foreach (char ch in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                b.Append(ch);
        }
        return b.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    public static bool Matches(string folded, string foldedQuery) =>
        foldedQuery.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries)
            .All(w => folded.Contains(w));

    /// <summary>Použije filtr; vrátí, zda je vidět aspoň jedna karta.</summary>
    public bool Apply(string? query)
    {
        string q = Fold(query).Trim();
        var children = _box.Children.Cast<UIElement>().ToList();
        if (q.Length == 0)
        {
            foreach (var e in _original)
                e.Key.Visibility = e.Value;
            return true;
        }
        bool anyAll = false;
        TextBlock? section = null;
        bool sectionHit = false;
        var group = new List<UIElement>();
        for (int i = 0; i <= children.Count; i++)
        {
            UIElement? v = i < children.Count ? children[i] : null;
            if (v == null || v is TextBlock)
            {
                anyAll |= Finish(section, sectionHit, group, q);
                group.Clear();
                section = v as TextBlock;
                sectionHit = section != null && Matches(Fold(section.Text), q);
            }
            else
            {
                group.Add(v);
            }
        }
        return anyAll;
    }

    private bool Finish(TextBlock? section, bool sectionHit, List<UIElement> group, string q)
    {
        bool any = false;
        foreach (UIElement card in group)
        {
            bool visible;
            if (sectionHit)
            {
                RestoreDeep(card);
                visible = Orig(card) == Visibility.Visible;
            }
            else if (card is Border { Child: Panel rows })
            {
                visible = Orig(card) == Visibility.Visible && FilterRows(rows, q);
                Set(card, visible);
            }
            else
            {
                visible = Orig(card) == Visibility.Visible && Matches(TextOf(card), q);
                Set(card, visible);
            }
            any |= visible;
        }
        if (section != null)
            Set(section, any);
        return any;
    }

    private bool FilterRows(Panel rows, string q)
    {
        bool any = false;
        foreach (UIElement row in rows.Children)
        {
            if (Orig(row) != Visibility.Visible)
                continue;
            string t = TextOf(row);
            bool hit = t.Length > 0 && Matches(t, q);
            Set(row, hit);
            any |= hit;
        }
        return any;
    }

    private Visibility Orig(UIElement e)
    {
        if (!_original.TryGetValue(e, out Visibility v))
        {
            v = e.Visibility;
            _original[e] = v;
        }
        return v;
    }

    private void Set(UIElement e, bool visible)
    {
        Visibility o = Orig(e);
        e.Visibility = visible && o == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestoreDeep(UIElement e)
    {
        if (_original.TryGetValue(e, out Visibility v))
            e.Visibility = v;
        if (e is Border { Child: Panel p })
        {
            foreach (UIElement c in p.Children)
                RestoreDeep(c);
        }
    }

    /// <summary>Všechny texty prvku (popisky, tlačítka, přepínače).</summary>
    public static string TextOf(object o)
    {
        var b = new StringBuilder();
        Collect(o, b, 0);
        return Fold(b.ToString());
    }

    private static void Collect(object o, StringBuilder b, int depth)
    {
        if (depth > 12)
            return;
        switch (o)
        {
            case string s:
                b.Append(' ').Append(s);
                return;
            case TextBlock tb:
                b.Append(' ').Append(tb.Text);
                return;
            case TextBox:
                return;
            case DependencyObject d:
                if (d is FrameworkElement fe && fe.ToolTip is string tip)
                    b.Append(' ').Append(tip);
                foreach (object c in LogicalTreeHelper.GetChildren(d))
                    Collect(c, b, depth + 1);
                return;
        }
    }
}
