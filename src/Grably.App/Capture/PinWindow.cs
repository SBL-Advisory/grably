using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Grably.App.Shell;
using Grably.Core.Geometry;
using Grably.Platform.Display;
using Wpf.Ui.Controls;
using Image = System.Windows.Controls.Image;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Grably.App.Capture;

/// <summary>
/// An image pinned on top of everything, at its own pixel size, placed in physical pixels like the capture it came
/// from. Drag to move, wheel to zoom, Ctrl+wheel for opacity, double-click or Esc to close; the right-click menu has
/// the rest. Pins stay visible in screenshots and recordings: they are reference material, not Grably's chrome.
/// </summary>
public sealed class PinWindow : Window
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 8;
    public const double MinOpacity = 0.2;

    private readonly BitmapSource _image;
    private readonly PixelSize _size;
    private readonly Image _view;
    private PixelPoint _topLeft;
    private double _zoom = 1;

    /// <param name="area">Where to show it, in physical pixels; its size is the image's own.</param>
    public PinWindow(BitmapSource image, PixelPoint topLeft, PixelSize size)
    {
        _image = image;
        _size = size;
        _topLeft = topLeft;
        Title = "Grably pin";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; // for the opacity, and so locking can make it click-through
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        MinWidth = 0;
        MinHeight = 0;
        Width = 100;
        Height = 100;
        UseLayoutRounding = true;
        Focusable = true;

        _view = new Image { Source = image, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_view, BitmapScalingMode.HighQuality);
        var frame = new Rectangle { StrokeThickness = 1, IsHitTestVisible = false };
        frame.SetResourceReference(Shape.StrokeProperty, "DlActionBrush");
        Content = new Grid { Children = { _view, frame } };
        ToolTip = "Pinned. Drag to move, wheel to zoom, Ctrl+wheel for opacity, double-click to close.";
        ContextMenu = BuildMenu();

        SourceInitialized += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        LocationChanged += (_, _) => RememberPosition();
    }

    /// <summary>Raised for "Edit" in the menu, with the pinned image.</summary>
    public event EventHandler<BitmapSource>? EditRequested;

    /// <summary>Raised for "Close all pins" in the menu.</summary>
    public event EventHandler? CloseAllRequested;

    /// <summary>Raised when the pin is locked or unlocked.</summary>
    public event EventHandler? LockChanged;

    public bool IsLocked { get; private set; }

    public double Zoom => _zoom;

    /// <summary>Lets clicks through to what is underneath (unlock from the tray menu), or takes them again.</summary>
    public void SetLocked(bool locked)
    {
        IsLocked = locked;
        WindowActions.SetClickThrough(new WindowInteropHelper(this).Handle, locked);
        ToolTip = locked ? null : "Pinned. Drag to move, wheel to zoom, Ctrl+wheel for opacity, double-click to close.";
        LockChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Zooms around the top-left corner, keeping the image's aspect.</summary>
    public void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Place();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            Close();
            return;
        }

        Focus();
        DragMove();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var up = e.Delta > 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Opacity = Math.Clamp(Math.Round(Opacity + (up ? 0.1 : -0.1), 1), MinOpacity, 1);
        }
        else
        {
            SetZoom(up ? _zoom * 1.1 : _zoom / 1.1);
        }

        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }

        var width = Math.Max(1, (int)Math.Round(_size.Width * _zoom));
        var height = Math.Max(1, (int)Math.Round(_size.Height * _zoom));
        ScreenPointer.PlaceTopmost(hwnd, new PixelRect(_topLeft.X, _topLeft.Y, width, height));
    }

    private void RememberPosition()
    {
        if (WindowActions.Bounds(new WindowInteropHelper(this).Handle) is { } bounds)
        {
            _topLeft = bounds.Location;
        }
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Entry("Copy", SymbolRegular.Copy24, () =>
        {
            try
            {
                ImageOutput.CopyToClipboard(_image);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // the clipboard is busy; the pin stays, so the user can try again
            }
        }));
        menu.Items.Add(Entry("Edit", SymbolRegular.Edit24, () => EditRequested?.Invoke(this, _image)));
        menu.Items.Add(Entry("Actual size", SymbolRegular.ZoomFit24, () => SetZoom(1)));
        menu.Items.Add(Entry("Lock (clicks go through)", SymbolRegular.LockClosed24, () => SetLocked(true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("Close", SymbolRegular.Dismiss24, Close));
        menu.Items.Add(Entry("Close all pins", SymbolRegular.DismissCircle24, () => CloseAllRequested?.Invoke(this, EventArgs.Empty)));
        return menu;
    }

    private static MenuItem Entry(string header, SymbolRegular symbol, Action action)
    {
        var item = new MenuItem { Header = header, Icon = new SymbolIcon { Symbol = symbol } };
        item.Click += (_, _) => action();
        return item;
    }
}
