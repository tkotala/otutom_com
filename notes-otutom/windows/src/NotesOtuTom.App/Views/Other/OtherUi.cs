using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NotesOtuTom.App.Views.Other;

/// <summary>Společné prvky pro obrazovky Fronta, Nastavení, Hledání a Štítky.</summary>
internal static class OtherUi
{
    public static TextBlock Section(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("AccentDarkBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 14, 0, 6)
        };
    }

    public static Border Card(UIElement child, Thickness? margin = null, Thickness? padding = null)
    {
        return new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = padding ?? new Thickness(16, 6, 16, 6),
            Margin = margin ?? new Thickness(0, 0, 0, 12),
            Child = child
        };
    }

    public static Border Divider()
    {
        return new Border
        {
            Height = 1,
            Background = UiHelpers.Brush("DividerBrush"),
            Margin = new Thickness(0, 2, 0, 2)
        };
    }

    public static Border ActionRow(string title, string? value, Action? click = null,
        bool chevron = true)
    {
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(value))
        {
            col.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(col, 0);
        grid.Children.Add(col);

        if (chevron)
        {
            var arrow = new TextBlock
            {
                Text = "›",
                FontSize = 20,
                Foreground = UiHelpers.Brush("Text2Brush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                TextWrapping = TextWrapping.NoWrap
            };
            Grid.SetColumn(arrow, 1);
            grid.Children.Add(arrow);
        }

        var row = new Border
        {
            Padding = new Thickness(0, 10, 0, 10),
            Background = Brushes.Transparent,
            Child = grid
        };
        if (click is not null)
        {
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                click();
                e.Handled = true;
            };
        }
        return row;
    }

    public static Border ToggleRow(string title, string? description, bool isChecked,
        Action<bool> changed)
    {
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            col.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        var check = new CheckBox
        {
            IsChecked = isChecked,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            MinWidth = 22
        };
        check.Checked += (_, _) => changed(true);
        check.Unchecked += (_, _) => changed(false);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(col, 0);
        Grid.SetColumn(check, 1);
        grid.Children.Add(col);
        grid.Children.Add(check);

        var row = new Border
        {
            Padding = new Thickness(0, 9, 0, 9),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = grid
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (IsInsideCheckBox(e.OriginalSource as DependencyObject, row)) return;
            check.IsChecked = !(check.IsChecked == true);
            e.Handled = true;
        };
        return row;
    }

    private static bool IsInsideCheckBox(DependencyObject? source, DependencyObject stop)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, stop))
        {
            if (current is CheckBox)
                return true;
            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    public static Border SelectableCard(UIElement child, Action click,
        Thickness? padding = null, Thickness? margin = null)
    {
        var border = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = padding ?? new Thickness(14, 10, 14, 10),
            Margin = margin ?? new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            Child = child
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            click();
            e.Handled = true;
        };
        return border;
    }

    public static Border EmptyState(string icon, string title, string hint)
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(32, 24, 32, 24)
        };
        if (!string.IsNullOrEmpty(icon))
        {
            panel.Children.Add(new TextBlock
            {
                Text = icon,
                FontSize = 48,
                Foreground = UiHelpers.Brush("Text2Brush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            });
        }
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(hint))
        {
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 13,
                Foreground = UiHelpers.Brush("Text2Brush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }
        return new Border { Child = panel };
    }
}
