using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SkylineShell.Interop;
using SkylineShell.ViewModels;

namespace SkylineShell.Views;

/// <summary>Preferences window. Created on demand and destroyed on close.</summary>
public partial class PreferencesWindow : Window
{
    private IntPtr _hwnd;

    public PreferencesWindow()
    {
        InitializeComponent();
        DataContext = new PreferencesViewModel();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);
        App.Theme.ThemeChanged += ApplyTheme;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyTheme();
    }

    protected override void OnClosed(EventArgs e)
    {
        App.Theme.ThemeChanged -= ApplyTheme;
        (DataContext as PreferencesViewModel)?.Detach();
        base.OnClosed(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        base.OnPreviewKeyDown(e);
    }

    private void ApplyTheme()
    {
        if (_hwnd == IntPtr.Zero) return;
        WindowEffects.SetRoundedCorners(_hwnd, true, App.Theme.PanelBorder);
        WindowEffects.SetDarkFrame(_hwnd, App.Theme.IsDark);
        // Preferences is a reading surface: never let the windows behind show through. With blur it is acrylic with an
        // almost opaque tint; without blur (or with Windows transparency effects off) it is a fully opaque window.
        var tint = App.Theme.PanelTint;
        bool acrylic = App.Theme.UseBlur && WindowEffects.SetAcrylic(_hwnd, Color.FromArgb(Math.Max(tint.A, (byte)245), tint.R, tint.G, tint.B));
        if (acrylic)
        {
            WindowEffects.PrepareTransparentSurface(_hwnd);
            Background = Brushes.Transparent;
            Root.Background = Brushes.Transparent;
            return;
        }
        WindowEffects.DisableAcrylic(_hwnd);
        var solid = new SolidColorBrush(Color.FromRgb(App.Theme.BaseColor.R, App.Theme.BaseColor.G, App.Theme.BaseColor.B));
        solid.Freeze();
        Background = solid;      // the window itself (no transparent glass surface)
        Root.Background = solid; // and its root border
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    internal void ShowPage(string page) => ((PreferencesViewModel)DataContext).Page = page;

    // ---------------- Control Center page: drag handle reordering ----------------

    private const string CcFormat = "SkylineShell.CcRow";
    private Point _ccDown;
    private CcTileRow? _ccRow;

    private void CcRowHandle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _ccRow = (sender as FrameworkElement)?.DataContext as CcTileRow;
        _ccDown = e.GetPosition(this);
    }

    private void CcRowHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_ccRow is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - _ccDown;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var row = _ccRow;
        _ccRow = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(CcFormat, row), DragDropEffects.Move);
        ClearCcMarkers();
    }

    private CcTileRow? CcTarget(DragEventArgs e)
    {
        var list = CcRowsList;
        var pointer = e.GetPosition(list);
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
            var bounds = container.TransformToAncestor(list).TransformBounds(new Rect(container.RenderSize));
            if (pointer.Y < bounds.Top + bounds.Height / 2) return list.Items[i] as CcTileRow;
        }
        return null;
    }

    private void CcRows_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(CcFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        var target = CcTarget(e);
        foreach (var row in ((PreferencesViewModel)DataContext).CcRows) row.DropBefore = ReferenceEquals(row, target);
    }

    private void CcRows_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(CcFormat) is not CcTileRow row) return;
        var target = CcTarget(e);
        ClearCcMarkers();
        if (!ReferenceEquals(row, target)) ((PreferencesViewModel)DataContext).MoveCcRow(row, target);
    }

    private void CcRows_DragLeave(object sender, DragEventArgs e) => ClearCcMarkers();

    private void ClearCcMarkers()
    {
        foreach (var row in ((PreferencesViewModel)DataContext).CcRows) row.DropBefore = false;
    }

    // ---------------- Tray page: drag handle reordering ----------------

    private const string RowFormat = "SkylineShell.TrayRow";
    private Point _handleDown;
    private TrayItemRow? _handleRow;

    private void TrayRowHandle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _handleRow = (sender as FrameworkElement)?.DataContext as TrayItemRow;
        _handleDown = e.GetPosition(this);
    }

    private void TrayRowHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_handleRow is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - _handleDown;
        if (Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var row = _handleRow;
        _handleRow = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(RowFormat, row), DragDropEffects.Move);
        ClearRowMarkers();
    }

    private TrayItemRow? RowTarget(DragEventArgs e)
    {
        var list = TrayRowsList;
        var pointer = e.GetPosition(list);
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
            var bounds = container.TransformToAncestor(list).TransformBounds(new Rect(container.RenderSize));
            if (pointer.Y < bounds.Top + bounds.Height / 2) return list.Items[i] as TrayItemRow;
        }
        return null;
    }

    private void TrayRows_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(RowFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        var target = RowTarget(e);
        foreach (var row in ((PreferencesViewModel)DataContext).TrayRows) row.DropBefore = ReferenceEquals(row, target);
    }

    private void TrayRows_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(RowFormat) is not TrayItemRow row) return;
        var target = RowTarget(e);
        ClearRowMarkers();
        if (!ReferenceEquals(row, target)) ((PreferencesViewModel)DataContext).MoveTrayRow(row, target);
    }

    private void TrayRows_DragLeave(object sender, DragEventArgs e) => ClearRowMarkers();

    private void ClearRowMarkers()
    {
        foreach (var row in ((PreferencesViewModel)DataContext).TrayRows) row.DropBefore = false;
    }
}
