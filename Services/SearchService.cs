using System.Globalization;
using System.IO;
using System.Text;

namespace SkylineShell.Services;

public enum SearchKind
{
    App,
    Folder,
    File,
    Calculation,
}

public sealed record SearchItem(string Name, string Target, SearchKind Kind);

/// <summary>
/// Spotlight index: Start-menu apps (shell:AppsFolder, includes Store apps) and files in the user folders.
/// Built lazily when Spotlight opens, cached on disk, and dropped from memory when Spotlight closes.
/// </summary>
internal sealed class SearchIndex : IDisposable
{
    private const int MaxFiles = 40_000;
    private const int MaxDepth = 5;
    private static readonly TimeSpan AppsMaxAge = TimeSpan.FromHours(6);
    private static readonly TimeSpan FilesMaxAge = TimeSpan.FromMinutes(20);
    private static readonly string CacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkylineShell");
    private static readonly string AppsCache = Path.Combine(CacheFolder, "apps.cache");
    private static readonly string FilesCache = Path.Combine(CacheFolder, "files.cache");
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".svn", ".hg", ".vs", ".vscode", ".idea", "bin", "obj", "__pycache__", "venv", ".venv",
        "packages", "AppData", "$RECYCLE.BIN", "My Music", "My Pictures", "My Videos", ".cache", "target", "dist", "build",
    };

    private readonly CancellationTokenSource _cancel = new();
    private volatile IReadOnlyList<SearchItem> _apps = [];
    private volatile IReadOnlyList<SearchItem> _files = [];

    /// <summary>Raised on a background thread when a refreshed list becomes available.</summary>
    public event Action? Updated;

    public bool Indexing { get; private set; }

    public static SearchIndex Open()
    {
        var index = new SearchIndex();
        index.Start();
        return index;
    }

    private void Start()
    {
        Indexing = true;
        _ = Task.Run(() =>
        {
            try
            {
                _apps = LoadCache(AppsCache) ?? [];
                _files = LoadCache(FilesCache) ?? [];
                Updated?.Invoke();
                if (IsStale(AppsCache, AppsMaxAge) || _apps.Count == 0) RefreshApps();
                if (IsStale(FilesCache, FilesMaxAge) || _files.Count == 0) RefreshFiles();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Error("Building the search index failed", ex);
            }
            finally
            {
                Indexing = false;
                Updated?.Invoke();
            }
        });
    }

    public List<SearchItem> Query(string text, int max)
    {
        var results = new List<(SearchItem Item, int Score)>();
        string query = text.Trim();
        if (query.Length == 0) return [];

        if (Calculator.TryEvaluate(query, out double value))
        {
            string formatted = value.ToString("G12", CultureInfo.InvariantCulture);
            results.Add((new SearchItem(formatted, formatted, SearchKind.Calculation), int.MaxValue));
        }
        foreach (var item in _apps)
        {
            int score = Score(item.Name, query);
            if (score > 0) results.Add((item, score + 30));
        }
        foreach (var item in _files)
        {
            int score = Score(item.Name, query);
            if (score > 0) results.Add((item, score + (item.Kind == SearchKind.Folder ? 5 : 0)));
        }
        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Item.Name.Length)
            .Take(max)
            .Select(r => r.Item)
            .ToList();
    }

    /// <summary>Prefix beats word start beats initials beats substring.</summary>
    private static int Score(string name, string query)
    {
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 80;
        int at = name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at > 0 && !char.IsLetterOrDigit(name[at - 1])) return 65;
        if (query.Length >= 2 && Initials(name).StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 55;
        return at > 0 ? 40 : 0;
    }

    private static string Initials(string name)
    {
        var sb = new StringBuilder();
        bool start = true;
        foreach (char ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (start) sb.Append(ch);
                start = false;
            }
            else
            {
                start = true;
            }
        }
        return sb.ToString();
    }

    private void RefreshApps()
    {
        var apps = new List<SearchItem>();
        var thread = new Thread(() =>
        {
            try
            {
                // Shell.Application must run on an STA thread.
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name;
                    string path = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                    if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".chm", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) continue;
                    apps.Add(new SearchItem(name, path, SearchKind.App));
                }
            }
            catch (Exception ex)
            {
                Log.Error("Enumerating Start apps failed", ex);
            }
        }) { IsBackground = true, Name = "Skyline Shell app index" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        _cancel.Token.ThrowIfCancellationRequested();
        if (apps.Count == 0) return;
        _apps = apps.DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        SaveCache(AppsCache, _apps);
        Updated?.Invoke();
    }

    private void RefreshFiles()
    {
        var files = new List<SearchItem>();
        var roots = new[]
        {
            Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
        }.Select(Environment.GetFolderPath).ToList();
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        var queue = new Queue<(string Path, int Depth)>(roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Select(r => (r, 0)));
        while (queue.Count > 0 && files.Count < MaxFiles)
        {
            _cancel.Token.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            try
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
                {
                    if (entry is DirectoryInfo sub)
                    {
                        if (SkippedFolders.Contains(sub.Name) || sub.Name.StartsWith('.')) continue;
                        files.Add(new SearchItem(sub.Name, sub.FullName, SearchKind.Folder));
                        if (depth + 1 < MaxDepth) queue.Enqueue((sub.FullName, depth + 1));
                    }
                    else
                    {
                        files.Add(new SearchItem(entry.Name, entry.FullName, SearchKind.File));
                    }
                    if (files.Count >= MaxFiles) break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        _files = files;
        SaveCache(FilesCache, files);
        Updated?.Invoke();
    }

    private static bool IsStale(string path, TimeSpan maxAge) =>
        !File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > maxAge;

    private static List<SearchItem>? LoadCache(string path)
    {
        if (!File.Exists(path)) return null;
        var items = new List<SearchItem>();
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split('\t');
            if (parts.Length == 3 && Enum.TryParse<SearchKind>(parts[0], out var kind)) items.Add(new SearchItem(parts[1], parts[2], kind));
        }
        return items;
    }

    private static void SaveCache(string path, IEnumerable<SearchItem> items)
    {
        try
        {
            Directory.CreateDirectory(CacheFolder);
            using var writer = new StreamWriter(path + ".tmp", false, new UTF8Encoding(false));
            foreach (var item in items) writer.WriteLine($"{item.Kind}\t{item.Name}\t{item.Target}");
            writer.Close();
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the search cache failed", ex);
        }
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _apps = [];
        _files = [];
        Updated = null;
    }
}

/// <summary>Small arithmetic evaluator: + − × ÷ % ^, parentheses, sqrt/sin/cos/tan/ln/log/abs, pi, e.</summary>
internal static class Calculator
{
    public static bool TryEvaluate(string text, out double value)
    {
        value = 0;
        string s = text.Replace(" ", "").Replace(',', '.').Replace('×', '*').Replace('÷', '/').Replace('−', '-').ToLowerInvariant();
        if (s.StartsWith('=')) s = s[1..];
        // Require an operator or function so that plain numbers/words are not treated as maths.
        if (s.Length == 0 || !s.Any(c => "+-*/%^(".Contains(c)) || s.All(c => char.IsDigit(c) || c == '.')) return false;
        if (s.Any(c => !(char.IsLetterOrDigit(c) || "+-*/%^().".Contains(c)))) return false;
        try
        {
            int pos = 0;
            value = ParseSum(s, ref pos);
            return pos == s.Length && !double.IsNaN(value) && !double.IsInfinity(value);
        }
        catch
        {
            return false;
        }
    }

    private static double ParseSum(string s, ref int pos)
    {
        double left = ParseProduct(s, ref pos);
        while (pos < s.Length && s[pos] is '+' or '-')
        {
            char op = s[pos++];
            double right = ParseProduct(s, ref pos);
            left = op == '+' ? left + right : left - right;
        }
        return left;
    }

    private static double ParseProduct(string s, ref int pos)
    {
        double left = ParsePower(s, ref pos);
        while (pos < s.Length && s[pos] is '*' or '/' or '%')
        {
            char op = s[pos++];
            double right = ParsePower(s, ref pos);
            left = op switch { '*' => left * right, '/' => left / right, _ => left % right };
        }
        return left;
    }

    private static double ParsePower(string s, ref int pos)
    {
        double b = ParseUnary(s, ref pos);
        if (pos < s.Length && s[pos] == '^')
        {
            pos++;
            return Math.Pow(b, ParsePower(s, ref pos)); // right associative
        }
        return b;
    }

    private static double ParseUnary(string s, ref int pos)
    {
        if (pos < s.Length && s[pos] is '-' or '+')
        {
            bool negative = s[pos++] == '-';
            double v = ParseUnary(s, ref pos);
            return negative ? -v : v;
        }
        return ParseAtom(s, ref pos);
    }

    private static double ParseAtom(string s, ref int pos)
    {
        if (s[pos] == '(')
        {
            pos++;
            double v = ParseSum(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') throw new FormatException();
            pos++;
            return v;
        }
        if (char.IsLetter(s[pos]))
        {
            int start = pos;
            while (pos < s.Length && char.IsLetter(s[pos])) pos++;
            string name = s[start..pos];
            if (name == "pi") return Math.PI;
            if (name == "e") return Math.E;
            double arg = ParseAtom(s, ref pos);
            return name switch
            {
                "sqrt" => Math.Sqrt(arg),
                "sin" => Math.Sin(arg),
                "cos" => Math.Cos(arg),
                "tan" => Math.Tan(arg),
                "ln" => Math.Log(arg),
                "log" => Math.Log10(arg),
                "abs" => Math.Abs(arg),
                _ => throw new FormatException(),
            };
        }
        int numberStart = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
        if (numberStart == pos) throw new FormatException();
        return double.Parse(s[numberStart..pos], NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
