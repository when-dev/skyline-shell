using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;

namespace SkylineShell.ViewModels;

public sealed class BatteryViewModel : ObservableObject, IDisposable
{
    private readonly BatteryService _battery = App.Battery;
    private PowerMode _mode;
    private string _timeText = "";

    public BatteryViewModel()
    {
        SettingsCommand = new RelayCommand(() =>
        {
            PanelHost.Instance.Close();
            SystemActions.OpenSettings("batterysaver");
        });
        _mode = BatteryService.GetPowerMode();
        _battery.Changed += OnChanged;
        _battery.Refresh();
        _ = LoadChargeEstimateAsync();
    }

    public int Percent => _battery.Percent;
    public string PercentText => $"{_battery.Percent}%";
    public string Glyph => BarViewModel.BatteryGlyphFor(_battery);

    public string SourceText => _battery.PluggedIn ? "Power Adapter" : "Battery";

    public string StateText => _battery switch
    {
        { Charging: true } => "Charging",
        { PluggedIn: true, Percent: >= 99 } => "Fully charged",
        { PluggedIn: true } => "Plugged in, not charging",
        { Saver: true } => "Battery saver on",
        _ => "On battery",
    };

    public string TimeText
    {
        get => _timeText;
        private set => Set(ref _timeText, value);
    }

    public bool PowerModeAvailable => _mode != PowerMode.Unknown;

    public bool IsEfficiency
    {
        get => _mode == PowerMode.BestEfficiency;
        set { if (value) SetMode(PowerMode.BestEfficiency); }
    }

    public bool IsBalanced
    {
        get => _mode == PowerMode.Balanced;
        set { if (value) SetMode(PowerMode.Balanced); }
    }

    public bool IsPerformance
    {
        get => _mode == PowerMode.BestPerformance;
        set { if (value) SetMode(PowerMode.BestPerformance); }
    }

    public ICommand SettingsCommand { get; }

    private void SetMode(PowerMode mode)
    {
        if (BatteryService.SetPowerMode(mode)) _mode = mode;
        else _mode = BatteryService.GetPowerMode();
        OnPropertyChanged(nameof(IsEfficiency));
        OnPropertyChanged(nameof(IsBalanced));
        OnPropertyChanged(nameof(IsPerformance));
    }

    private void OnChanged()
    {
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(StateText));
        UpdateDischargeTime();
    }

    private void UpdateDischargeTime()
    {
        if (_battery.PluggedIn) return; // the charge estimate is computed separately
        TimeText = _battery.SecondsRemaining > 0
            ? $"{FormatDuration(TimeSpan.FromSeconds(_battery.SecondsRemaining))} remaining"
            : "Estimating time remaining…";
    }

    /// <summary>Windows only reports discharge time; estimate time-to-full from the aggregate battery report.</summary>
    private async Task LoadChargeEstimateAsync()
    {
        UpdateDischargeTime();
        if (!_battery.PluggedIn) return;
        TimeText = "";
        try
        {
            var report = await Task.Run(() => Windows.Devices.Power.Battery.AggregateBattery.GetReport());
            if (_battery.Charging &&
                report.ChargeRateInMilliwatts is int rate && rate > 0 &&
                report.FullChargeCapacityInMilliwattHours is int full &&
                report.RemainingCapacityInMilliwattHours is int remaining && full > remaining)
            {
                TimeText = $"{FormatDuration(TimeSpan.FromHours((full - remaining) / (double)rate))} until full";
            }
        }
        catch (Exception ex)
        {
            Log.Error("Reading the battery report failed", ex);
        }
    }

    private static string FormatDuration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, t.Minutes)} min";

    public void Dispose() => _battery.Changed -= OnChanged;
}
