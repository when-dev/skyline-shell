using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace SkylineShell.Services;

/// <summary>
/// What is being dragged onto the dock, from any source: CF_HDROP (Explorer, desktop), "Shell IDList Array" (Start menu,
/// including Store/UWP apps as shell:AppsFolder\AUMID items) and "FileGroupDescriptorW" virtual files (a link dragged
/// from a browser becomes a .url pin).
/// </summary>
internal sealed class DockDropData
{
    private const string AppsFolderPrefix = "::{4234D49B-0245-4DF3-B780-3893943456E1}\\";

    /// <summary>Things that become pins: apps (exe, lnk, url, appref-ms), folders and shell:AppsFolder items.</summary>
    public List<string> Pinnables { get; } = [];

    /// <summary>Real file-system paths (files and folders), used for "open with" and the Recycle Bin.</summary>
    public List<string> Paths { get; } = [];

    /// <summary>Some of the paths are documents (anything that is not an app or a folder).</summary>
    public bool HasDocuments => Paths.Any(p => !IsPinnable(p));

    public bool IsEmpty => Pinnables.Count == 0 && Paths.Count == 0;

    public static bool IsPinnable(string path) =>
        path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" or ".url" or ".appref-ms" ||
        Directory.Exists(path);

    /// <summary>Parses the drag data; with <paramref name="materialize"/> virtual files are written out (on drop only).</summary>
    public static DockDropData From(IDataObject data, bool materialize)
    {
        var result = new DockDropData();
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
                foreach (var file in files) result.Add(file);

            if (result.IsEmpty && data.GetDataPresent("Shell IDList Array") && data.GetData("Shell IDList Array") is MemoryStream ids)
                foreach (var name in ParseIdList(ids.ToArray())) result.Add(name);

            if (result.IsEmpty && data.GetDataPresent("FileGroupDescriptorW") && data.GetData("FileGroupDescriptorW") is MemoryStream descriptor)
            {
                string? name = FirstVirtualFileName(descriptor.ToArray());
                if (name != null && Path.GetExtension(name).ToLowerInvariant() is ".url" or ".lnk")
                {
                    if (!materialize) result.Pinnables.Add(name);
                    else if (data.GetData("FileContents") is MemoryStream contents && Materialize(name, contents.ToArray()) is { } saved)
                        result.Add(saved);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Dock: reading the dragged data failed", ex);
        }
        return result;
    }

    private void Add(string item)
    {
        if (item.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
        {
            Pinnables.Add(item);
            return;
        }
        Paths.Add(item);
        if (IsPinnable(item)) Pinnables.Add(item);
    }

    /// <summary>CIDA: count, offsets (parent first), then the ID lists. Returns file paths or shell:AppsFolder\ids.</summary>
    private static List<string> ParseIdList(byte[] bytes)
    {
        var names = new List<string>();
        uint count = BitConverter.ToUInt32(bytes, 0);
        if (count == 0 || count > 256) return names;
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            IntPtr parent = buffer + (int)BitConverter.ToUInt32(bytes, 4);
            for (int i = 1; i <= count; i++)
            {
                IntPtr child = buffer + (int)BitConverter.ToUInt32(bytes, 4 + 4 * i);
                IntPtr full = ILCombine(parent, child);
                if (full == IntPtr.Zero) continue;
                try
                {
                    string? name = NameOf(full);
                    if (name != null) names.Add(name);
                }
                finally
                {
                    ILFree(full);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return names;
    }

    private static string? NameOf(IntPtr pidl)
    {
        const uint SIGDN_FILESYSPATH = 0x80058000, SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
        if (SHGetNameFromIDList(pidl, SIGDN_FILESYSPATH, out IntPtr path) == 0)
        {
            string? text = Marshal.PtrToStringUni(path);
            Marshal.FreeCoTaskMem(path);
            if (!string.IsNullOrEmpty(text)) return text;
        }
        if (SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr parsing) != 0) return null;
        string? parsed = Marshal.PtrToStringUni(parsing);
        Marshal.FreeCoTaskMem(parsing);
        if (parsed is null) return null;
        // Start menu entries live in the Applications folder: keep their app ID (Store AUMID or desktop app ID).
        if (parsed.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)) return "shell:AppsFolder\\" + parsed[AppsFolderPrefix.Length..];
        if (parsed.StartsWith("shell:::{4234D49B-0245-4DF3-B780-3893943456E1}\\", StringComparison.OrdinalIgnoreCase))
            return "shell:AppsFolder\\" + parsed[(parsed.IndexOf('\\') + 1)..];
        // Applications-folder items usually report just their app ID ("Publisher.App_hash!App", "Chrome",
        // "{known folder}\app.exe"): accept it when shell:AppsFolder\<id> resolves to an item.
        if (!parsed.StartsWith("::", StringComparison.Ordinal) && !(parsed.Length > 2 && parsed[1] == ':'))
        {
            string candidate = "shell:AppsFolder\\" + parsed;
            if (SHParseDisplayName(candidate, IntPtr.Zero, out IntPtr check, 0, out _) == 0)
            {
                ILFree(check);
                return candidate;
            }
        }
        return null;
    }

    /// <summary>FILEGROUPDESCRIPTORW: count, then 592-byte FILEDESCRIPTORW records with the name at offset 72.</summary>
    private static string? FirstVirtualFileName(byte[] bytes)
    {
        if (bytes.Length < 4 + 592 || BitConverter.ToUInt32(bytes, 0) == 0) return null;
        string name = Encoding.Unicode.GetString(bytes, 4 + 72, 520);
        int end = name.IndexOf('\0');
        name = end >= 0 ? name[..end] : name;
        return name.Length > 0 ? Path.GetFileName(name) : null;
    }

    private static string? Materialize(string name, byte[] contents)
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkylineShell", "Pins");
            Directory.CreateDirectory(folder);
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, contents);
            return path;
        }
        catch (Exception ex)
        {
            Log.Error("Dock: saving a dropped link failed", ex);
            return null;
        }
    }

    // ---------------- open with ----------------

    /// <summary>Opens files with an app: an executable gets them as arguments, a Store app is activated for them.</summary>
    public static void OpenWith(string? exePath, string? aumid, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        try
        {
            if (exePath != null && exePath.Equals(AppIdentity.ExplorerPath, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var file in files) SystemActions.Open(file); // File Explorer: open with the default app / folder
                return;
            }
            if (exePath != null && File.Exists(exePath))
            {
                string arguments = string.Join(" ", files.Select(f => "\"" + f + "\""));
                ShellLauncher.Open(exePath, arguments); // through Explorer when elevated, like every other launch
                Log.Trace($"Dock: opened {files.Count} file(s) with {exePath}");
                return;
            }
            if (aumid != null)
            {
                ActivateForFiles(aumid, files);
                Log.Trace($"Dock: activated {aumid} for {files.Count} file(s)");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Dock: opening the dropped files failed", ex);
        }
    }

    private static void ActivateForFiles(string aumid, IReadOnlyList<string> files)
    {
        var pidls = new IntPtr[files.Count];
        try
        {
            for (int i = 0; i < files.Count; i++)
                if (SHParseDisplayName(files[i], IntPtr.Zero, out pidls[i], 0, out _) != 0) return;
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var array) != 0) return;
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            manager.ActivateForFile(aumid, array, "open", out _);
        }
        finally
        {
            foreach (var pidl in pidls)
                if (pidl != IntPtr.Zero) ILFree(pidl);
        }
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager;

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
        int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.Interface)] object itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr parent, IntPtr child);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr pidl, uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint count, IntPtr[] pidls, [MarshalAs(UnmanagedType.Interface)] out object array);
}
