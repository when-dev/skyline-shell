using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;

namespace SkylineShell.ViewModels;

public sealed class BrightnessViewModel : ObservableObject
{
    private readonly BrightnessService _brightness = App.Brightness;
    private double _value;
    private bool _loaded;

    public BrightnessViewModel()
    {
        SettingsCommand = new RelayCommand(() =>
        {
            PanelHost.Instance.Close();
            SystemActions.OpenSettings("display");
        });
        _ = LoadAsync();
    }

    /// <summary>0–100.</summary>
    public double Value
    {
        get => _value;
        set
        {
            if (Set(ref _value, value) && _loaded) _brightness.Set((int)Math.Round(value));
        }
    }

    public ICommand SettingsCommand { get; }

    private async Task LoadAsync()
    {
        if (await _brightness.GetAsync() is int current) Value = current;
        _loaded = true;
    }
}
