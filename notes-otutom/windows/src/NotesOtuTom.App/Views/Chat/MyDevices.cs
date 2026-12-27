using System.Windows;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>
/// Dotaz, která přidaná zařízení jsou moje (Android ui/MyDevices.java): štítky se synchronizují jen mezi nimi. Ptá se po
/// aktualizaci a u každého nově přidaného; bez odpovědi znovu až po dalším spuštění. Změna později v okně Zařízení.
/// </summary>
public static class MyDevices
{
    private const string Text = "Mezi vašimi zařízeními se synchronizují štítky a sady a samo se s nimi sdílí, co vyberete v sadě Moje zařízení. Zařízení jiných lidí to nedostanou. "
        + "Na druhém zařízení je potřeba odpovědět také.";
    private static readonly HashSet<string> Asked = new();

    public static void Ask(Window owner, Engine engine)
    {
        List<Contact> list = engine.Db.UndecidedDevices().Where(c => Asked.Add(c.Id)).ToList();
        if (list.Count == 0) return;
        if (list.Count > 1)
        {
            int all = Dialogs.Choice(owner, "Která zařízení jsou vaše?", Text + "\n\n" + string.Join("\n", list.Select(c => "• " + c.Name)),
                "Všechna jsou moje", "Projít po jednom", danger: false);
            if (all < 0) return;
            if (all == 1)
            {
                foreach (Contact c in list) engine.SetMyDevice(c.Id, true);
                return;
            }
        }
        foreach (Contact c in list)
        {
            int mine = Dialogs.Choice(owner, $"Je „{c.Name}“ vaše zařízení?", Text, "Ano", "Ne", danger: false);
            if (mine < 0) return;
            engine.SetMyDevice(c.Id, mine == 1);
        }
    }
}
