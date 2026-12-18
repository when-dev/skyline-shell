using System.Windows;
using System.Windows.Controls;
using SkylineShell.ViewModels;

namespace SkylineShell.Views.Panels;

public partial class TrayOverflowPanel : UserControl
{
    public TrayOverflowPanel() => InitializeComponent();

    private void List_DragOver(object sender, DragEventArgs e) => TrayInput.ListDragOver(OverflowList, e, TrayModes.Overflow);
    private void List_Drop(object sender, DragEventArgs e) => TrayInput.ListDrop(OverflowList, e, TrayModes.Overflow);
    private void List_DragLeave(object sender, DragEventArgs e) => TrayInput.DragLeave(sender, e);

    private void Preferences_Click(object sender, RoutedEventArgs e)
    {
        PanelHost.Instance.Close();
        App.ShowPreferences("Tray");
    }
}
