using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SkylineShell.Interop;
using SkylineShell.Services;

namespace SkylineShell.Views.Panels;

/// <summary>
/// The dock's Downloads stack: the most recent files (newest first), click to open, drag them into other apps, and a
/// button that opens the folder. Built on demand and listed once when it opens (no watcher while closed).
/// </summary>
internal sealed class DownloadsPanel : Border
{
    private const int MaxFiles = 12;
    private Point _pressPoint;
    private string? _pressPath;

    public DownloadsPanel(string folder)
    {
        Padding = new Thickness(6);
        var stack = new StackPanel { Width = 300 };
        stack.Children.Add(new TextBlock { Text = "Downloads", FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 6) });

        List<FileSystemInfo> recent;
        try
        {
            recent = new DirectoryInfo(folder).EnumerateFileSystemInfos()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !f.Name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)
                            && !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxFiles).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Downloads: listing the folder failed", ex);
            recent = [];
        }
        if (recent.Count == 0)
            stack.Children.Add(new TextBlock { Text = "No downloads", Opacity = 0.6, Margin = new Thickness(8, 4, 8, 8) });
        foreach (var file in recent) stack.Children.Add(Row(file));

        // Full width and laid out like a file row (icon column, then text), with the panel's row radius, hover and pressed states.
        var folderIcon = new Image { Source = ShellIcons.Get(folder, 32), Width = 24, Height = 24, Margin = new Thickness(0, 0, 8, 0) };
        RenderOptions.SetBitmapScalingMode(folderIcon, BitmapScalingMode.HighQuality);
        var open = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { folderIcon, new TextBlock { Text = "Open Downloads", VerticalAlignment = VerticalAlignment.Center } },
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 3, 6, 3),
            Margin = new Thickness(0, 4, 0, 0),
            Focusable = false,
        };
        open.SetResourceReference(StyleProperty, "ListRow");
        open.Click += (_, _) =>
        {
            PanelHost.Instance.Close();
            SystemActions.Open(folder);
        };
        stack.Children.Add(new Border { Height = 1, Margin = new Thickness(6, 6, 6, 0), Background = (Brush)Application.Current.Resources["SeparatorBrush"] });
        stack.Children.Add(open);
        Child = stack;
    }

    private FrameworkElement Row(FileSystemInfo file)
    {
        var row = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand, ToolTip = file.FullName };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new Image { Source = ShellIcons.Get(file.FullName, 32), Width = 24, Height = 24, Margin = new Thickness(6, 3, 8, 3) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var name = new TextBlock { Text = file.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var when = new TextBlock { Text = Age(file.LastWriteTime), Opacity = 0.6, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(when, 2);
        row.Children.Add(icon);
        row.Children.Add(name);
        row.Children.Add(when);
        var highlight = new Border { CornerRadius = new CornerRadius(6), Child = row };
        highlight.MouseEnter += (_, _) => highlight.SetResourceReference(BackgroundProperty, "RowHoverBrush");
        highlight.MouseLeave += (_, _) => highlight.Background = Brushes.Transparent;
        highlight.PreviewMouseLeftButtonDown += (_, e) =>
        {
            highlight.SetResourceReference(BackgroundProperty, "BarHoverBrush"); // pressed, like ListRow
            _pressPath = file.FullName;
            _pressPoint = e.GetPosition(this);
        };
        highlight.PreviewMouseMove += (_, e) =>
        {
            if (_pressPath != file.FullName || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(this) - _pressPoint).Length < SystemParameters.MinimumHorizontalDragDistance) return;
            _pressPath = null;
            // Drag the file into another app (copy, move or link, as the target prefers).
            DragDrop.DoDragDrop(highlight, new DataObject(DataFormats.FileDrop, new[] { file.FullName }),
                DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        };
        highlight.MouseLeftButtonUp += (_, _) =>
        {
            highlight.SetResourceReference(BackgroundProperty, "RowHoverBrush");
            if (_pressPath != file.FullName) return;
            _pressPath = null;
            PanelHost.Instance.Close();
            SystemActions.Open(file.FullName);
        };
        return highlight;
    }

    private static string Age(DateTime time)
    {
        var age = DateTime.Now - time;
        return age.TotalMinutes < 1 ? "now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min" : age.TotalDays < 1 ? $"{(int)age.TotalHours} h" : time.ToString("d MMM");
    }
}
