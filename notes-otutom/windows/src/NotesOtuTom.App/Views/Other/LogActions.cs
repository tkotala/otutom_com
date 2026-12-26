using System.Diagnostics;
using NotesOtuTom.Core.Engine;
using WinForms = System.Windows.Forms;

namespace NotesOtuTom.App.Views.Other;

/// <summary>Akce s logy společné pro Nastavení a nabídku v liště.</summary>
internal static class LogActions
{
    /// <summary>Výběr hlavní složky; podsložku Notes OtuTom přidá aplikace. Vrací, jestli se změnila.</summary>
    public static bool ChooseFolder()
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Hlavní složka logů (složku Notes OtuTom si aplikace přidá sama)",
            SelectedPath = LogStore.Root,
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return false;
        try
        {
            LogStore.SetRoot(dlg.SelectedPath);
            return true;
        }
        catch (Exception e)
        {
            Bus.Toast("Složku nejde použít: " + e.Message);
            return false;
        }
    }

    /// <summary>Zapíše log hned a označí ho v Průzkumníku.</summary>
    public static void Send()
    {
        try
        {
            if (LogStore.Send() is not { } file) { Bus.Toast("Zatím není co poslat."); return; }
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Bus.Toast("S logy se něco nepovedlo: " + e.Message);
        }
    }
}
