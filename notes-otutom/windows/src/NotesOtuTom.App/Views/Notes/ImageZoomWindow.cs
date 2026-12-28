using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotesOtuTom.App.Views;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Prohlížeč obrázku z poznámky s přiblížením a posunem.</summary>
internal sealed class ImageZoomWindow : Window
{
    private readonly BitmapImage _bitmap;
    private readonly Image _image = null!;
    private readonly ScrollViewer _scroll = null!;
    private readonly Slider _zoomSlider = null!;
    private readonly TextBlock _percent;
    private double _zoom = 1.0;
    private bool _panning;
    private Point _panStart;
    private Point _panOrigin;

    private ImageZoomWindow(string path, string title)
    {
        Title = string.IsNullOrEmpty(title) ? Lang.T("Obrázek") : title;
        Width = 900;
        Height = 700;
        MinWidth = 420;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x10));
        FontFamily = new FontFamily("Segoe UI");
        ShowInTaskbar = false;

        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _bitmap = new BitmapImage();
            _bitmap.BeginInit();
            _bitmap.CacheOption = BitmapCacheOption.OnLoad;
            _bitmap.StreamSource = fs;
            _bitmap.EndInit();
            _bitmap.Freeze();
        }

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x1A, 0x1A, 0x1A)),
            Padding = new Thickness(10, 4, 10, 4)
        };
        var topRow = new DockPanel { LastChildFill = true };
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(controls, Dock.Right);

        Button SmallButton(string text)
        {
            var b = new Button
            {
                Content = text,
                Width = 34,
                Height = 30,
                Margin = new Thickness(4, 0, 0, 0),
                Background = Brushes.Transparent,
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                BorderThickness = new Thickness(1),
                FontSize = 15,
                Cursor = Cursors.Hand
            };
            return b;
        }

        var minus = SmallButton("−");
        UiHelpers.A11y(minus, Lang.T("Zmenšit"));
        minus.Click += (_, _) => SetZoom(_zoom / 1.25);
        _zoomSlider = new Slider
        {
            Minimum = 10,
            Maximum = 500,
            Value = 100,
            Width = 140,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0)
        };
        _zoomSlider.ValueChanged += OnSlider;
        var plus = SmallButton("+");
        UiHelpers.A11y(plus, Lang.T("Zvětšit"));
        plus.Click += (_, _) => SetZoom(_zoom * 1.25);
        var fit = SmallButton(Lang.T("Přizpůsobit"));
        fit.Width = 92;
        fit.Click += (_, _) => FitToWindow();
        var close = SmallButton(Lang.T("Zavřít"));
        close.Width = 64;
        close.Click += (_, _) => Close();
        _percent = new TextBlock
        {
            Text = "100 %",
            Foreground = Brushes.White,
            Width = 52,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };

        controls.Children.Add(minus);
        controls.Children.Add(_zoomSlider);
        controls.Children.Add(plus);
        controls.Children.Add(fit);
        controls.Children.Add(_percent);
        controls.Children.Add(close);

        var nameText = new TextBlock
        {
            Text = Path.GetFileName(title),
            Foreground = Brushes.White,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0)
        };
        topRow.Children.Add(controls);
        topRow.Children.Add(nameText);
        top.Child = topRow;

        _image = new Image
        {
            Source = _bitmap,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                FitToWindow();
                return;
            }
            if (_image.IsMouseCaptured) return;
            _panning = true;
            _panStart = e.GetPosition(_scroll);
            _panOrigin = new Point(_scroll.HorizontalOffset, _scroll.VerticalOffset);
            _image.CaptureMouse();
            _image.Cursor = Cursors.SizeAll;
            e.Handled = true;
        };
        _image.MouseMove += (_, e) =>
        {
            if (!_panning) return;
            Point p = e.GetPosition(_scroll);
            _scroll.ScrollToHorizontalOffset(_panOrigin.X - (p.X - _panStart.X));
            _scroll.ScrollToVerticalOffset(_panOrigin.Y - (p.Y - _panStart.Y));
        };
        _image.MouseLeftButtonUp += (_, _) =>
        {
            if (!_panning) return;
            _panning = false;
            _image.ReleaseMouseCapture();
            _image.Cursor = Cursors.Hand;
        };
        _scroll = new ScrollViewer
        {
            Content = _image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Black,
            Padding = new Thickness(8)
        };
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                SetZoom(e.Delta > 0 ? _zoom * 1.15 : _zoom / 1.15);
                e.Handled = true;
            }
        };
        Grid.SetRow(top, 0);
        Grid.SetRow(_scroll, 1);
        grid.Children.Add(top);
        grid.Children.Add(_scroll);
        Content = grid;

        Loaded += (_, _) =>
        {
            _zoom = 1.0;
            UpdateImageSize();
            Dispatcher.BeginInvoke(new Action(FitToWindow));
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    public static void Show(Window? owner, string path, string title)
    {
        if (!File.Exists(path))
        {
            Dialogs.Message(owner, Lang.T("Příloha zatím není stažena."), Lang.T("Chyba"));
            return;
        }
        try
        {
            var win = new ImageZoomWindow(path, title);
            if (owner != null && owner.IsLoaded) win.Owner = owner;
            win.ShowDialog();
        }
        catch
        {
            Dialogs.Message(owner, Lang.T("Obrázek nelze otevřít."), Lang.T("Chyba"), true);
        }
    }

    private void FitToWindow()
    {
        double vw = Math.Max(100, _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth - 24
            : _scroll.ActualWidth - 24);
        double vh = Math.Max(100, _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight - 24
            : _scroll.ActualHeight - 24);
        double z = Math.Min(1.0, Math.Min(vw / _bitmap.PixelWidth, vh / _bitmap.PixelHeight));
        SetZoom(Math.Max(0.1, Math.Min(5.0, z)));
    }

    private void SetZoom(double zoom, bool updateSlider = true)
    {
        _zoom = Math.Max(0.1, Math.Min(5.0, zoom));
        if (updateSlider)
        {
            _zoomSlider.ValueChanged -= OnSlider;
            _zoomSlider.Value = _zoom * 100.0;
            _zoomSlider.ValueChanged += OnSlider;
        }
        UpdateImageSize();
    }

    private void OnSlider(object? sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_zoomSlider == null) return;
        SetZoom(_zoomSlider.Value / 100.0, false);
    }

    private void UpdateImageSize()
    {
        _image.Width = Math.Max(1, _bitmap.PixelWidth * _zoom);
        _image.Height = Math.Max(1, _bitmap.PixelHeight * _zoom);
        _percent.Text = Math.Round(_zoom * 100).ToString("0") + " %";
    }
}
