using System.Runtime.InteropServices;
using System.Windows.Automation;
using static SkylineShell.Interop.NativeMethods;

namespace SkylineShell.Services;

internal sealed record MenuItemData(
    string Text,
    string? Shortcut,
    bool IsSeparator,
    bool Enabled,
    bool Checked,
    uint Id,
    IReadOnlyList<MenuItemData>? Children);

/// <summary>
/// Reads and invokes an application's real menus: Win32 HMENU menu bars first, then UI Automation
/// MenuBars (WinForms, WPF, WinUI/XAML apps such as Notepad). Chromium/Electron and Firefox draw
/// their own menus and are skipped (querying their UIA tree is expensive and turns on their accessibility mode).
/// </summary>
internal static class MenuReader
{
    private static readonly TimeSpan AutomationTimeout = TimeSpan.FromMilliseconds(700);
    private static readonly string[] SkippedClassPrefixes =
        ["Chrome_WidgetWin", "MozillaWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "ConsoleWindowClass", "Progman", "WorkerW"];

    // ---------------- Win32 ----------------

    public static List<string>? GetWin32Titles(IntPtr hwnd, out IntPtr menu)
    {
        menu = GetMenu(hwnd);
        if (menu == IntPtr.Zero || !IsMenu(menu)) return null;
        int count = GetMenuItemCount(menu);
        if (count <= 0) return null;
        var titles = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var item = ReadItem(menu, i);
            titles.Add(item is { IsSeparator: false } ? item.Text : "");
        }
        return titles.Any(t => t.Length > 0) ? titles : null;
    }

    /// <summary>Reads the popup at <paramref name="index"/> of the menu bar, letting the app refresh its state first.</summary>
    public static List<MenuItemData> ReadWin32Popup(IntPtr hwnd, IntPtr menu, int index)
    {
        var popup = GetSubMenu(menu, index);
        return popup == IntPtr.Zero ? [] : ReadPopup(hwnd, popup, index, depth: 0);
    }

    private static List<MenuItemData> ReadPopup(IntPtr hwnd, IntPtr popup, int index, int depth)
    {
        // Apps enable/disable/check items in WM_INITMENUPOPUP, exactly as when the user opens the menu.
        SendMessageTimeout(hwnd, WM_INITMENUPOPUP, popup, new IntPtr(index), SMTO_ABORTIFHUNG, 200, out _);
        var items = new List<MenuItemData>();
        int count = GetMenuItemCount(popup);
        for (int i = 0; i < count; i++)
        {
            var item = ReadItem(popup, i);
            if (item is null) continue;
            if (item.Children is null && GetSubMenu(popup, i) is var sub && sub != IntPtr.Zero && depth < 2)
                item = item with { Children = ReadPopup(hwnd, sub, i, depth + 1) };
            items.Add(item);
        }
        return items;
    }

    private static MenuItemData? ReadItem(IntPtr menu, int position)
    {
        var info = new MENUITEMINFO
        {
            cbSize = (uint)Marshal.SizeOf<MENUITEMINFO>(),
            fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU | MIIM_STRING,
        };
        if (!GetMenuItemInfo(menu, (uint)position, true, ref info)) return null;
        if ((info.fType & MFT_SEPARATOR) != 0) return new MenuItemData("", null, true, false, false, 0, null);
        if ((info.fType & MFT_OWNERDRAW) != 0 || info.cch == 0) return null; // no readable text

        info.cch++;
        IntPtr buffer = Marshal.AllocHGlobal((int)info.cch * 2);
        try
        {
            info.dwTypeData = buffer;
            info.fMask = MIIM_STRING;
            if (!GetMenuItemInfo(menu, (uint)position, true, ref info)) return null;
            string raw = Marshal.PtrToStringUni(buffer) ?? "";
            var (text, shortcut) = SplitLabel(raw);
            return new MenuItemData(text, shortcut, false, (info.fState & MFS_DISABLED) == 0, (info.fState & MFS_CHECKED) != 0, info.wID, null);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static void InvokeWin32(IntPtr hwnd, uint id) => PostMessage(hwnd, WM_COMMAND, new IntPtr(id), IntPtr.Zero);

    /// <summary>"&amp;Open...\tCtrl+O" → ("Open…", "Ctrl+O").</summary>
    internal static (string Text, string? Shortcut) SplitLabel(string raw)
    {
        int tab = raw.IndexOf('\t');
        string text = tab >= 0 ? raw[..tab] : raw;
        string? shortcut = tab >= 0 ? raw[(tab + 1)..].Trim() : null;
        text = text.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Replace("...", "…").Trim();
        return (text, string.IsNullOrEmpty(shortcut) ? null : shortcut);
    }

    // ---------------- UI Automation ----------------

    public static bool CanUseAutomation(string windowClass) =>
        !SkippedClassPrefixes.Any(p => windowClass.StartsWith(p, StringComparison.Ordinal));

    /// <summary>Top-level menu names of an automation MenuBar, or null. Runs off the UI thread with a timeout.</summary>
    public static Task<List<string>?> GetAutomationTitlesAsync(IntPtr hwnd) => RunAutomation(() =>
    {
        var bar = FindMenuBar(hwnd);
        if (bar is null) return null;
        // The window's system menu ("System") is exposed like a menu bar too; it is not an app menu.
        var titles = Children(bar).Where(e => e.Current.ControlType == ControlType.MenuItem).Select(e => e.Current.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n) && n != "System").ToList();
        return titles.Count > 0 ? titles : null;
    });

    /// <summary>Opens the app's menu, reads its items and closes it again. The app must be in the foreground.</summary>
    public static Task<List<MenuItemData>?> ReadAutomationMenuAsync(IntPtr hwnd, string title) => RunAutomation(() =>
    {
        var root = AutomationElement.FromHandle(hwnd);
        var top = FindTopItem(hwnd, title);
        if (top is null) return null;
        if (!top.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p) || p is not ExpandCollapsePattern expander) return null;
        expander.Expand();
        try
        {
            var menu = WaitForMenu(root, top);
            if (menu is null) return null;
            var items = new List<MenuItemData>();
            foreach (var child in Children(menu))
            {
                var type = child.Current.ControlType;
                if (type == ControlType.Separator)
                {
                    items.Add(new MenuItemData("", null, true, false, false, 0, null));
                    continue;
                }
                if (type != ControlType.MenuItem || string.IsNullOrEmpty(child.Current.Name)) continue;
                // Nested submenus would need the flyout to stay open while ours is shown; leave them out rather than fake them.
                if (child.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _) && !child.TryGetCurrentPattern(InvokePattern.Pattern, out _)) continue;
                bool isChecked = child.TryGetCurrentPattern(TogglePattern.Pattern, out var t) && ((TogglePattern)t).Current.ToggleState == ToggleState.On;
                string? key = child.Current.AcceleratorKey;
                items.Add(new MenuItemData(child.Current.Name, string.IsNullOrEmpty(key) ? null : key, false, child.Current.IsEnabled, isChecked, 0, null));
            }
            return TrimSeparators(items);
        }
        finally
        {
            try { expander.Collapse(); } catch { }
        }
    });

    /// <summary>Opens the app's menu and invokes the named item.</summary>
    public static Task<List<MenuItemData>?> InvokeAutomationAsync(IntPtr hwnd, string title, string item) => RunAutomation<List<MenuItemData>>(() =>
    {
        var root = AutomationElement.FromHandle(hwnd);
        var top = FindTopItem(hwnd, title);
        if (top is null || !top.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var p)) return null;
        ((ExpandCollapsePattern)p).Expand();
        var menu = WaitForMenu(root, top);
        var target = menu is null ? null : Children(menu).FirstOrDefault(e => e.Current.Name == item);
        if (target?.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke) == true) ((InvokePattern)invoke).Invoke();
        else if (target?.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) == true) ((TogglePattern)toggle).Toggle();
        else try { ((ExpandCollapsePattern)p).Collapse(); } catch { }
        return [];
    });

    private static AutomationElement? FindTopItem(IntPtr hwnd, string title)
    {
        var bar = FindMenuBar(hwnd);
        return bar is null ? null : Children(bar).FirstOrDefault(e => e.Current.Name == title);
    }

    /// <summary>Breadth-first, bounded search (depth 5, 150 nodes) for a non-system MenuBar.</summary>
    private static AutomationElement? FindMenuBar(IntPtr hwnd)
    {
        var root = AutomationElement.FromHandle(hwnd);
        var queue = new Queue<(AutomationElement Element, int Depth)>();
        queue.Enqueue((root, 0));
        int visited = 0;
        while (queue.Count > 0 && visited++ < 150)
        {
            var (element, depth) = queue.Dequeue();
            if (element.Current.ControlType == ControlType.MenuBar && !IsSystemMenuBar(element))
                return element;
            if (depth >= 5) continue;
            foreach (var child in Children(element)) queue.Enqueue((child, depth + 1));
        }
        return null;
    }

    private static bool IsSystemMenuBar(AutomationElement bar)
    {
        if (bar.Current.AutomationId == "SystemMenuBar" || bar.Current.Name.Contains("System", StringComparison.OrdinalIgnoreCase)) return true;
        var items = Children(bar).Take(3).Select(e => e.Current.Name).ToList();
        return items.Count == 1 && items[0] == "System";
    }

    private static AutomationElement? WaitForMenu(AutomationElement root, AutomationElement top)
    {
        var condition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu);
        for (int i = 0; i < 8; i++)
        {
            var menu = top.FindFirst(TreeScope.Children, condition) ?? root.FindFirst(TreeScope.Descendants, condition);
            if (menu != null) return menu;
            Thread.Sleep(40);
        }
        return null;
    }

    private static IEnumerable<AutomationElement> Children(AutomationElement element)
    {
        var walker = TreeWalker.ControlViewWalker;
        for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
            yield return child;
    }

    private static List<MenuItemData> TrimSeparators(List<MenuItemData> items)
    {
        var result = new List<MenuItemData>();
        foreach (var item in items)
        {
            if (item.IsSeparator && (result.Count == 0 || result[^1].IsSeparator)) continue;
            result.Add(item);
        }
        if (result.Count > 0 && result[^1].IsSeparator) result.RemoveAt(result.Count - 1);
        return result;
    }

    private static async Task<T?> RunAutomation<T>(Func<T?> work) where T : class
    {
        try
        {
            return await Task.Run(work).WaitAsync(AutomationTimeout);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return null;
        }
    }
}
