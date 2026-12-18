using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media;
using SkylineShell.Interop;
using SkylineShell.Services;
using SkylineShell.Views;
using Microsoft.Win32;

namespace SkylineShell.ViewModels;

public sealed record AboutRow(string Label, string Value);

/// <summary>"About {App}" (version info of the exe) and "About This PC".</summary>
public sealed class AboutViewModel
{
    public ImageSource? Icon { get; init; }
    public bool ShowLogo => Icon is null;
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public IReadOnlyList<AboutRow> Rows { get; init; } = [];
    public string ActionText { get; init; } = "";
    public ICommand ActionCommand { get; init; } = new RelayCommand(() => { });
    public ICommand CloseCommand { get; } = new RelayCommand(PanelHost.Instance.Close);

    public static AboutViewModel ForApp(string name, string exe)
    {
        var info = FileVersionInfo.GetVersionInfo(exe);
        var rows = new List<AboutRow>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) rows.Add(new AboutRow(label, value.Trim()));
        }
        Add("Product", info.ProductName);
        Add("Description", info.FileDescription);
        Add("Version", info.ProductVersion ?? info.FileVersion);
        if (info.FileVersion != info.ProductVersion) Add("File version", info.FileVersion);
        Add("Company", info.CompanyName);
        Add("Copyright", info.LegalCopyright);
        Add("Location", exe);
        return new AboutViewModel
        {
            Icon = ShellIcons.Get(exe, 64),
            Title = name,
            Subtitle = string.IsNullOrWhiteSpace(info.ProductVersion) ? System.IO.Path.GetFileName(exe) : $"Version {info.ProductVersion}",
            Rows = rows,
            ActionText = "Show in File Explorer",
            ActionCommand = new RelayCommand(() =>
            {
                PanelHost.Instance.Close();
                SystemActions.Open("explorer.exe", $"/select,\"{exe}\"");
            }),
        };
    }

    public static AboutViewModel ForPc()
    {
        using var nt = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string product = nt?.GetValue("ProductName") as string ?? "Windows";
        string build = nt?.GetValue("CurrentBuild") as string ?? Environment.OSVersion.Version.Build.ToString();
        if (int.TryParse(build, out int b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
        string display = nt?.GetValue("DisplayVersion") as string ?? "";
        string ubr = nt?.GetValue("UBR") is int u ? "." + u : "";

        using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        string cpu = (cpuKey?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Unknown";
        using var gpuKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
        string? gpu = gpuKey?.GetValue("DriverDesc") as string;

        var memory = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        NativeMethods.GlobalMemoryStatusEx(ref memory);
        var uptime = TimeSpan.FromMilliseconds(NativeMethods.GetTickCount64());

        var rows = new List<AboutRow>
        {
            new("Name", Environment.MachineName),
            new("Processor", $"{cpu} ({Environment.ProcessorCount} threads)"),
        };
        if (!string.IsNullOrWhiteSpace(gpu)) rows.Add(new AboutRow("Graphics", gpu));
        rows.Add(new AboutRow("Memory", $"{memory.ullTotalPhys / (1024.0 * 1024 * 1024):0.#} GB ({memory.dwMemoryLoad}% in use)"));
        rows.Add(new AboutRow("Windows", $"{product} {display}".Trim()));
        rows.Add(new AboutRow("Build", build + ubr));
        rows.Add(new AboutRow("Uptime", uptime.TotalDays >= 1
            ? $"{(int)uptime.TotalDays} d {uptime.Hours} h {uptime.Minutes} min"
            : $"{uptime.Hours} h {uptime.Minutes} min"));

        return new AboutViewModel
        {
            Title = product,
            Subtitle = string.IsNullOrEmpty(display) ? $"Build {build}{ubr}" : $"Version {display} (Build {build}{ubr})",
            Rows = rows,
            ActionText = "More Info…",
            ActionCommand = new RelayCommand(() =>
            {
                PanelHost.Instance.Close();
                SystemActions.OpenSettings("about");
            }),
        };
    }
}
