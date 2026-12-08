using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Grably.App.Shell;
using Grably.App.ViewModels;
using Grably.Core.Library;
using Wpf.Ui.Controls;

namespace Grably.App.Views;

public partial class LibraryWindow : FluentWindow
{
    private readonly LibraryViewModel _viewModel;
    private Point? _dragStart;

    public LibraryWindow(LibraryViewModel viewModel, ThemeController theme)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        theme.Attach(this);
        Activated += (_, _) => _viewModel.Refresh(); // files may have changed outside Grably
        Closed += (_, _) => _viewModel.Detach();
        ItemsList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(AlignListHeader));
        PreviewKeyDown += FocusSearch;
        SearchBox.Loaded += (_, _) =>
        {
            if (SearchBox.Template.FindName("PART_Clear", SearchBox) is ButtonBase clear)
            {
                clear.Click += (_, _) =>
                {
                    SearchBox.Clear();
                    SearchBox.Focus();
                };
            }
        };
    }

    /// <summary>Ctrl+K (shown on the search pill) and Ctrl+F go to the search; Esc there clears it.</summary>
    private void FocusSearch(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.K or Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
    }

    /// <summary>The dock's "More captures" menu, built when opened so it shows the current fixed size.</summary>
    private void MoreCaptures_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreCapturesButton, Placement = PlacementMode.Top };
        foreach (var seconds in new[] { 3, 5, 10 })
        {
            menu.Items.Add(MenuEntry($"Capture in {seconds} seconds", SymbolRegular.Timer24, () => _viewModel.CaptureAfterAsync(seconds)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("Capture the last area again", SymbolRegular.ArrowRepeatAll24, _viewModel.RepeatLastAreaAsync));
        menu.Items.Add(MenuEntry("Capture and pin to the screen", SymbolRegular.Pin24, _viewModel.CaptureAndPinAsync));
        menu.Items.Add(MenuEntry("Step capture: a picture at every click", SymbolRegular.Steps24, _viewModel.StepCaptureAsync));
        menu.Items.Add(new Separator());
        foreach (var size in _viewModel.FixedSizes())
        {
            menu.Items.Add(MenuEntry($"Capture {Core.Capture.CaptureAreas.Describe(size)}", SymbolRegular.ResizeLarge24, () => _viewModel.CaptureFixedSizeAsync(size)));
        }

        menu.IsOpen = true;
    }

    private static System.Windows.Controls.MenuItem MenuEntry(string header, SymbolRegular symbol, Func<Task> action)
    {
        var item = new System.Windows.Controls.MenuItem { Header = header, Icon = new SymbolIcon { Symbol = symbol } };
        item.Click += async (_, _) => await action();
        return item;
    }

    /// <summary>
    /// What a row's content is narrower than the list by: the list's own margin is outside, but each row has a margin
    /// and padding on both sides (see the item container style).
    /// </summary>
    private const double RowInset = (2 + 6) * 2;

    /// <summary>
    /// Keeps the list view's column headers over their columns: the rows share the list's width, which loses the
    /// scrollbar's when one shows, so the header takes the width of the list's visible area.
    /// </summary>
    private void AlignListHeader(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer && viewer.TemplatedParent == ItemsList && viewer.ViewportWidth > RowInset)
        {
            ListHeader.Width = viewer.ViewportWidth - RowInset;
        }
    }

    private IReadOnlyList<LibraryItemViewModel> Selected => ItemsList.SelectedItems.Cast<LibraryItemViewModel>().ToList();

    private LibraryItemViewModel? Current => ItemsList.SelectedItem as LibraryItemViewModel;

    private void ItemsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e) is { } item)
        {
            _viewModel.OpenCommand.Execute(item);
        }
    }

    private void ItemsList_KeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Enter when Current is { } item:
                _viewModel.OpenCommand.Execute(item);
                break;
            case Key.Delete when Selected.Count > 0:
                _viewModel.Delete(Selected.ToList(), new WindowInteropHelper(this).Handle);
                break;
            case Key.F2 when Current is { } item:
                Rename(item);
                break;
            case Key.C when ctrl && Current is { } item:
                _viewModel.CopyImageCommand.Execute(item);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Open_Click(object sender, RoutedEventArgs e) => _viewModel.OpenCommand.Execute(Current);

    private void CopyImage_Click(object sender, RoutedEventArgs e) => _viewModel.CopyImageCommand.Execute(Current);

    private void Pin_Click(object sender, RoutedEventArgs e) => _viewModel.Pin(Current);

    /// <summary>The menu offers only what the selection can do: sound for recordings, an image for anything but sound.</summary>
    private void ItemMenu_Opened(object sender, RoutedEventArgs e)
    {
        SaveSoundItem.Visibility = Selected.Any(i => i.Item.Kind == LibraryItemKind.Recording) ? Visibility.Visible : Visibility.Collapsed;
        CaptionsItem.Visibility = SaveSoundItem.Visibility;
        CopyImageItem.Visibility = Current?.IsSound == true ? Visibility.Collapsed : Visibility.Visible;
        PinItem.Visibility = Current?.Item.Kind == LibraryItemKind.Screenshot ? Visibility.Visible : Visibility.Collapsed;
        CopyLinkItem.Visibility = Current?.HasShareUrl == true ? Visibility.Visible : Visibility.Collapsed;
        CombineItem.Visibility = LibraryViewModel.CanCombine(Selected) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Combine_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<Core.Imaging.CombineLayout>(tag, out var layout))
        {
            return;
        }

        try
        {
            await _viewModel.CombineAsync(Selected, layout);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An async void handler must never let an exception reach the dispatcher.
            System.Windows.MessageBox.Show(this, $"The pictures could not be combined: {ex.Message}", "Grably", System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Share_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.ShareAsync(Selected);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An async void handler must never let an exception reach the dispatcher.
            System.Windows.MessageBox.Show(this, $"The upload failed: {ex.Message}", "Grably", System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e) => _viewModel.CopyLink(Current);

    private void Captions_Click(object sender, RoutedEventArgs e) => _viewModel.MakeCaptions(Selected);

    private async void SaveSound_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.SaveSoundAsync(Selected);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An async void handler must never let an exception reach the dispatcher.
            System.Windows.MessageBox.Show(this, $"The sound could not be saved: {ex.Message}", "Grably", System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e) => _viewModel.CopyPathCommand.Execute(Current);

    private void ShowInFolder_Click(object sender, RoutedEventArgs e) => _viewModel.ShowInFolderCommand.Execute(Current);

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } item)
        {
            Rename(item);
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected.Count > 0)
        {
            _viewModel.Delete(Selected.ToList(), new WindowInteropHelper(this).Handle);
        }
    }

    private void Rename(LibraryItemViewModel item)
    {
        var name = PromptWindow.Ask(this, "Rename", "New name", item.Title);
        if (name is not null)
        {
            _viewModel.Rename(item, name);
        }
    }

    // Dragging a tile out drops its file into the other app (chat, email, documents).
    private void ItemsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _dragStart = ItemUnder(e) is null ? null : e.GetPosition(ItemsList);

    private void ItemsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var delta = e.GetPosition(ItemsList) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStart = null;
        var files = Selected.Select(i => i.Item.FilePath).OfType<string>().Where(File.Exists).ToArray();
        if (files.Length > 0)
        {
            var data = new DataObject();
            data.SetFileDropList([.. files]);
            DragDrop.DoDragDrop(ItemsList, data, DragDropEffects.Copy);
        }
    }

    private static LibraryItemViewModel? ItemUnder(MouseEventArgs e) =>
        (e.OriginalSource as DependencyObject) is { } source
            && System.Windows.Media.VisualTreeHelper.GetParent(source) is not null
            && FindItem(source) is { } item
            ? item
            : null;

    private static LibraryItemViewModel? FindItem(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is FrameworkElement { DataContext: LibraryItemViewModel item })
            {
                return item;
            }

            element = System.Windows.Media.VisualTreeHelper.GetParent(element);
        }

        return null;
    }
}
