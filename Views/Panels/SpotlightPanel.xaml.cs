using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SkylineShell.ViewModels;

namespace SkylineShell.Views.Panels;

public partial class SpotlightPanel : UserControl
{
    public SpotlightPanel()
    {
        InitializeComponent();
        // The panel window activates as it opens; put the caret in the search box once it has.
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Keyboard.Focus(SearchBox));
    }

    private SpotlightViewModel? ViewModel => DataContext as SpotlightViewModel;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        Placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                ViewModel?.Move(1);
                e.Handled = true;
                break;
            case Key.Up:
                ViewModel?.Move(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                ViewModel?.OpenSelected(reveal: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                e.Handled = true;
                break;
        }
    }

    private void Result_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SpotlightResult result }) ViewModel?.Open(result);
    }
}
