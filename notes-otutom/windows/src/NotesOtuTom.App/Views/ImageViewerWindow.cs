using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotesOtuTom.Core.Engine;
using Microsoft.Win32;

namespace NotesOtuTom.App.Views;

public sealed class ImageViewerWindow : Window
{
    private readonly string _path;
    private readonly string _name;
    private readonly BitmapImage _bitmap;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _zoomLabel;
    private Point _dragStart;
    private bool _dragging;

    public ImageViewerWindow(string path, string? name = null)
    {
        _path = path;
        _name = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name!;
        Title = _name;
        Width = 900;
        Height = 680;
        MinWidth = 420;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.Black;

        _bitmap = new BitmapImage();
        _bitmap.BeginInit();
        _bitmap.CacheOption = BitmapCacheOption.OnLoad;
        _bitmap.UriSource = new Uri(Path.GetFullPath(path));
        _bitmap.EndInit();
        _bitmap.Freeze();

        var root = new DockPanel { Background = Brushes.Black };

        var bar = new Border
        {
            Background = UiHelpers.Hex("#1E2832"),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock
        {
            Text = _name,
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 360,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        _zoomLabel = new TextBlock
        {
            Foreground = UiHelpers.Hex("#B8C4CF"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        left.Children.Add(_zoomLabel);
        Grid.SetColumn(left, 0);
        barGrid.Children.Add(left);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var minus = SmallButton("−", () => ZoomBy(1 / 1.25));
        UiHelpers.A11y(minus, Lang.T("Zmenšit"));
        var plus = SmallButton("+", () => ZoomBy(1.25));
        UiHelpers.A11y(plus, Lang.T("Zvětšit"));
        var fit = SmallButton(Lang.T("Přizpůsobit"), FitToWindow);
        var save = SmallButton(Lang.T("Uložit jako…"), SaveAs);
        var copy = SmallButton(Lang.T("Kopírovat"), CopyImage);
        var close = SmallButton(Lang.T("Zavřít"), Close);
        buttons.Children.Add(minus);
        buttons.Children.Add(plus);
        buttons.Children.Add(fit);
        buttons.Children.Add(save);
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        Grid.SetColumn(buttons, 1);
        barGrid.Children.Add(buttons);
        bar.Child = barGrid;
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        var image = new Image
        {
            Source = _bitmap,
            Stretch = Stretch.None,
            LayoutTransform = _scale,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.SizeAll
        };
        _scroll = new ScrollViewer
        {
            Content = image,
            Background = Brushes.Black,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(16)
        };
        _scroll.PreviewMouseWheel += OnWheel;
        _scroll.PreviewMouseLeftButtonDown += OnDragStart;
        _scroll.PreviewMouseMove += OnDragMove;
        _scroll.PreviewMouseLeftButtonUp += OnDragEnd;
        image.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                FitToWindow();
                e.Handled = true;
            }
        };
        root.Children.Add(_scroll);
        Content = root;
        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(FitToWindow),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static Button SmallButton(string text, Action click)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource("BaseButton"),
            Background = UiHelpers.Hex("#33414F"),
            Foreground = Brushes.White,
            FontSize = 14,
            Padding = new Thickness(12, 6, 12, 6),
            MinHeight = 34,
            Margin = new Thickness(6, 0, 0, 0)
        };
        b.Click += (_, _) => click();
        return b;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomBy(e.Delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;
    }

    private void ZoomBy(double factor)
    {
        double target = Math.Max(0.08, Math.Min(12.0, _scale.ScaleX * factor));
        _scale.ScaleX = target;
        _scale.ScaleY = target;
        UpdateZoomLabel();
    }

    private void FitToWindow()
    {
        if (!IsLoaded) return;
        double vw = Math.Max(100, _scroll.ViewportWidth - 32);
        double vh = Math.Max(100, _scroll.ViewportHeight - 32);
        double s = 1.0;
        if (_bitmap.PixelWidth > 0 && _bitmap.PixelHeight > 0)
            s = Math.Min(vw / _bitmap.PixelWidth, vh / _bitmap.PixelHeight);
        s = Math.Max(0.08, Math.Min(4.0, s));
        _scale.ScaleX = s;
        _scale.ScaleY = s;
        UpdateZoomLabel();
    }

    private void UpdateZoomLabel()
    {
        _zoomLabel.Text = Math.Round(_scale.ScaleX * 100) + " %";
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _dragStart = e.GetPosition(_scroll);
        _scroll.CaptureMouse();
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        Point p = e.GetPosition(_scroll);
        double dx = p.X - _dragStart.X;
        double dy = p.Y - _dragStart.Y;
        _scroll.ScrollToHorizontalOffset(Math.Max(0, _scroll.HorizontalOffset - dx));
        _scroll.ScrollToVerticalOffset(Math.Max(0, _scroll.VerticalOffset - dy));
        _dragStart = p;
    }

    private void OnDragEnd(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        _scroll.ReleaseMouseCapture();
    }

    private void SaveAs()
    {
        var dlg = new SaveFileDialog
        {
            Title = Lang.T("Uložit jako…"),
            FileName = _name,
            Filter = Lang.T("Všechny soubory|*.*")
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.Copy(_path, dlg.FileName, overwrite: true);
            App.Current.ShowToast(Lang.T("Uloženo"));
        }
        catch (Exception ex)
        {
            Dialogs.Info(this, Lang.T("Chyba"), Lang.T("Uložení se nepovedlo.\n{0}", ex.Message));
        }
    }

    private void CopyImage()
    {
        try
        {
            Clipboard.SetImage(_bitmap);
            App.Current.ShowToast(Lang.T("Zkopírováno do schránky"));
        }
        catch (Exception ex)
        {
            try
            {
                Clipboard.SetText(_path);
                App.Current.ShowToast(Lang.T("Zkopírováno do schránky"));
            }
            catch
            {
                Dialogs.Info(this, Lang.T("Chyba"), ex.Message);
            }
        }
    }
}
