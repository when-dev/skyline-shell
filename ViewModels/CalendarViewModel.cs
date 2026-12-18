using System.Globalization;
using System.Windows.Input;
using SkylineShell.Services;
using SkylineShell.Views;
using Microsoft.Win32;

namespace SkylineShell.ViewModels;

public sealed record CalendarDay(int Day, bool IsCurrentMonth, bool IsToday);

public sealed class CalendarViewModel : ObservableObject
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private readonly DayOfWeek _firstDay = ReadFirstDayOfWeek();
    private DateTime _month;
    private IReadOnlyList<CalendarDay> _days = [];

    public CalendarViewModel()
    {
        var today = DateTime.Today;
        _month = new DateTime(today.Year, today.Month, 1);
        WeekDays = Enumerable.Range(0, 7)
            .Select(i => Culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)_firstDay + i) % 7))[..1])
            .ToArray();
        PreviousCommand = new RelayCommand(() => ShowMonth(_month.AddMonths(-1)));
        NextCommand = new RelayCommand(() => ShowMonth(_month.AddMonths(1)));
        TodayCommand = new RelayCommand(() => ShowMonth(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)));
        Notifications = App.Notifications?.Recent ?? [];
        Notifications.CollectionChanged += OnNotificationsChanged;
        OpenNotificationCommand = new RelayCommand(p =>
        {
            if (p is not AppNotification item) return;
            PanelHost.Instance.Close();
            NotificationService.OpenApp(item);
            App.Notifications?.Remove(item);
        });
        RemoveNotificationCommand = new RelayCommand(p =>
        {
            if (p is AppNotification item) App.Notifications?.Remove(item);
        });
        ClearNotificationsCommand = new RelayCommand(() => App.Notifications?.ClearAll());
        SettingsCommand = new RelayCommand(() =>
        {
            PanelHost.Instance.Close();
            SystemActions.OpenSettings("dateandtime");
        });
        Build();
    }

    /// <summary>Recent notifications from every app (newest first), above the calendar like macOS.</summary>
    public System.Collections.ObjectModel.ObservableCollection<AppNotification> Notifications { get; }
    public bool HasNotifications => Notifications.Count > 0;
    public ICommand OpenNotificationCommand { get; }
    public ICommand RemoveNotificationCommand { get; }
    public ICommand ClearNotificationsCommand { get; }

    private void OnNotificationsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(HasNotifications));

    /// <summary>The panel closed: stop listening to the shared list.</summary>
    public void Detach() => Notifications.CollectionChanged -= OnNotificationsChanged;

    public string TodayLong { get; } = DateTime.Today.ToString("dddd, d MMMM yyyy", Culture);

    public string MonthTitle => _month.ToString("MMMM yyyy", Culture);

    public IReadOnlyList<string> WeekDays { get; }

    public IReadOnlyList<CalendarDay> Days
    {
        get => _days;
        private set => Set(ref _days, value);
    }

    public ICommand PreviousCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand TodayCommand { get; }
    public ICommand SettingsCommand { get; }

    private void ShowMonth(DateTime month)
    {
        _month = month;
        OnPropertyChanged(nameof(MonthTitle));
        Build();
    }

    private void Build()
    {
        var today = DateTime.Today;
        int offset = ((int)_month.DayOfWeek - (int)_firstDay + 7) % 7;
        var start = _month.AddDays(-offset);
        var days = new CalendarDay[42];
        for (int i = 0; i < days.Length; i++)
        {
            var d = start.AddDays(i);
            days[i] = new CalendarDay(d.Day, d.Month == _month.Month, d == today);
        }
        Days = days;
    }

    /// <summary>Honours the "first day of week" regional setting (0 = Monday … 6 = Sunday).</summary>
    private static DayOfWeek ReadFirstDayOfWeek()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\International");
            if (key?.GetValue("iFirstDayOfWeek") is string s && int.TryParse(s, out int v) && v is >= 0 and <= 6)
                return (DayOfWeek)((v + 1) % 7);
        }
        catch
        {
            // Fall through to Monday.
        }
        return DayOfWeek.Monday;
    }
}
