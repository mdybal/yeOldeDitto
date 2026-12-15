using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MyDitto.App.Services;
using MyDitto.Core;
using MyDitto.Native;

namespace MyDitto.App.Views;

/// <summary>
/// The history popup (UI-2…UI-8): a list of clips and a search box. It is hidden, never closed,
/// so it reopens instantly.
/// </summary>
public partial class PopupWindow : Window
{
    private const int PreviewMaxChars = 200_000;
    private const long SlowShowMs = 250;
    private readonly AppHost _host;
    private IntPtr _target;
    private ClipKind? _typeFilter;
    private SearchQuery _query = SearchQuery.Parse(null);
    private List<ClipRow> _rows = new();
    private bool _navigating;      // Up/Down was used since the last typed character
    private int _suppressHide;     // > 0 while a menu or dialog of the popup is open
    private bool _previewOpen;
    private int _previewVersion;
    private int _selectIndexAfterRefresh = -1;
    private bool _dirty = true;

    public PopupWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Width = host.Settings.PopupWidth;
        Height = host.Settings.PopupHeight;
        _host.History.Changed += OnHistoryChanged;
        Deactivated += (_, _) =>
        {
            if (_suppressHide == 0 && IsVisible) HidePopup(); // UI-8
        };
        PreviewKeyDown += OnPreviewKeyDown;
        List.SelectionChanged += (_, _) => _host.Paste.Prefetch(Selected?.Item);
        Closing += (_, e) =>
        {
            e.Cancel = true;
            HidePopup();
        };
    }

    private IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

    private ClipRow? Selected => List.SelectedItem as ClipRow;

    private PasteAction DefaultAction =>
        _host.Settings.PasteMode == PasteMode.CopyOnly ? PasteAction.CopyOnly : PasteAction.Paste;

    public void Prepare() => _ = Handle;

    public void ShowPopup(IntPtr target)
    {
        var sw = Stopwatch.StartNew();
        _target = target;
        _typeFilter = null;
        _navigating = false;
        ClosePreview();
        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty; // triggers Refresh
        else if (_dirty || List.SelectedIndex != 0)
            Refresh(keepSelection: false);

        PositionOnMonitor();
        Show();
        Activate();
        WindowHelper.ForceForeground(Handle);
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
        if (_rows.Count > 0) List.ScrollIntoView(_rows[0]);
        _host.Paste.Prefetch(Selected?.Item);
        // ContextIdle runs after the first frame has been rendered.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (sw.ElapsedMilliseconds >= SlowShowMs)
                Log.Info($"Slow popup show: {sw.ElapsedMilliseconds} ms ({_rows.Count} rows)");
        });
    }

    public void HidePopup()
    {
        if (!IsVisible) return;
        ClosePreview();
        _host.Paste.ClearPrefetch();
        if (ActualWidth > 0 && ActualHeight > 0)
            _host.SavePopupSize(ActualWidth, ActualHeight); // UI-10
        Hide();
    }

    private void PositionOnMonitor()
    {
        // UI-2: centered on the monitor that holds the foreground window.
        var (work, dpi) = WindowHelper.GetMonitor(_target != IntPtr.Zero ? _target : WindowHelper.Foreground);
        double scale = dpi / 96.0;
        int w = Math.Min((int)Math.Round(_host.Settings.PopupWidth * scale), work.Width);
        int h = Math.Min((int)Math.Round(_host.Settings.PopupHeight * scale), work.Height);
        int x = work.Left + (work.Width - w) / 2;
        int y = work.Top + (work.Height - h) / 2;
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE);
    }

    private void OnHistoryChanged()
    {
        if (IsVisible) Refresh(keepSelection: true);
        else _dirty = true;
    }

    private void Refresh(bool keepSelection)
    {
        _dirty = false;
        long? selectedId = keepSelection ? Selected?.Item.Id : null;
        int oldIndex = List.SelectedIndex;
        _query = SearchQuery.Parse(SearchBox.Text, _typeFilter);
        var items = _host.History.Search(_query);
        var rows = new List<ClipRow>(items.Count);
        for (int i = 0; i < items.Count; i++)
            rows.Add(new ClipRow(items[i], i < 9 ? (i + 1).ToString() : string.Empty, _host.Thumbnails));
        _rows = rows;
        List.ItemsSource = rows;

        int index = 0;
        if (selectedId is long id)
        {
            index = rows.FindIndex(r => r.Item.Id == id);
            if (index < 0)
                index = _selectIndexAfterRefresh >= 0 ? _selectIndexAfterRefresh : Math.Max(0, oldIndex);
        }
        _selectIndexAfterRefresh = -1;
        if (rows.Count > 0)
        {
            index = Math.Clamp(index, 0, rows.Count - 1);
            List.SelectedIndex = index;
            List.ScrollIntoView(rows[index]);
        }
        EmptyText.Text = _host.History.Count == 0 ? "Nothing copied yet" : "No matches";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFilterLabel();
    }

    private void UpdateFilterLabel()
    {
        // SRC-5: a small label inside the search box shows the active type filter.
        string? label = _query.Kind switch
        {
            ClipKind.Text => "Text",
            ClipKind.Image => "Images",
            ClipKind.Files => "Files",
            _ => null,
        };
        FilterLabel.Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        FilterLabelText.Text = label ?? string.Empty;
        SearchBox.Padding = new Thickness(4, 5, label == null ? 4 : 60, 5);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _navigating = false;
        if (_previewOpen) ClosePreview();
        Refresh(keepSelection: false);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool alt = (mods & ModifierKeys.Alt) != 0;

        if (_previewOpen)
        {
            switch (key)
            {
                case Key.Escape:
                case Key.Space:
                    ClosePreview();
                    e.Handled = true;
                    return;
                case Key.Up:
                case Key.Down:
                    Move(key == Key.Up ? -1 : 1);
                    OpenPreview();
                    e.Handled = true;
                    return;
                case Key.Enter:
                    break; // paste the previewed item
                default:
                    if (!ctrl) e.Handled = true;
                    if (!ctrl) return;
                    break;
            }
        }

        switch (key)
        {
            case Key.Escape:
                HidePopup();
                e.Handled = true;
                break;
            case Key.Up:
            case Key.Down:
                Move(key == Key.Up ? -1 : 1);
                _navigating = true;
                e.Handled = true;
                break;
            case Key.PageUp:
            case Key.PageDown:
                Move(key == Key.PageUp ? -10 : 10);
                _navigating = true;
                e.Handled = true;
                break;
            case Key.Home when ctrl:
            case Key.End when ctrl:
                Move(key == Key.Home ? -_rows.Count : _rows.Count);
                _navigating = true;
                e.Handled = true;
                break;
            case Key.Enter:
                PasteSelected(shift ? PasteAction.PlainText : DefaultAction);
                e.Handled = true;
                break;
            case Key.Delete when !ctrl && !alt:
                DeleteSelected();
                e.Handled = true;
                break;
            case Key.Space when !ctrl && !alt && (_navigating || SearchBox.Text.Length == 0):
                OpenPreview();
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9 when ctrl && !alt:
                PasteIndex(key - Key.D1, shift ? PasteAction.PlainText : DefaultAction);
                e.Handled = true;
                break;
            case >= Key.NumPad1 and <= Key.NumPad9 when ctrl && !alt:
                PasteIndex(key - Key.NumPad1, shift ? PasteAction.PlainText : DefaultAction);
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D4 when alt && !ctrl:
                SetTypeFilter(key switch
                {
                    Key.D2 => ClipKind.Text,
                    Key.D3 => ClipKind.Image,
                    Key.D4 => ClipKind.Files,
                    _ => (ClipKind?)null,
                });
                e.Handled = true;
                break;
        }
    }

    private void SetTypeFilter(ClipKind? kind)
    {
        _typeFilter = kind;
        Refresh(keepSelection: false);
    }

    private void Move(int delta)
    {
        if (_rows.Count == 0) return;
        int index = Math.Clamp(List.SelectedIndex + delta, 0, _rows.Count - 1);
        List.SelectedIndex = index;
        List.ScrollIntoView(_rows[index]);
    }

    private void PasteIndex(int index, PasteAction action)
    {
        if (index < 0 || index >= _rows.Count) return;
        List.SelectedIndex = index;
        PasteSelected(action);
    }

    private async void PasteSelected(PasteAction action)
    {
        var row = Selected;
        if (row == null) return;
        var target = _target;
        var prefetched = _host.Paste.TakePrefetch(row.Item);
        HidePopup();
        try
        {
            await _host.Paste.PasteAsync(row.Item, action, target, prefetched);
        }
        catch (Exception ex)
        {
            Log.Error("Paste failed", ex);
        }
    }

    private void DeleteSelected()
    {
        var row = Selected;
        if (row == null) return;
        _selectIndexAfterRefresh = List.SelectedIndex;
        _host.Delete(new[] { row.Item.Id });
    }

    // ----- Mouse (UI-6) -----

    private static ListBoxItem? ItemFromSource(object source)
    {
        var d = source as DependencyObject;
        while (d != null)
        {
            if (d is ListBoxItem item) return item;
            if (d is System.Windows.Controls.Primitives.ScrollBar) return null;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var container = ItemFromSource(e.OriginalSource);
        if (container == null) return;
        List.SelectedItem = container.DataContext;
        e.Handled = true;
        PasteSelected(DefaultAction); // a single click pastes, as in Ditto
    }

    private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var container = ItemFromSource(e.OriginalSource);
        if (container == null)
        {
            e.Handled = true;
            return;
        }
        List.SelectedItem = container.DataContext;
    }

    private void RowMenu_Opened(object sender, RoutedEventArgs e)
    {
        _suppressHide++;
        SaveImageItem.Visibility = Selected?.Item.Kind == ClipKind.Image ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RowMenu_Closed(object sender, RoutedEventArgs e)
    {
        _suppressHide--;
        if (IsVisible) SearchBox.Focus();
    }

    private void MenuPaste_Click(object sender, RoutedEventArgs e) => PasteSelected(PasteAction.Paste);

    private void MenuPastePlain_Click(object sender, RoutedEventArgs e) => PasteSelected(PasteAction.PlainText);

    private void MenuCopy_Click(object sender, RoutedEventArgs e) => PasteSelected(PasteAction.CopyOnly);

    private void MenuDelete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void MenuClear_Click(object sender, RoutedEventArgs e)
    {
        _suppressHide++;
        try
        {
            _host.ConfirmClearHistory(this);
        }
        finally
        {
            _suppressHide--;
        }
        Activate();
        SearchBox.Focus();
    }

    private async void MenuSaveImage_Click(object sender, RoutedEventArgs e)
    {
        var item = Selected?.Item;
        if (item == null || item.Kind != ClipKind.Image) return;
        _suppressHide++;
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG image (*.png)|*.png",
                FileName = $"{item.Label.Replace('×', 'x').Replace(' ', '-')}-{item.LastUsedUtc.ToLocalTime():yyyyMMdd-HHmmss}.png",
                AddExtension = true,
            };
            if (dialog.ShowDialog(this) != true) return;
            var formats = await _host.StorageWorker.Run(() => _host.Repository.LoadFormats(item.Id));
            var png = formats.Find(f => f.Format == ClipboardAccess.Png)?.Data;
            if (png == null)
            {
                MessageBox.Show(this, "The image data is missing.", "myDitto", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            await File.WriteAllBytesAsync(dialog.FileName, png);
        }
        catch (Exception ex)
        {
            Log.Error("Saving image failed", ex);
            MessageBox.Show(this, $"The image could not be saved.\n{ex.Message}", "myDitto", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _suppressHide--;
            if (IsVisible)
            {
                Activate();
                SearchBox.Focus();
            }
        }
    }

    // ----- Preview (UI-7, SRC-4) -----

    private async void OpenPreview()
    {
        var item = Selected?.Item;
        if (item == null) return;
        int version = ++_previewVersion;
        _previewOpen = true;
        PreviewPanel.Visibility = Visibility.Visible;
        PreviewDetails.Text = BuildDetails(item);
        PreviewImage.Source = null;
        PreviewText.Inlines.Clear();
        PreviewScroll.ScrollToTop();

        try
        {
            if (item.Kind == ClipKind.Image)
            {
                PreviewText.Visibility = Visibility.Collapsed;
                PreviewImage.Visibility = Visibility.Visible;
                PreviewImage.Source = _host.Thumbnails.Get(item);
                var formats = await _host.StorageWorker.Run(() => _host.Repository.LoadFormats(item.Id));
                var png = formats.Find(f => f.Format == ClipboardAccess.Png)?.Data;
                if (png == null || version != _previewVersion) return;
                int maxHeight = (int)Math.Min(item.ImgHeight ?? 0, 2000);
                var image = await _host.ImageWorker.Run(() => ImageCodec.LoadForDisplay(png, maxHeight < (item.ImgHeight ?? 0) ? maxHeight : 0));
                if (version == _previewVersion) PreviewImage.Source = image;
                return;
            }

            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewText.Visibility = Visibility.Visible;
            if (item.Kind == ClipKind.Files)
            {
                SetHighlightedText(string.Join("\n", item.FilePaths));
                return;
            }
            SetHighlightedText(item.PlainText ?? string.Empty);
            if ((item.PlainText?.Length ?? 0) < ClipItem.PlainTextLimit) return;

            // The in-memory text may be truncated: load the full text.
            var all = await _host.StorageWorker.Run(() => _host.Repository.LoadFormats(item.Id));
            var bytes = all.Find(f => f.Format == ClipboardAccess.UnicodeText)?.Data;
            if (bytes == null || version != _previewVersion) return;
            var text = Encoding.Unicode.GetString(bytes);
            if (text.Length > PreviewMaxChars) text = text[..PreviewMaxChars] + "\n…";
            SetHighlightedText(text);
        }
        catch (Exception ex)
        {
            Log.Error("Preview failed", ex);
        }
    }

    private void ClosePreview()
    {
        if (!_previewOpen) return;
        _previewOpen = false;
        _previewVersion++;
        PreviewPanel.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        PreviewText.Inlines.Clear();
    }

    private void SetHighlightedText(string text)
    {
        PreviewText.Inlines.Clear();
        var terms = _query.Terms;
        if (terms.Count == 0)
        {
            PreviewText.Text = text;
            return;
        }
        var folded = TextFolding.Fold(text); // same length as text, so indexes line up
        var ranges = new List<(int Start, int End)>();
        foreach (var term in terms)
        {
            if (term.Length == 0) continue;
            int i = 0;
            while (ranges.Count < 5000 && (i = folded.IndexOf(term, i, StringComparison.Ordinal)) >= 0)
            {
                ranges.Add((i, i + term.Length));
                i += term.Length;
            }
        }
        if (ranges.Count == 0)
        {
            PreviewText.Text = text;
            return;
        }
        ranges.Sort();
        var highlight = (Brush)FindResource("MatchHighlight");
        int pos = 0;
        foreach (var (start, end) in Merge(ranges))
        {
            if (start > pos) PreviewText.Inlines.Add(new Run(text[pos..start]));
            PreviewText.Inlines.Add(new Run(text[start..end]) { Background = highlight });
            pos = end;
        }
        if (pos < text.Length) PreviewText.Inlines.Add(new Run(text[pos..]));
    }

    private static IEnumerable<(int Start, int End)> Merge(List<(int Start, int End)> sorted)
    {
        var (s, e) = sorted[0];
        foreach (var (start, end) in sorted.Skip(1))
        {
            if (start <= e)
            {
                e = Math.Max(e, end);
            }
            else
            {
                yield return (s, e);
                (s, e) = (start, end);
            }
        }
        yield return (s, e);
    }

    private static string BuildDetails(ClipItem item)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(item.SourceApp)) parts.Add(item.SourceApp);
        if (!string.IsNullOrEmpty(item.SourceTitle)) parts.Add(item.SourceTitle);
        var line1 = string.Join(" · ", parts);
        var info = new List<string> { $"Copied {item.LastUsedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}", FormatSize(item.SizeBytes) };
        if (item.Kind == ClipKind.Image)
            info.Add($"{item.ImgWidth}×{item.ImgHeight} {item.ImgFormat}");
        else if (item.Kind == ClipKind.Files)
            info.Add(item.Label);
        var line2 = string.Join(" · ", info);
        return line1.Length > 0 ? line1 + "\n" + line2 : line2;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}
