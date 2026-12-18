using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SkylineShell.Interop;
using Microsoft.Win32;

namespace SkylineShell.Services;

/// <summary>
/// Who an app is, for grouping windows and matching them to pins: the AppUserModelID (explicit per window, from a
/// packaged process, or from a shortcut) and the executable path.
/// </summary>
internal static class AppIdentity
{
    private static readonly PropertyKey PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    private static readonly PropertyKey PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
    private static readonly PropertyKey PKEY_Link_Arguments = new(new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), 100);
    private static readonly PropertyKey PKEY_ItemNameDisplay = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);
    private static Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    public const string ExplorerAumid = "Microsoft.Windows.Explorer";
    public static readonly string ExplorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>Explicit AppUserModelID set on a window (Chromium profiles, Electron apps, Terminal), or null.</summary>
    public static string? WindowAumid(IntPtr hwnd)
    {
        if (SHGetPropertyStoreForWindow(hwnd, ref IID_IPropertyStore, out var store) != 0 || store is null) return null;
        try
        {
            return GetString(store, PKEY_AppUserModel_ID);
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>Target, arguments and AppUserModelID of a .lnk, plus its display name.</summary>
    public static (string? Target, string? Arguments, string? Aumid, string Name) ReadShortcut(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref IID_IPropertyStore, out var store) != 0 || store is null)
            return (null, null, null, name);
        try
        {
            return (GetString(store, PKEY_Link_TargetParsingPath), GetString(store, PKEY_Link_Arguments),
                GetString(store, PKEY_AppUserModel_ID), GetString(store, PKEY_ItemNameDisplay) is { Length: > 0 } display
                    ? Path.GetFileNameWithoutExtension(display) : name);
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>Display name of any shell item (shell:AppsFolder\AUMID for Store apps).</summary>
    public static string? DisplayName(string parsingName)
    {
        if (SHGetPropertyStoreFromParsingName(parsingName, IntPtr.Zero, 0, ref IID_IPropertyStore, out var store) != 0 || store is null)
            return null;
        try
        {
            return GetString(store, PKEY_ItemNameDisplay);
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>Builds a pin from a file dropped on the dock or a taskbar shortcut.</summary>
    public static DockPin PinFor(string path)
    {
        if (path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
        {
            string id = path["shell:AppsFolder\\".Length..];
            // Desktop apps in the Start menu have IDs like "{known-folder GUID}\Vendor\app.exe" or a full path:
            // match their windows by executable. Store apps and apps with an explicit ID match by AUMID.
            string? appExe = ResolveAppsFolderPath(id);
            return new DockPin
            {
                Path = path,
                Aumid = appExe != null ? null : id,
                Name = DisplayName(path) ?? id,
                ExePath = id.Equals(ExplorerAumid, StringComparison.OrdinalIgnoreCase) ? ExplorerPath : appExe,
            };
        }
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var (target, _, aumid, name) = ReadShortcut(path);
            // Taskbar shortcuts to explorer.exe mean File Explorer.
            if (aumid is null && target != null && target.Equals(ExplorerPath, StringComparison.OrdinalIgnoreCase)) aumid = ExplorerAumid;
            return new DockPin { Path = path, Name = name, Aumid = aumid, ExePath = target is { } t && t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : null };
        }
        bool exe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        return new DockPin
        {
            Path = path,
            Name = exe ? ActiveWindowService.FriendlyName(path) : Path.GetFileNameWithoutExtension(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path,
            ExePath = exe ? path : null,
            Aumid = exe && path.Equals(ExplorerPath, StringComparison.OrdinalIgnoreCase) ? ExplorerAumid : null,
        };
    }

    private static string? ResolveAppsFolderPath(string id)
    {
        string path = id;
        if (id.StartsWith('{') && id.IndexOf('}') is > 0 and var close && Guid.TryParse(id[1..close], out var folder))
        {
            if (SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out IntPtr root) != 0) return null;
            string? rootPath = Marshal.PtrToStringUni(root);
            Marshal.FreeCoTaskMem(root);
            path = rootPath + id[(close + 1)..];
        }
        return path.Length > 3 && path[1] == ':' && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private const string TaskbandKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";

    public static string TaskbarPinFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    /// <summary>The user's Windows taskbar pins in taskbar order, as dock pins.</summary>
    public static List<DockPin> ImportTaskbarPins() => ReadTaskbarPinPaths().Select(path =>
    {
        var pin = PinFor(path);
        pin.Origin = "Windows";
        return pin;
    }).ToList();

    /// <summary>
    /// Taskbar pins in order: a .lnk in "User Pinned\TaskBar" for desktop apps, shell:AppsFolder\AUMID for Store/UWP apps
    /// (they have no shortcut). The Taskband "Favorites" value is a sequence of [flag byte][uint32 length][ID list]
    /// records in taskbar order; each ID list resolves to the shortcut path or, for packaged apps, to the app's AUMID in
    /// the Applications folder. Shortcuts that are not (yet) in the blob are appended; if the blob cannot be parsed,
    /// the shortcuts plus AUMID strings found in it are used instead.
    /// </summary>
    public static List<string> ReadTaskbarPinPaths()
    {
        string folder = TaskbarPinFolder;
        var shortcuts = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.lnk").ToList() : [];
        byte[]? blob = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(TaskbandKey);
            blob = key?.GetValue("Favorites") as byte[];
        }
        catch (Exception ex)
        {
            Log.Error("Reading the taskbar pins failed", ex);
        }

        var result = new List<string>();
        if (blob != null && ParseFavorites(blob) is { } parsed)
        {
            foreach (var name in parsed)
            {
                string? path = name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? (File.Exists(name) ? name : null)
                    : !name.Contains(':') && !name.StartsWith('\\') ? "shell:AppsFolder\\" + name
                    : null;
                if (path != null && !result.Contains(path, StringComparer.OrdinalIgnoreCase)) result.Add(path);
            }
        }
        else if (blob != null)
        {
            // Fallback: shortcuts ordered by where their names appear, plus Store AUMIDs ("Publisher.App_hash!App").
            string text = Encoding.Unicode.GetString(blob) + "\n" + Encoding.Unicode.GetString(blob, 1, blob.Length - 1);
            var ordered = shortcuts.Select(l => (Position: text.IndexOf(Path.GetFileName(l), StringComparison.OrdinalIgnoreCase), Path: l))
                .Select(o => (Position: o.Position < 0 ? int.MaxValue : o.Position, o.Path)).ToList();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z0-9][\w.\-]*_[a-z0-9]{13}![\w.\-]+"))
                if (ShellIcons.Get("shell:AppsFolder\\" + m.Value, 16) != null) ordered.Add((m.Index, "shell:AppsFolder\\" + m.Value));
            result.AddRange(ordered.OrderBy(o => o.Position).Select(o => o.Path).Distinct(StringComparer.OrdinalIgnoreCase));
        }
        foreach (var lnk in shortcuts)
            if (!result.Contains(lnk, StringComparer.OrdinalIgnoreCase)) result.Add(lnk);
        return result;
    }

    /// <summary>Resolves the Favorites records to parsing names, or null when the blob does not have the expected shape.</summary>
    private static List<string>? ParseFavorites(byte[] blob)
    {
        var names = new List<string>();
        int pos = 0;
        while (pos + 5 <= blob.Length)
        {
            int length = BitConverter.ToInt32(blob, pos + 1);
            if (length < 2 || pos + 5 + length > blob.Length) return null;
            IntPtr pidl = Marshal.AllocHGlobal(length + 2);
            try
            {
                Marshal.Copy(blob, pos + 5, pidl, length);
                Marshal.WriteInt16(pidl, length, 0);
                if (SHGetNameFromIDList(pidl, 0x80028000 /* SIGDN_DESKTOPABSOLUTEPARSING */, out IntPtr name) == 0)
                {
                    string? text = Marshal.PtrToStringUni(name);
                    Marshal.FreeCoTaskMem(name);
                    if (!string.IsNullOrEmpty(text)) names.Add(text);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pidl);
            }
            pos += 5 + length;
        }
        return names;
    }

    /// <summary>Same app: the same AppUserModelID, else the same executable, else the same launch path (never the name).</summary>
    public static bool SameApp(DockPin a, DockPin b)
    {
        if (a.Aumid != null && b.Aumid != null) return a.Aumid.Equals(b.Aumid, StringComparison.OrdinalIgnoreCase);
        if (a.ExePath != null && b.ExePath != null) return a.ExePath.Equals(b.ExePath, StringComparison.OrdinalIgnoreCase);
        return a.Path.Equals(b.Path, StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetString(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var value) != 0) return null;
        try
        {
            const ushort VT_LPWSTR = 31, VT_BSTR = 8;
            return value.VarType is VT_LPWSTR or VT_BSTR && value.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.Pointer) : null;
        }
        finally
        {
            CoreAudio.PropVariantClear(ref value);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore? store);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid riid, out IPropertyStore? store);
}
