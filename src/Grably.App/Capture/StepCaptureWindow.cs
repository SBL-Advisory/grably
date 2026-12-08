using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Grably.Core.Geometry;
using Grably.Platform.Display;

namespace Grably.App.Capture;

/// <summary>
/// The small panel shown during a step capture: the step count, Undo, Finish and Cancel. It sits just outside the
/// area and is excluded from captures; clicks on it are never steps. It never takes the focus, so the app being
/// documented stays active in every step, and only <see cref="CloseForGood"/> closes it.
/// </summary>
public sealed class StepCaptureWindow : Window
{
    private readonly PixelRect _area;
    private readonly PixelRect _workArea;
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly Wpf.Ui.Controls.Button _undo = new() { Content = "Undo", Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
    private readonly Wpf.Ui.Controls.Button _finish = new() { Content = "Finish", Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, MinWidth = 72, Margin = new Thickness(0, 0, 6, 0) };
    private volatile System.Runtime.CompilerServices.StrongBox<PixelRect>? _bounds; // read on the input thread
    private bool _mayClose;

    public StepCaptureWindow(PixelRect area, PixelRect workArea)
    {
        _area = area;
        _workArea = workArea;
        Title = "Grably step capture";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 0; // the theme's window style has a minimum size meant for app windows
        MinHeight = 0;
        AllowsTransparency = true; // see-through, so the card's rounded corners show
        Background = Brushes.Transparent;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Update(0, full: false, StepGuideMax);

        var cancel = new Wpf.Ui.Controls.Button { Content = "Cancel" };
        _undo.Click += (_, _) => UndoRequested?.Invoke(this, EventArgs.Empty);
        _finish.Click += (_, _) => FinishRequested?.Invoke(this, EventArgs.Empty);
        cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _undo, _finish, cancel } };
        var panel = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        panel.Children.Add(buttons);
        panel.Children.Add(_status);
        var border = new Border { Padding = new Thickness(16, 10, 10, 10), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Child = panel };
        border.SetResourceReference(Border.BorderBrushProperty, "DlStrokeBrush");
        border.SetResourceReference(Border.BackgroundProperty, "DlCardBrush");
        Content = border;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            WindowActions.ExcludeFromCapture(handle);
            WindowActions.SetNoActivate(handle);
        };
        Closing += (_, e) => e.Cancel = !_mayClose; // the session ends through Finish, Cancel or the hotkey
        Loaded += (_, _) => Place();
        SizeChanged += (_, _) =>
        {
            if (IsLoaded)
            {
                Place();
            }
        };
    }

    private const int StepGuideMax = Core.Capture.StepGuide.MaxSteps;

    public event EventHandler? UndoRequested;

    /// <summary>Closes the panel when the session ends.</summary>
    public void CloseForGood()
    {
        _mayClose = true;
        Close();
    }

    public event EventHandler? FinishRequested;

    public event EventHandler? CancelRequested;

    /// <summary>Where the panel is on the screen (physical pixels), readable from any thread; null until shown.</summary>
    public PixelRect? Bounds => _bounds?.Value;

    /// <summary>True when <paramref name="point"/> is on the panel. Any thread.</summary>
    public bool Contains(PixelPoint point) => Bounds is { } b && b.Contains(point);

    public void Update(int count, bool full, int capacity)
    {
        _status.Text = count == 0 ? "Click in the area to take each step."
            : full ? $"{count} steps, the most one guide can hold. Click Finish."
            : count == 1 ? "1 step. Keep clicking, then Finish." : $"{count} steps. Keep clicking, then Finish.";
        _undo.IsEnabled = count > 0;
        _finish.IsEnabled = count > 0;
        _status.ToolTip = $"Up to {capacity} steps";
    }

    /// <summary>Below the area if there is room on its monitor, else above it, else inside its bottom edge.</summary>
    private void Place()
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = (int)Math.Ceiling(ActualWidth * scale);
        var height = (int)Math.Ceiling(ActualHeight * scale);
        var gap = (int)(8 * scale);
        var x = Math.Clamp(_area.X + ((_area.Width - width) / 2), _workArea.X, Math.Max(_workArea.X, _workArea.Right - width));
        var y = _area.Bottom + gap + height <= _workArea.Bottom ? _area.Bottom + gap
            : _area.Y - gap - height >= _workArea.Y ? _area.Y - gap - height
            : _area.Bottom - gap - height;
        var bounds = new PixelRect(x, y, width, height);
        _bounds = new(bounds);
        ScreenPointer.PlaceTopmost(new WindowInteropHelper(this).Handle, bounds);
    }
}
