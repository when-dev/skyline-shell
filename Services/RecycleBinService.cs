using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SkylineShell.Services;

/// <summary>
/// Recycle Bin state for the dock: empty/full icon, open, empty (with the system confirmation), properties, and
/// "move to Recycle Bin" with undo. Event driven: SHChangeNotifyRegister on the Recycle Bin (and the desktop for
/// SHCNE_UPDATEIMAGE, which the shell sends when the bin's icon flips); the state is re-read once per burst.
/// </summary>
internal sealed class RecycleBinService : IDisposable
{
    private const int CSIDL_BITBUCKET = 0x000A;
    private const int SHCNRF_InterruptLevel = 0x0001, SHCNRF_ShellLevel = 0x0002;
    private const int SHCNE_ALLEVENTS = 0x7FFFFFFF, SHCNE_UPDATEIMAGE = 0x00008000, SHCNE_UPDATEDIR = 0x00001000;
    private const uint SIID_RECYCLER = 31, SIID_RECYCLERFULL = 32, SHGSI_ICONLOCATION = 0;
    public const string ParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private HwndSource? _source;
    private uint _notifyId, _desktopNotifyId;
    private IntPtr _binPidl, _desktopPidl;
    private ImageSource? _emptyIcon, _fullIcon;

    public RecycleBinService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Refresh();
        };
    }

    public bool IsFull { get; private set; }

    public ImageSource? Icon => IsFull ? _fullIcon ??= StockIcon(SIID_RECYCLERFULL) : _emptyIcon ??= StockIcon(SIID_RECYCLER);

    /// <summary>Full/empty changed.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (_source != null) return;
        _source = new HwndSource(new HwndSourceParameters("SkylineShellRecycleBin")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x00000080,
        });
        _source.AddHook(WndProc);
        SHGetSpecialFolderLocation(IntPtr.Zero, CSIDL_BITBUCKET, out _binPidl);
        SHGetSpecialFolderLocation(IntPtr.Zero, 0 /* CSIDL_DESKTOP */, out _desktopPidl);
        // One entry per registration: the entry struct's packing differs between SDK headers, so never pass an array.
        _notifyId = Register(_binPidl, recursive: true);
        _desktopNotifyId = Register(_desktopPidl, recursive: false); // SHCNE_UPDATEIMAGE / UPDATEDIR for the bin's icon
        if (_notifyId == 0) Log.Info("Recycle Bin: change notifications unavailable");
        Refresh();
    }

    private uint Register(IntPtr pidl, bool recursive)
    {
        if (pidl == IntPtr.Zero || _source is null) return 0;
        var entry = new SHChangeNotifyEntry { pidl = pidl, fRecursive = recursive };
        return SHChangeNotifyRegister(_source.Handle, SHCNRF_InterruptLevel | SHCNRF_ShellLevel, SHCNE_ALLEVENTS, NotifyMessage, 1, ref entry);
    }

    private const int NotifyMessage = 0x0400 + 0x2A1; // WM_USER + n

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NotifyMessage)
        {
            handled = true;
            if (!_debounce.IsEnabled)
            {
                Log.Trace("Recycle Bin: change notification");
                _debounce.Start();
            }
        }
        return IntPtr.Zero;
    }

    private void Refresh()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        bool full = SHQueryRecycleBin(null, ref info) == 0 && info.i64NumItems > 0;
        if (full == IsFull) return;
        IsFull = full;
        Log.Trace($"Recycle Bin: {(full ? "full" : "empty")}");
        Changed?.Invoke();
    }

    public static void Open() => SystemActions.Open("explorer.exe", "shell:RecycleBinFolder");

    /// <summary>Empties the Recycle Bin; Windows asks for confirmation first.</summary>
    public static void Empty(IntPtr owner)
    {
        int hr = SHEmptyRecycleBin(owner, null, 0);
        Log.Info($"Recycle Bin: empty requested (0x{hr:X})");
    }

    public void ShowProperties()
    {
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
            lpVerb = "properties",
            lpIDList = _binPidl,
            nShow = 1,
        };
        ShellExecuteEx(ref info);
    }

    /// <summary>Moves files and folders to the Recycle Bin (undoable from Explorer).</summary>
    public static bool MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return false;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = string.Join("\0", paths) + "\0\0",
            fFlags = 0x0040, // FOF_ALLOWUNDO (Windows shows its own confirmation and progress as usual)
        };
        int result = SHFileOperation(ref op);
        Log.Info($"Recycle Bin: moved {paths.Count} item(s) to the Recycle Bin (result {result}, aborted {op.fAnyOperationsAborted})");
        return result == 0 && !op.fAnyOperationsAborted;
    }

    private static ImageSource? StockIcon(uint id)
    {
        var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
        if (SHGetStockIconInfo(id, SHGSI_ICONLOCATION, ref info) != 0) return null;
        // 128 px from the icon's own resource, so it stays sharp at any dock size and DPI.
        if (SHDefExtractIcon(info.szPath, info.iIcon, 0, out IntPtr large, out IntPtr small, 128 | (16 << 16)) != 0 || large == IntPtr.Zero)
            return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(large, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DestroyIcon(large);
            if (small != IntPtr.Zero) DestroyIcon(small);
        }
    }

    public void Dispose()
    {
        if (_notifyId != 0) SHChangeNotifyDeregister(_notifyId);
        if (_desktopNotifyId != 0) SHChangeNotifyDeregister(_desktopNotifyId);
        _notifyId = _desktopNotifyId = 0;
        _source?.Dispose();
        _source = null;
        if (_binPidl != IntPtr.Zero) Marshal.FreeCoTaskMem(_binPidl);
        if (_desktopPidl != IntPtr.Zero) Marshal.FreeCoTaskMem(_desktopPidl);
        _binPidl = _desktopPidl = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHChangeNotifyEntry
    {
        public IntPtr pidl;
        [MarshalAs(UnmanagedType.Bool)] public bool fRecursive;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIconOrMonitor;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetSpecialFolderLocation(IntPtr owner, int folder, out IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern uint SHChangeNotifyRegister(IntPtr hwnd, int sources, int events, int message, int count, ref SHChangeNotifyEntry entry);

    [DllImport("shell32.dll")]
    private static extern bool SHChangeNotifyDeregister(uint id);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll")]
    private static extern int SHGetStockIconInfo(uint id, uint flags, ref SHSTOCKICONINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string iconFile, int index, uint flags, out IntPtr large, out IntPtr small, uint sizes);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
