using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>Společné potvrzení sady na obrazovce (ui/RosterCard.java): co je potřeba udělat tady, na koho se čeká a cizí sady.</summary>
internal static class RosterCard
{
    public static string WaitingText => Lang.T("čeká na potvrzení sady");

    public static string Text(Engine.MemberStep step) => step switch
    {
        Engine.MemberStep.Confirmed => Lang.T("potvrzeno"),
        Engine.MemberStep.Declined => Lang.T("odmítnuto"),
        Engine.MemberStep.NeedsUpdate => Lang.T("potřebuje novou verzi aplikace"),
        _ => Lang.T("čeká na potvrzení")
    };

    private static string Names(Engine.RosterInfo r, Func<Engine.RosterMember, bool> which) => string.Join(", ", r.Members.Where(which).Select(Name));

    private static string Name(Engine.RosterMember m) => m.Name.Length > 0 ? m.Name : NetInfo.ShortId(m.Id);

    /// <summary>Sada teprve vzniká: všechna zařízení jsou nová, vypíšou se jen jednou.</summary>
    private static bool Fresh(Engine.RosterInfo r) => r.Members.All(m => m.Added);

    /// <summary>Stav sady slovy.</summary>
    public static string Text(Engine.RosterInfo r)
    {
        if (r.Step == Engine.SetStep.Valid) return Lang.T("Platí, potvrdili všichni ({0})", r.Members.Count);
        if (r.Step == Engine.SetStep.Lost) return Lang.T("Vaši změnu nahradila jiná, provedená ve stejnou chvíli.");
        var lines = new List<string>();
        string added = Names(r, m => m.Added), no = Names(r, m => m.Step == Engine.MemberStep.Declined),
            wait = Names(r, m => m.Step == Engine.MemberStep.Waiting), old = Names(r, m => m.Step == Engine.MemberStep.NeedsUpdate);
        if (Fresh(r)) lines.Add(Lang.T("V sadě budou: {0}", added));
        else if (added.Length > 0) lines.Add(Lang.T("Přibude: {0}", added));
        if (no.Length > 0) lines.Add(Lang.T("Odmítl: {0}", no));
        if (r.Step == Engine.SetStep.NeedsMe) lines.Add(Lang.T("Čeká na potvrzení tady."));
        else if (r.Step == Engine.SetStep.Waiting && wait.Length > 0) lines.Add(Lang.T("Čeká na: {0}", wait));
        if (old.Length > 0) lines.Add(Lang.T("Novou verzi aplikace potřebuje: {0}", old));
        return string.Join("\n", lines);
    }

    private static TextBlock Line(string text, double size, bool bold, string brush) => new Emoji.Wpf.TextBlock
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = UiHelpers.Brush(brush), TextWrapping = TextWrapping.Wrap
    };

    /// <summary>Karta v Zařízeních: potvrdit tady, na koho se čeká, nebo co s odmítnutým návrhem.</summary>
    public static Border Step(Engine engine, Engine.RosterInfo r, Action? done)
    {
        var col = new StackPanel();
        col.Children.Add(Line(Lang.T("Sada {0}", r.Name), 17, true, "TextBrush"));
        col.Children.Add(Line(Text(r), 16, false, "TextBrush"));
        if (r.Step == Engine.SetStep.NeedsMe && !Fresh(r)) col.Children.Add(Line(Lang.T("V sadě budou: {0}", Names(r, _ => true)), 14, false, "Text2Brush"));
        if (r.Step == Engine.SetStep.NeedsMe && r.Shares.Count > 0) col.Children.Add(Line(Lang.T("Mají: {0}", string.Join(", ", r.Shares)), 14, false, "Text2Brush"));
        if (done != null && Buttons(engine, r, done) is { } buttons) col.Children.Add(buttons);
        return new Border
        {
            Background = UiHelpers.Brush(r.Step == Engine.SetStep.Waiting ? "CardBrush" : "GreenLightBrush"), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 0, 12), Child = col
        };
    }

    private static WrapPanel? Buttons(Engine engine, Engine.RosterInfo r, Action done)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        void Add(string label, string style, Action run)
        {
            Button b = UiHelpers.Button(label, style, (_, _) => { run(); done(); });
            b.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(b);
        }
        if (r.Step == Engine.SetStep.NeedsMe)
        {
            Add(Lang.T("Potvrdit"), "PrimaryButton", () => engine.AnswerSet(r.Set, true));
            Add(Lang.T("Odmítnout"), "DangerTextButton", () => engine.AnswerSet(r.Set, false));
        }
        else if (r.Own && r.Step is Engine.SetStep.Declined or Engine.SetStep.Lost)
        {
            Add(Lang.T("Poslat znovu"), "PrimaryButton", () => engine.ProposeSetAgain(r.Set));
            Add(Lang.T("Zahodit"), "TextButton", () => engine.DropProposal(r.Set));
        }
        return row.Children.Count == 0 ? null : row;
    }

    /// <summary>Stav nahoře v detailu sady; u zařízení níž je vidět, kdo ještě nepotvrdil. done null = jen text (jsou tu neuložené změny).</summary>
    public static UIElement State(Engine engine, Engine.RosterInfo r, Action? done)
    {
        if (r.Step != Engine.SetStep.Valid)
        {
            Border card = Step(engine, r, done);
            card.Margin = new Thickness(0, 12, 0, 0);
            return card;
        }
        TextBlock t = Line(Text(r), 16, false, "AccentDarkBrush");
        t.Margin = new Thickness(0, 10, 0, 0);
        return t;
    }

    /// <summary>Sada, kterou spravuje někdo jiný: vidím ji a můžu ji opustit.</summary>
    public static Border Foreign(Window owner, Engine engine, Engine.RosterInfo r, Action done)
    {
        var col = new StackPanel();
        col.Children.Add(Line(r.Name, 17, true, "TextBrush"));
        col.Children.Add(Line(Names(r, _ => true), 14, false, "Text2Brush"));
        if (r.Shares.Count > 0) col.Children.Add(Line(Lang.T("Mají: {0}", string.Join(", ", r.Shares)), 16, false, "TextBrush"));
        col.Children.Add(Line(Lang.T("Sadu spravuje jiné zařízení."), 14, false, "Text2Brush"));
        Button leave = UiHelpers.Button(Lang.T("Opustit sadu"), "DangerTextButton", (_, _) =>
        {
            if (!Dialogs.Confirm(owner, Lang.T("Opustit sadu"), Lang.T("Opustit sadu „{0}“? Co už toto zařízení ze sady dostalo, mu zůstane.", r.Name), Lang.T("Opustit"))) return;
            engine.LeaveSet(r.Set);
            done();
        });
        leave.HorizontalAlignment = HorizontalAlignment.Left;
        col.Children.Add(leave);
        return UiHelpers.Card(col);
    }

    /// <summary>Vyřazení z Moje zařízení platí i na ostatních mých zařízeních.</summary>
    public static bool ConfirmUnmark(Window? owner, string names) => Dialogs.Confirm(owner, Lang.T("Vyřadit z Moje zařízení?"),
        Lang.T("{0}: platí to hned i na ostatních vašich zařízeních. Vrátit půjde jen novým označením na obou stranách.", names), Lang.T("Vyřadit"));
}
