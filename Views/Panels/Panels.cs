using System.Windows.Controls;

namespace SkylineShell.Views.Panels;

public partial class MenuPanel : UserControl
{
    public MenuPanel() => InitializeComponent();
}

public partial class AboutPanel : UserControl
{
    public AboutPanel() => InitializeComponent();
}

public partial class ConfirmPanel : UserControl
{
    public ConfirmPanel() => InitializeComponent();
}

public partial class CalendarPanel : UserControl
{
    public CalendarPanel() => InitializeComponent();

    private void Panel_Unloaded(object sender, System.Windows.RoutedEventArgs e) => (DataContext as ViewModels.CalendarViewModel)?.Detach();
}

public partial class WifiPanel : UserControl
{
    public WifiPanel() => InitializeComponent();
}

public partial class BluetoothPanel : UserControl
{
    public BluetoothPanel() => InitializeComponent();
}

public partial class SoundPanel : UserControl
{
    public SoundPanel() => InitializeComponent();
}

public partial class BrightnessPanel : UserControl
{
    public BrightnessPanel() => InitializeComponent();
}

public partial class BatteryPanel : UserControl
{
    public BatteryPanel() => InitializeComponent();
}

public partial class ControlCenterPanel : UserControl
{
    public ControlCenterPanel() => InitializeComponent();
}

public partial class NowPlayingPanel : UserControl
{
    public NowPlayingPanel() => InitializeComponent();
}
