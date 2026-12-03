using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NovaTally.Core.Library;

/// <summary>Ein erkanntes, installiertes Spiel (wie <c>library.LibraryEntry</c>).</summary>
public sealed record LibraryEntry(string Folder, string Key, string Name, string Source, string? Appid);

/// <summary>Ein Eintrag der Windows-Liste installierter Programme.</summary>
public sealed record UninstallEntry(string? DisplayName, string? Publisher, string? InstallLocation, string? DisplayIcon = null);

/// <summary>Installierte Spiele erkennen (Steam, Epic, GOG, Ubisoft, GGG, installierte Programme, typische Ordner) –
/// wie <c>novatally/library.py</c>. Registry, Laufwerke und Umgebungsvariablen sind austauschbar, damit sich alles
/// auch unter Linux mit Testdaten prüfen lässt. Jede Quelle ist gekapselt: Fehlt oder klemmt eine, zählt der Rest.</summary>
public sealed partial class GameLibrary
{
    public GameLibrary(bool windows, IRegistry? registry, Func<IReadOnlyList<string>>? drives = null,
                       Func<string, string?>? env = null, Action<string, Exception>? log = null)
    {
        Windows = windows;
        Registry = registry;
        Drives = drives ?? (() => []);
        Env = env ?? Environment.GetEnvironmentVariable;
        Log = log ?? ((_, _) => { });
    }

    /// <summary>Die Bibliothek dieses Rechners (Windows: echte Registry und feste Laufwerke).</summary>
    public static GameLibrary ForThisMachine(Action<string, Exception>? log = null) =>
        OperatingSystem.IsWindows()
            ? new GameLibrary(true, new WindowsRegistry(), WindowsDrives, null, log)
            : new GameLibrary(false, null, null, null, log);

    public bool Windows { get; }
    public IRegistry? Registry { get; }
    public Func<IReadOnlyList<string>> Drives { get; }
    public Func<string, string?> Env { get; }
    public Action<string, Exception> Log { get; }

    // ------------------------------------------------------------- Konstanten
    /// <summary>Steam-Programme, die keine Spiele sind (laufen oft dauerhaft oder parallel zu Spielen).</summary>
    public static readonly IReadOnlyDictionary<string, string> SteamNonGames = new Dictionary<string, string>
    {
        ["228980"] = "Steamworks Common Redistributables",
        ["431960"] = "Wallpaper Engine",
        ["250820"] = "SteamVR",
        ["993090"] = "Lossless Scaling",
        ["1905180"] = "OBS Studio",
        ["629520"] = "Soundpad",
        ["365670"] = "Blender",
        ["1325860"] = "VTube Studio",
        ["323910"] = "FaceRig",
        ["1261970"] = "Desktop Mate",
        ["480"] = "Spacewar",
    };

    public static readonly IReadOnlySet<string> SteamExcludedAppids = SteamNonGames.Keys.ToHashSet(StringComparer.Ordinal);

    public static readonly IReadOnlyList<string> SteamExcludedWords =
        ["redistributable", "proton", "steam linux runtime", "sdk", "dedicated server"];

    /// <summary>Unterordner in Spieleordnern, die keine Spiele sind (Launcher, Hilfsprogramme).</summary>
    public static readonly IReadOnlySet<string> NonGameFolders = new HashSet<string>(StringComparer.Ordinal)
    {
        "riot client", "launcher", "directxredist", "epic online services", "steam", "gog galaxy",
        "ubisoft game launcher", "ea desktop", "ea app", "origin", "battle.net", "_commonredist",
        "commonredist", "redist", "vcredist", "installer", "$recycle.bin",
    };

    /// <summary>Quellennamen für die Anzeige.</summary>
    public static readonly IReadOnlyDictionary<string, string> SourceLabels = new Dictionary<string, string>
    {
        ["steam"] = "Steam",
        ["epic"] = "Epic Games",
        ["gog"] = "GOG",
        ["ubisoft"] = "Ubisoft Connect",
        ["xbox"] = "Xbox / Game Pass",
        ["ea"] = "EA",
        ["riot"] = "Riot Games",
        ["battlenet"] = "Battle.net",
        ["ggg"] = "Grinding Gear Games",
        ["installed"] = "Installierte Spiele",
        ["folder"] = "Spieleordner",
        ["custom"] = "Eigene Ordner",
        ["manual"] = "Manuell",
    };

    /// <summary>Spielefirmen, deren Programme in „Installierte Apps“ als Spiel gelten (Teilwort des Herstellers, Quelle).</summary>
    public static readonly IReadOnlyList<(string Word, string Source)> GamePublishers =
    [
        ("grinding gear", "ggg"), ("blizzard", "battlenet"), ("activision", "battlenet"), ("riot games", "riot"),
        ("electronic arts", "ea"), ("rockstar games", "installed"), ("cd projekt", "installed"),
        ("wargaming", "installed"), ("gaijin", "installed"), ("digital extremes", "installed"),
        ("hoyoverse", "installed"), ("cognosphere", "installed"), ("mihoyo", "installed"), ("kuro games", "installed"),
        ("square enix", "installed"), ("jagex", "installed"), ("nexon", "installed"), ("pearl abyss", "installed"),
        ("smilegate", "installed"), ("bungie", "installed"),
    ];

    /// <summary>Einträge dieser Hersteller, die keine Spiele sind (Launcher, Anti-Cheat, Werkzeuge).</summary>
    public static readonly IReadOnlyList<string> NonGameWords =
    [
        "launcher", "battle.net", "riot client", "vanguard", "ubisoft connect", "gog galaxy",
        "epic games", "social club", "anticheat", "anti-cheat", "easyanticheat", "battleye",
        "redistributable", "directx", "runtime", "sdk", "dedicated server", "editor", "toolkit",
        "uninstall", "updater", "benchmark",
    ];

    /// <summary>Exakte Namen (als Teilwort zu gefährlich: „Dragon Age: Origins“, „SteamWorld Dig“ …).</summary>
    public static readonly IReadOnlySet<string> NonGameNames =
        new HashSet<string>(StringComparer.Ordinal) { "origin", "ea app", "ea", "steam", "ubisoft", "rockstar games" };

    private static readonly (string Root, string Path, RegView View)[] UninstallKeys =
    [
        ("HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", RegView.Registry64),
        ("HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", RegView.Registry32),
        ("HKEY_CURRENT_USER", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", RegView.Default),
    ];

    public const int DriveFixed = 3;

    // --------------------------------------------------------- Hilfsfunktionen
    private IRegistryKey? RegOpen(string root, string path) =>
        Registry?.Open(root, path, RegView.Default) ?? Registry?.Open(root, path, RegView.Registry64);

    private static string? RegString(IRegistryKey key, string name) => key.GetValue(name) as string;

    /// <summary>Feste lokale Laufwerke ab C: aus der Laufwerks-Bitmaske (<c>GetLogicalDrives</c>).</summary>
    public static List<string> FixedDrives(long mask, Func<string, int> driveType)
    {
        var output = new List<string>();
        for (int i = 0; i < 26; i++)
        {
            if (i < 2 || ((mask >> i) & 1) == 0)
                continue;
            var root = $"{(char)('A' + i)}:\\";
            if (driveType(root) == DriveFixed)
                output.Add(root);
        }
        return output;
    }

    private static IReadOnlyList<string> WindowsDrives()
    {
        try
        {
            long mask = 0;
            foreach (var d in Environment.GetLogicalDrives())
                if (d.Length >= 2 && d[1] == ':' && char.IsAsciiLetter(d[0]))
                    mask |= 1L << (char.ToUpperInvariant(d[0]) - 'A');
            return FixedDrives(mask, root =>
            {
                try
                {
                    return new DriveInfo(root).DriveType == DriveType.Fixed ? DriveFixed : 0;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return 0;
                }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static string FolderKey(string folder) => "folder:" + PyPath.NormPath(folder);

    /// <summary>Textdatei lesen wie <c>open(f, encoding="utf-8", errors="replace").read()</c>
    /// (Zeilenenden vereinheitlicht, ein BOM bleibt als Zeichen stehen). Wirft IOException.</summary>
    public static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = new UTF8Encoding(false, false).GetString(bytes);
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// <summary>Wie <c>glob.glob(os.path.join(folder, pattern))</c> für ein einfaches Muster: Namen mit Punkt am
    /// Anfang passen nur, wenn das Muster selbst so beginnt; fehlender Ordner ergibt eine leere Liste.</summary>
    internal static List<string> Glob(string folder, string pattern, bool directories = false)
    {
        try
        {
            var opts = new EnumerationOptions
            {
                MatchType = MatchType.Simple,
                MatchCasing = MatchCasing.PlatformDefault,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                RecurseSubdirectories = false,
            };
            var names = directories
                ? Directory.EnumerateDirectories(folder.Length == 0 ? "." : folder, pattern, opts)
                : Directory.EnumerateFiles(folder.Length == 0 ? "." : folder, pattern, opts);
            return names.Select(Path.GetFileName)
                .Where(n => n is not null && (!n.StartsWith('.') || pattern.StartsWith('.')))
                .Select(n => PyOsPath.Join(folder, n!)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static string PyLower(string s) => s.ToLowerInvariant();

    // ------------------------------------------------------------------ Steam
    [GeneratedRegex("\"path\"\\s+\"(.+?)\"")]
    private static partial Regex LibraryPathPattern();

    /// <summary>Pfade aus <c>steamapps/libraryfolders.vdf</c>.</summary>
    public static List<string> ParseLibraryFolders(string text) =>
        LibraryPathPattern().Matches(text).Select(m => m.Groups[1].Value.Replace("\\\\", "\\")).ToList();

    /// <summary><c>appid</c>, <c>name</c> und <c>installdir</c> aus einem <c>appmanifest_*.acf</c>.</summary>
    public static Dictionary<string, string> ParseAcf(string text)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in new[] { "appid", "name", "installdir" })
        {
            var m = Regex.Match(text, "\"" + field + "\"\\s+\"(.*?)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (m.Success)
                output[field] = m.Groups[1].Value.Replace("\\\\", "\\");
        }
        return output;
    }

    /// <summary>Steam-Ordner aus der Registry (null ohne Steam bzw. ohne Windows).</summary>
    public string? FindSteamPath()
    {
        if (!Windows)
            return null;
        using var key = RegOpen("HKEY_CURRENT_USER", @"Software\Valve\Steam");
        var v = key is null ? null : RegString(key, "SteamPath");
        return string.IsNullOrEmpty(v) ? null : v;
    }

    public List<LibraryEntry> SteamGames(string? steamPath = null)
    {
        steamPath ??= FindSteamPath();
        if (string.IsNullOrEmpty(steamPath))
            return [];
        steamPath = PyOsPath.NormPath(steamPath);
        var libraries = new List<string> { steamPath };
        try
        {
            libraries.AddRange(ParseLibraryFolders(ReadText(PyOsPath.Join(steamPath, "steamapps", "libraryfolders.vdf"))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<LibraryEntry>();
        foreach (var raw in libraries)
        {
            var lib = PyOsPath.NormPath(raw);
            if (!seen.Add(PyPath.NormPath(lib)))
                continue;
            foreach (var manifest in Glob(PyOsPath.Join(lib, "steamapps"), "appmanifest_*.acf"))
            {
                Dictionary<string, string> info;
                try
                {
                    info = ParseAcf(ReadText(manifest));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                var appid = info.GetValueOrDefault("appid");
                var name = info.GetValueOrDefault("name");
                var installdir = info.GetValueOrDefault("installdir");
                if (string.IsNullOrEmpty(appid) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(installdir))
                    continue;
                if (SteamExcludedAppids.Contains(appid) || SteamExcludedWords.Any(w => PyLower(name).Contains(w, StringComparison.Ordinal)))
                    continue;
                var folder = PyOsPath.Join(lib, "steamapps", "common", installdir);
                output.Add(new LibraryEntry(folder, "steam:" + appid, name, "steam", appid));
            }
        }
        return output;
    }

    // ------------------------------------------------- Steam: Spielzeit von vorher
    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"|(\\{)|(\\})|(//[^\\n]*)|([^\\s{}\"]+)")]
    private static partial Regex VdfToken();

    [GeneratedRegex("\\\\(.)")]
    private static partial Regex VdfEscape();

    /// <summary>Text-VDF (Valve KeyValues) in verschachtelte <see cref="VdfNode"/>s – tolerant gegenüber kaputten Dateien.
    /// Werte bleiben Text, Kommentare und Bedingungen wie <c>[$WIN32]</c> werden übersprungen, doppelte Blöcke
    /// zusammengeführt, bei doppelten Werten gilt der letzte.</summary>
    public static VdfNode ParseVdf(string text)
    {
        var root = new VdfNode();
        var stack = new List<VdfNode> { root };
        string? key = null;
        foreach (Match m in VdfToken().Matches(text))
        {
            if (m.Groups[4].Success)
                continue;
            if (m.Groups[2].Success)
            {
                VdfNode? node = key is not null ? stack[^1].Get(key) as VdfNode : null;
                if (node is null)
                {
                    node = new VdfNode();
                    if (key is not null)
                        stack[^1][key] = node;
                }
                stack.Add(node);
                key = null;
            }
            else if (m.Groups[3].Success)
            {
                if (stack.Count > 1)
                    stack.RemoveAt(stack.Count - 1);
                key = null;
            }
            else
            {
                string token;
                if (!m.Groups[1].Success)
                {
                    var bare = m.Groups[5].Value;
                    if (bare.StartsWith('[') && bare.EndsWith(']'))
                        continue;  // Bedingung, z. B. [$WIN32]
                    token = bare;
                }
                else
                    token = VdfEscape().Replace(m.Groups[1].Value, e => e.Groups[1].Value switch
                    {
                        "n" => "\n",
                        "t" => "\t",
                        var c => c,
                    });
                if (key is null)
                    key = token;
                else
                {
                    stack[^1][key] = token;
                    key = null;
                }
            }
        }
        return root;
    }

    /// <summary>Eintrag eines VDF-Blocks ohne Rücksicht auf Groß-/Kleinschreibung.</summary>
    private static object? Ci(object? node, string name)
    {
        if (node is not VdfNode d)
            return null;
        if (d.TryGetValue(name, out var v))
            return v;
        foreach (var (k, val) in d)
            if (string.Equals(k.ToLowerInvariant(), name.ToLowerInvariant(), StringComparison.Ordinal))
                return val;
        return null;
    }

    private static VdfNode? FindApps(object? node, int depth = 0)
    {
        if (node is not VdfNode d || depth > 8)
            return null;
        foreach (var (k, v) in d)
            if (k.ToLowerInvariant() == "apps" && v is VdfNode apps)
                return apps;
        foreach (var v in d.Values)
        {
            var found = FindApps(v, depth + 1);
            if (found is not null)
                return found;
        }
        return null;
    }

    /// <summary>{appid: Minuten} aus einer gelesenen <c>localconfig.vdf</c> (Feld „Playtime“ je App).</summary>
    public static OrderedDictionary<string, BigInteger> SteamAppPlaytimes(VdfNode cfg)
    {
        object? node = cfg;
        foreach (var part in new[] { "UserLocalConfigStore", "Software", "Valve", "Steam", "apps" })
            node = Ci(node, part);
        if (node is not VdfNode apps)
            apps = FindApps(cfg) ?? new VdfNode();
        var output = new OrderedDictionary<string, BigInteger>(StringComparer.Ordinal);
        foreach (var (appid, data) in apps)
        {
            if (appid.Length == 0 || !appid.All(IsPyDigit))
                continue;
            var minutes = Py.ParseInt(Py.Strip(VdfStr(Ci(data, "Playtime"))));
            if (minutes is BigInteger m && m > 0)
                output[appid] = m;
        }
        return output;
    }

    /// <summary><c>str.isdigit</c> für ein Zeichen (Dezimalziffern, hoch- und tiefgestellte Ziffern u. ä.).</summary>
    private static bool IsPyDigit(char c) =>
        char.IsDigit(c) || (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.OtherNumber
                            && char.GetNumericValue(c) is var v && v >= 0 && v <= 9 && v == Math.Floor(v));

    /// <summary><c>str()</c> eines VDF-Werts (Text, Block oder None).</summary>
    private static string VdfStr(object? v) => v switch
    {
        null => "None",
        string s => s,
        _ => "{…}",  // ein Block ist nie eine Zahl
    };

    /// <summary>Steam-Spielzeit je App in Minuten aus <c>userdata/&lt;id&gt;/config/localconfig.vdf</c>.
    /// Mehrere Konten: das mit der zuletzt geänderten Datei. Null, wenn keine Datei da ist.</summary>
    public OrderedDictionary<string, BigInteger>? SteamPlaytimes(string? steamPath = null)
    {
        steamPath ??= FindSteamPath();
        if (string.IsNullOrEmpty(steamPath))
            return null;
        string? newest = null;
        DateTime newestTime = default;
        foreach (var account in Glob(PyOsPath.Join(PyOsPath.NormPath(steamPath), "userdata"), "*", directories: true))
        {
            var f = PyOsPath.Join(account, "config", "localconfig.vdf");
            if (!File.Exists(f))
                continue;
            DateTime t;
            try
            {
                t = File.GetLastWriteTimeUtc(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (newest is null || t > newestTime)
                (newest, newestTime) = (f, t);
        }
        if (newest is null)
            return null;
        try
        {
            return SteamAppPlaytimes(ParseVdf(ReadText(newest)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log("Steam-Spielzeit konnte nicht gelesen werden", e);
            return null;
        }
    }

    // ------------------------------------------------------------------- Epic
    public List<LibraryEntry> EpicGames(string? manifestDir = null)
    {
        if (manifestDir is null)
        {
            if (!Windows)
                return [];
            manifestDir = PyOsPath.Join(Env("PROGRAMDATA") ?? @"C:\ProgramData", "Epic", "EpicGamesLauncher", "Data", "Manifests");
        }
        var output = new List<LibraryEntry>();
        foreach (var item in Glob(manifestDir, "*.item"))
        {
            object? parsed;
            try
            {
                parsed = Py.ParseJson(ReadText(item));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PyException)
            {
                continue;
            }
            // Wie Python: ein JSON, das kein Objekt ist, lässt die ganze Quelle scheitern (AttributeError)
            var data = parsed as PyDict ?? throw new InvalidOperationException("Epic-Manifest ist kein JSON-Objekt: " + item);
            var name = data.Get("DisplayName");
            var loc = data.Get("InstallLocation");
            if (!Py.Truthy(name) || !Py.Truthy(loc))
                continue;
            var appName = data.Get("AppName");
            bool unreal = Py.Truthy(appName) ? appName switch
            {
                string s => s.Contains("UE_", StringComparison.Ordinal),
                List<object?> list => list.Any(x => x is string s && s == "UE_"),
                PyDict d => d.ContainsKey("UE_"),
                _ => throw new InvalidOperationException("AppName ist kein Text: " + item),
            } : false;
            if (unreal || !Py.Truthy(data.Get("bIsExecutable", true)))
                continue;  // Unreal-Engine-Installationen o. ä.
            if (loc is not string location || name is not string displayName)
                throw new InvalidOperationException("Epic-Manifest mit unerwarteten Werten: " + item);
            var folder = PyOsPath.NormPath(location);
            output.Add(new LibraryEntry(folder, "epic:" + PyLower(PyOsPath.Basename(folder)), displayName, "epic", null));
        }
        return output;
    }

    // -------------------------------------------------------------------- GOG
    public List<LibraryEntry> GogGames()
    {
        var output = new List<LibraryEntry>();
        if (!Windows)
            return output;
        using var root = RegOpen("HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root is null)
            return output;
        foreach (var sub in root.SubKeyNames())
        {
            using var k = root.OpenSubKey(sub);
            if (k is null)
                continue;
            string? name = RegString(k, "gameName"), path = RegString(k, "path");
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(path))
                output.Add(new LibraryEntry(PyOsPath.NormPath(path), "gog:" + sub, name, "gog", null));
        }
        return output;
    }

    // ---------------------------------------------------------------- Ubisoft
    public List<LibraryEntry> UbisoftGames()
    {
        var output = new List<LibraryEntry>();
        if (!Windows)
            return output;
        using var root = RegOpen("HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (root is null)
            return output;
        foreach (var sub in root.SubKeyNames())
        {
            using var k = root.OpenSubKey(sub);
            if (k is null)
                continue;
            var path = RegString(k, "InstallDir");
            if (!string.IsNullOrEmpty(path))
            {
                var folder = PyOsPath.NormPath(path);
                output.Add(new LibraryEntry(folder, FolderKey(folder), PyOsPath.Basename(folder), "ubisoft", null));
            }
        }
        return output;
    }

    // ------------------------------------------- Installierte Programme (Uninstall-Liste)
    /// <summary>Alle Einträge der Windows-Liste installierter Programme (HKLM 64/32 Bit und HKCU).</summary>
    public List<UninstallEntry> ReadUninstallEntries()
    {
        var output = new List<UninstallEntry>();
        if (!Windows || Registry is null)
            return output;
        foreach (var (rootName, path, view) in UninstallKeys)
        {
            using var root = Registry.Open(rootName, path, view);
            if (root is null)
                continue;
            foreach (var sub in root.SubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                if (k is null)
                    continue;
                output.Add(new UninstallEntry(RegString(k, "DisplayName"), RegString(k, "Publisher"),
                                              RegString(k, "InstallLocation"), RegString(k, "DisplayIcon")));
            }
        }
        return output;
    }

    /// <summary><c>"C:\Spiel\game.exe",0</c> → <c>C:\Spiel</c> (nur bei .exe-Symbolen).</summary>
    private static string? FolderFromIcon(string? icon)
    {
        if (string.IsNullOrEmpty(icon))
            return null;
        var path = Py.Strip(Py.Strip(icon.Split(',')[0]), "\"");
        if (!PyLower(path).EndsWith(".exe", StringComparison.Ordinal))
            return null;
        var dir = PyOsPath.Dirname(path);
        return dir.Length == 0 ? null : dir;
    }

    [GeneratedRegex(@"[\\/]+")]
    private static partial Regex SepRun();

    /// <summary>Laufwerk, Programme-Ordner, Windows oder Benutzerordner sind niemals „ein Spiel“.</summary>
    public bool IsTooGeneric(string folder)
    {
        var n = PyPath.NormPath(folder).TrimEnd('\\', '/');
        if (SepRun().Split(n).Count(p => p.Length > 0) < 2)
            return true;
        foreach (var env in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "SystemRoot", "windir", "APPDATA",
                                     "LOCALAPPDATA", "USERPROFILE", "PROGRAMDATA", "PUBLIC" })
        {
            var v = Env(env);
            if (!string.IsNullOrEmpty(v) && PyPath.NormPath(v).TrimEnd('\\', '/') == n)
                return true;
        }
        return false;
    }

    /// <summary>Spiele bekannter Hersteller aus der Liste installierter Programme.</summary>
    public List<LibraryEntry> UninstallGames(IEnumerable<UninstallEntry>? entries = null)
    {
        var output = new List<LibraryEntry>();
        foreach (var e in entries ?? ReadUninstallEntries())
        {
            var name = Py.Strip(e.DisplayName ?? "");
            var publisher = PyLower(e.Publisher ?? "");
            if (name.Length == 0)
                continue;
            string? source = null;
            foreach (var (word, src) in GamePublishers)
                if (publisher.Contains(word, StringComparison.Ordinal))
                {
                    source = src;
                    break;
                }
            var low = PyLower(name);
            if (source is null || NonGameNames.Contains(low) || NonGameWords.Any(w => low.Contains(w, StringComparison.Ordinal)))
                continue;
            var loc = Py.Strip(Py.Strip(e.InstallLocation ?? ""), "\"");
            if (loc.Length == 0)
                loc = FolderFromIcon(e.DisplayIcon) ?? "";
            if (loc.Length == 0)
                continue;
            var folder = PyOsPath.NormPath(loc);
            if (IsTooGeneric(folder) || NonGameFolders.Contains(PyLower(PyOsPath.Basename(folder))))
                continue;
            output.Add(new LibraryEntry(folder, FolderKey(folder), name, source, null));
        }
        return output;
    }

    // ------------------------------------------------------------- Grinding Gear Games
    /// <summary>Path of Exile 1/2 als Standalone-Client (<c>HKCU\Software\GrindingGearGames\&lt;Spiel&gt;</c>).</summary>
    public List<LibraryEntry> GggGames()
    {
        var output = new List<LibraryEntry>();
        if (!Windows)
            return output;
        using var root = RegOpen("HKEY_CURRENT_USER", @"Software\GrindingGearGames");
        if (root is null)
            return output;
        foreach (var sub in root.SubKeyNames())
        {
            using var k = root.OpenSubKey(sub);
            if (k is null)
                continue;
            var loc = RegString(k, "InstallLocation");
            if (!string.IsNullOrEmpty(loc))
            {
                var folder = PyOsPath.NormPath(Py.Strip(Py.Strip(loc), "\""));
                output.Add(new LibraryEntry(folder, FolderKey(folder), sub, "ggg", null));
            }
        }
        return output;
    }

    // -------------------------------------------------------- Ordner mit Unterordnern
    /// <summary>Jeder Unterordner von <paramref name="parent"/> ist ein Spiel.</summary>
    public static List<LibraryEntry> SubfolderGames(string parent, string source)
    {
        var output = new List<LibraryEntry>();
        List<string> names;
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false };
            names = Directory.EnumerateFileSystemEntries(parent.Length == 0 ? "." : parent, "*", opts)
                .Select(p => Path.GetFileName(p)!).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return output;
        }
        names.Sort(PyStringComparer.Instance);
        foreach (var name in names)
        {
            if (NonGameFolders.Contains(PyLower(name)) || name.StartsWith('.'))
                continue;
            var folder = PyOsPath.Join(parent, name);
            if (PyOsPath.IsDir(folder))
                output.Add(new LibraryEntry(folder, FolderKey(folder), name, source, null));
        }
        return output;
    }

    /// <summary>(Ordner, Quelle) der typischen Spieleordner auf diesem PC.</summary>
    public List<(string Folder, string Source)> TypicalFolders()
    {
        if (!Windows)
            return [];
        var pf = Env("ProgramFiles") ?? @"C:\Program Files";
        var pf86 = Env("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        var folders = new List<(string, string)>
        {
            (PyOsPath.Join(pf, "EA Games"), "ea"),
            (PyOsPath.Join(pf86, "Origin Games"), "ea"),
            (PyOsPath.Join(pf, "Epic Games"), "epic"),
            (PyOsPath.Join(pf86, "GOG Galaxy", "Games"), "gog"),
            (PyOsPath.Join(pf86, "Grinding Gear Games"), "ggg"),
            (PyOsPath.Join(pf, "Grinding Gear Games"), "ggg"),
        };
        foreach (var drive in Drives())
        {
            folders.Add((PyOsPath.Join(drive, "XboxGames"), "xbox"));
            folders.Add((PyOsPath.Join(drive, "Riot Games"), "riot"));
        }
        return folders;
    }

    // ----------------------------------------------------------------- Gesamtscan
    /// <summary>Alle Quellen einlesen. Doppelte Ordner zählen nur einmal (erste Quelle gewinnt).</summary>
    public List<LibraryEntry> Scan(IEnumerable<string>? extraFolders = null)
    {
        var entries = new List<LibraryEntry>();
        // Reihenfolge = Vorrang bei gleichem Ordner (Steam-Einträge behalten ihre AppID und ihr Cover)
        foreach (var (name, fn) in new (string, Func<List<LibraryEntry>>)[]
                 {
                     ("steam_games", () => SteamGames()), ("epic_games", () => EpicGames()), ("gog_games", GogGames),
                     ("ubisoft_games", UbisoftGames), ("ggg_games", GggGames), ("uninstall_games", () => UninstallGames()),
                 })
        {
            try
            {
                entries.AddRange(fn());
            }
            catch (Exception e)
            {
                Log($"Quelle {name} konnte nicht gelesen werden", e);
            }
        }
        foreach (var (parent, source) in TypicalFolders())
        {
            try
            {
                entries.AddRange(SubfolderGames(parent, source));
            }
            catch (Exception e)
            {
                Log($"Ordner {parent} konnte nicht gelesen werden", e);
            }
        }
        foreach (var parent in extraFolders ?? [])
        {
            try
            {
                entries.AddRange(SubfolderGames(parent, "custom"));
            }
            catch (Exception e)
            {
                Log($"Eigener Ordner {parent} konnte nicht gelesen werden", e);
            }
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<LibraryEntry>();
        foreach (var e in entries)
        {
            var n = PyPath.NormPath(e.Folder);
            if (Py.Len(n) <= 3 || !seen.Add(n))
                continue;
            output.Add(e);
        }
        return output;
    }

    /// <summary>Für die Einstellungen: erkannte Spiele je Quelle, mit Ausschluss-Status.</summary>
    public static JsonArray Summarize(IEnumerable<LibraryEntry> entries, IEnumerable<string>? ignoredKeys = null)
    {
        var ignored = new HashSet<string>(ignoredKeys ?? [], StringComparer.Ordinal);
        var groups = new OrderedDictionary<string, List<LibraryEntry>>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (!groups.TryGetValue(e.Source, out var list))
                groups.Add(e.Source, list = []);
            list.Add(e);
        }
        var result = groups.Select(kv =>
        {
            var games = kv.Value.OrderBy(e => PyLower(e.Name), PyStringComparer.Instance).ToList();
            return (Count: games.Count, Node: new JsonObject
            {
                ["source"] = kv.Key,
                ["label"] = SourceLabels.GetValueOrDefault(kv.Key, kv.Key),
                ["games"] = new JsonArray(games.Select(g => (JsonNode?)new JsonObject
                {
                    ["name"] = g.Name, ["key"] = g.Key, ["ignored"] = ignored.Contains(g.Key),
                }).ToArray()),
                ["count"] = games.Count,
            });
        }).OrderBy(x => -x.Count).Select(x => (JsonNode?)x.Node).ToArray();
        return new JsonArray(result);
    }
}

/// <summary>Ein Block einer VDF-Datei: Schlüssel → Text oder Block, in Dateireihenfolge.</summary>
public sealed class VdfNode : OrderedDictionary<string, object>
{
    public VdfNode() : base(StringComparer.Ordinal)
    {
    }

    public object? Get(string key) => TryGetValue(key, out var v) ? v : null;

    /// <summary>Als JSON (für Vergleiche mit Python).</summary>
    public JsonObject ToJson() => new(this.Select(kv => KeyValuePair.Create(kv.Key,
        (JsonNode?)(kv.Value is VdfNode n ? n.ToJson() : JsonValue.Create((string)kv.Value)))));
}

/// <summary>Sortierung wie Python (nach Codepunkten, nicht nach UTF-16-Einheiten).</summary>
public sealed class PyStringComparer : IComparer<string>
{
    public static readonly PyStringComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
            return string.CompareOrdinal(x, y);
        var a = x.EnumerateRunes().GetEnumerator();
        var b = y.EnumerateRunes().GetEnumerator();
        while (true)
        {
            bool ha = a.MoveNext(), hb = b.MoveNext();
            if (!ha || !hb)
                return ha == hb ? 0 : ha ? 1 : -1;
            int c = a.Current.Value.CompareTo(b.Current.Value);
            if (c != 0)
                return c;
        }
    }
}
