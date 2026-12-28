using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NotesOtuTom.App.Views;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Net;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Jednoduché české dialogy pro poznámky (obdoba Dialogs.java).</summary>
internal static class NoteDialogs
{
    public static string? Prompt(Window? owner, string title, string hint, string initial)
    {
        string? result = null;
        var win = CreateWindow(owner, title, 420, true);
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        var input = new TextBox
        {
            Text = initial ?? "",
            Style = (Style)Application.Current.FindResource("InputBox"),
            Margin = new Thickness(0, 0, 0, 4),
            Tag = hint
        };
        root.Children.Add(NoteUi.Label(hint, 13, false, NoteUi.Text2));
        root.Children.Add(input);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.Close());
        cancel.IsCancel = true;
        var ok = UiHelpers.Button("OK", "PrimaryButton", (_, _) =>
        {
            result = input.Text.Trim();
            win.Close();
        });
        ok.IsDefault = true;
        ok.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        win.Content = root;
        win.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        win.ShowDialog();
        return result;
    }

    public static bool Confirm(Window? owner, string title, string message, string positive)
    {
        bool confirmed = false;
        var win = CreateWindow(owner, title, 420, false);
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(NoteUi.Label(message, 15));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.Close());
        cancel.IsCancel = true;
        var ok = UiHelpers.Button(positive, UiHelpers.ActionButtonStyle(positive), (_, _) =>
        {
            confirmed = true;
            win.Close();
        });
        ok.IsDefault = true;
        ok.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();
        return confirmed;
    }

    /// <summary>Výběr jedné položky ze seznamu; vrací index nebo -1.</summary>
    public static int Choose(Window? owner, string title, string[] items, int selected = -1)
    {
        int chosen = -1;
        var win = CreateWindow(owner, title, 440, true);
        var outer = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        var close = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.Close());
        close.IsCancel = true;
        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        bottom.Children.Add(close);
        DockPanel.SetDock(bottom, Dock.Bottom);
        outer.Children.Add(bottom);

        var list = new StackPanel();
        for (int i = 0; i < items.Length; i++)
        {
            int index = i;
            var b = new Button
            {
                Content = items[i],
                FontSize = 15,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 4),
                Background = index == selected ? UiHelpers.Brush("GreenLightBrush") : NoteUi.Card,
                FontWeight = index == selected ? FontWeights.SemiBold : FontWeights.Normal,
                BorderBrush = NoteUi.Divider,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            b.Click += (_, _) =>
            {
                chosen = index;
                win.Close();
            };
            list.Children.Add(b);
        }
        outer.Children.Add(new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 420
        });
        win.Content = outer;
        win.ShowDialog();
        return chosen;
    }

    public static (string Name, List<string> ContactIds)? NewNotebook(Window? owner,
        IReadOnlyList<Contact> contacts)
    {
        (string Name, List<string> ContactIds)? result = null;
        var win = CreateWindow(owner, Lang.T("Vytvořit sešit"), 440, true);
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(NoteUi.Label(Lang.T("Název sešitu"), 13, false, NoteUi.Text2));
        var input = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"),
            Tag = Lang.T("Např. Nápady, Práce, Deník"),
            Margin = new Thickness(0, 0, 0, 4)
        };
        root.Children.Add(input);
        root.Children.Add(NoteUi.Label(Lang.T("Např. Nápady, Práce, Deník"), 12, false, NoteUi.Text2));
        var error = NoteUi.Label(Lang.T("Zadejte název sešitu."), 13, false, NoteUi.Danger);
        error.Visibility = Visibility.Collapsed;
        root.Children.Add(error);

        var checks = new List<(Contact Contact, CheckBox Box)>();
        if (contacts.Count > 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = Lang.T("Pozvat člena"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = NoteUi.Text,
                Margin = new Thickness(0, 14, 0, 6)
            });
            var contactPanel = new StackPanel();
            foreach (Contact c in contacts)
            {
                string name = string.IsNullOrWhiteSpace(c.Name)
                    ? NetInfo.ShortId(c.Id) : c.Name;
                var cb = new CheckBox
                {
                    Content = name,
                    FontSize = 15,
                    Margin = new Thickness(0, 4, 0, 4),
                    Foreground = NoteUi.Text
                };
                checks.Add((c, cb));
                contactPanel.Children.Add(cb);
            }
            root.Children.Add(new ScrollViewer
            {
                Content = contactPanel,
                MaxHeight = 240,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.Close());
        cancel.IsCancel = true;
        var ok = UiHelpers.Button(Lang.T("Vytvořit sešit"), "PrimaryButton", (_, _) =>
        {
            string name = input.Text.Trim();
            if (name.Length == 0)
            {
                error.Visibility = Visibility.Visible;
                input.Focus();
                return;
            }
            var ids = new List<string>();
            foreach (var (contact, box) in checks)
            {
                if (box.IsChecked == true) ids.Add(contact.Id);
            }
            result = (name, ids);
            win.Close();
        });
        ok.IsDefault = true;
        ok.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        win.Content = root;
        win.Loaded += (_, _) => input.Focus();
        win.ShowDialog();
        return result;
    }

    public static Window CreateWindow(Window? owner, string title, double width, bool resizable)
    {
        var win = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 700,
            MinWidth = Math.Min(width, 320),
            WindowStartupLocation = owner != null && owner.IsLoaded
                ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ResizeMode = resizable ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = NoteUi.Card,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI")
        };
        if (owner != null && owner.IsLoaded)
            win.Owner = owner;
        return win;
    }
}
