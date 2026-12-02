namespace NovaTally.Core;

/// <summary>Pfade so vergleichbar machen wie Python (<c>os.path.normcase(os.path.normpath(p))</c>).
/// Schlüssel manueller Spiele (<c>exe:&lt;pfad&gt;</c>) müssen in C# und Python gleich aussehen.</summary>
public static class PyPath
{
    /// <summary>Wie <c>db.norm_path</c>: unter Windows Kleinschreibung und Backslashes, sonst nur normalisiert.</summary>
    public static string NormPath(string path) => NormPath(path, OperatingSystem.IsWindows());

    public static string NormPath(string path, bool windows) =>
        windows ? NtNormPath(path).ToLowerInvariant() : PosixNormPath(path);

    /// <summary><c>posixpath.normpath</c>.</summary>
    public static string PosixNormPath(string path)
    {
        if (path.Length == 0)
            return ".";
        int initial = path.StartsWith('/') ? (path.StartsWith("//") && !path.StartsWith("///") ? 2 : 1) : 0;
        var comps = new List<string>();
        foreach (var comp in path.Split('/'))
        {
            if (comp.Length == 0 || comp == ".")
                continue;
            if (comp != ".." || (initial == 0 && comps.Count == 0) || (comps.Count > 0 && comps[^1] == ".."))
                comps.Add(comp);
            else if (comps.Count > 0)
                comps.RemoveAt(comps.Count - 1);
        }
        var result = new string('/', initial) + string.Join('/', comps);
        return result.Length == 0 ? "." : result;
    }

    /// <summary><c>ntpath.normpath</c> (Laufwerksbuchstaben und UNC-Pfade).</summary>
    public static string NtNormPath(string path)
    {
        path = path.Replace('/', '\\');
        var (drive, root, rest) = NtSplitRoot(path);
        var prefix = drive + root;
        var comps = rest.Split('\\').ToList();
        int i = 0;
        while (i < comps.Count)
        {
            if (comps[i].Length == 0 || comps[i] == ".")
                comps.RemoveAt(i);
            else if (comps[i] == "..")
            {
                if (i > 0 && comps[i - 1] != "..")
                {
                    comps.RemoveRange(i - 1, 2);
                    i--;
                }
                else if (i == 0 && root.Length > 0)
                    comps.RemoveAt(i);
                else
                    i++;
            }
            else
                i++;
        }
        if (prefix.Length == 0 && comps.Count == 0)
            comps.Add(".");
        return prefix + string.Join('\\', comps);
    }

    /// <summary><c>ntpath.splitroot</c> für Pfade, deren Trenner schon Backslashes sind.</summary>
    internal static (string Drive, string Root, string Tail) NtSplitRoot(string p)
    {
        if (p.Length > 0 && p[0] == '\\')
        {
            if (p.Length > 1 && p[1] == '\\')
            {
                // UNC: \\server\share\rest (bzw. \\?\UNC\server\share\rest)
                int start = p.Length >= 8 && p[..8].ToUpperInvariant() == "\\\\?\\UNC\\" ? 8 : 2;
                int index = p.IndexOf('\\', start);
                if (index == -1)
                    return (p, "", "");
                int index2 = p.IndexOf('\\', index + 1);
                if (index2 == -1)
                    return (p, "", "");
                return (p[..index2], p.Substring(index2, 1), p[(index2 + 1)..]);
            }
            return ("", p[..1], p[1..]);
        }
        if (p.Length > 1 && p[1] == ':')
        {
            if (p.Length > 2 && p[2] == '\\')
                return (p[..2], p.Substring(2, 1), p[3..]);
            return (p[..2], "", p[2..]);
        }
        return ("", "", p);
    }
}
