using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views;

public sealed class OnboardingWindow : Window
{
    public string PersonName { get; private set; } = "";

    public OnboardingWindow()
    {
        Title = "Notes OtuTom";
        Width = 440;
        Height = 640;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiHelpers.Hex("#1A2836");

        var box = new StackPanel
        {
            Margin = new Thickness(28, 36, 28, 24),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var logo = new Border
        {
            Width = 96,
            Height = 96,
            CornerRadius = new CornerRadius(48),
            Background = UiHelpers.Brush("AccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = "V",
                FontSize = 48,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        box.Children.Add(logo);

        var title = new TextBlock
        {
            Text = "Notes OtuTom",
            FontSize = 34,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0)
        };
        box.Children.Add(title);

        box.Children.Add(new TextBlock
        {
            Text = Lang.T("Lokální messenger bez serveru"),
            FontSize = 15,
            Foreground = UiHelpers.Hex("#B8C4CF"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 18)
        });

        box.Children.Add(new TextBlock
        {
            Text = Lang.T("Šifrovaný messenger pro LAN, Tailscale a Bluetooth."),
            FontSize = 18,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center
        });
        box.Children.Add(new TextBlock
        {
            Text = Lang.T("Bez internetových serverů, bez Toru, bez cloudu. Zprávy jdou přímo mezi zařízeními."),
            FontSize = 14,
            Foreground = UiHelpers.Hex("#B8C4CF"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 24)
        });

        box.Children.Add(new TextBlock
        {
            Text = Lang.T("Vaše jméno"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Hex("#B8C4CF"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var nameBox = new TextBox
        {
            Text = IdentityStore.DefaultName(),
            Style = (Style)Application.Current.FindResource("InputBox"),
            Tag = Lang.T("Jak vás uvidí ostatní")
        };
        box.Children.Add(nameBox);

        var error = new TextBlock
        {
            Foreground = UiHelpers.Hex("#EF6B6B"),
            FontSize = 14,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        box.Children.Add(error);

        var create = UiHelpers.Button(Lang.T("Vytvořit identitu"), "PrimaryButton");
        create.Margin = new Thickness(0, 14, 0, 0);
        create.Click += (_, _) =>
        {
            string n = nameBox.Text.Trim();
            if (n.Length == 0)
            {
                error.Text = Lang.T("Zadejte prosím jméno.");
                error.Visibility = Visibility.Visible;
                return;
            }
            PersonName = n;
            DialogResult = true;
        };
        box.Children.Add(create);

        box.Children.Add(new TextBlock
        {
            Text = Lang.T("Identita a zprávy zůstávají pouze v tomto zařízení. Při odinstalaci je nelze obnovit."),
            FontSize = 12,
            Foreground = UiHelpers.Hex("#8FA3B5"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0)
        });

        Content = new ScrollViewer { Content = box, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
