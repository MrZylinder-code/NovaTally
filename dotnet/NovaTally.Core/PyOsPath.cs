namespace NovaTally.Core;

/// <summary><c>os.path</c> wie in Python auf dem jeweiligen System (Windows: <c>ntpath</c>, sonst <c>posixpath</c>).
/// Die Bibliothek und die Einstellungen bilden Ordnernamen damit genau wie NovaTally 1.x.</summary>
public static class PyOsPath
{
    public static bool Windows => OperatingSystem.IsWindows();

    /// <summary><c>os.path.normpath</c>.</summary>
    public static string NormPath(string p) => Windows ? PyPath.NtNormPath(p) : PyPath.PosixNormPath(p);

    private static bool IsSep(char c) => c == '/' || (Windows && c == '\\');

    /// <summary><c>ntpath.splitroot</c> für beliebige Trenner (Ergebnis in Originalschreibweise).</summary>
    private static (string Drive, string Root, string Tail) NtSplit(string p)
    {
        var (d, r, _) = PyPath.NtSplitRoot(p.Replace('/', '\\'));
        return (p[..d.Length], p.Substring(d.Length, r.Length), p[(d.Length + r.Length)..]);
    }

    /// <summary><c>os.path.join(a, *parts)</c>.</summary>
    public static string Join(string a, params string[] parts)
    {
        if (!Windows)
        {
            var result = a;
            foreach (var b in parts)
            {
                if (b.StartsWith('/'))
                    result = b;
                else if (result.Length == 0 || result.EndsWith('/'))
                    result += b;
                else
                    result += "/" + b;
            }
            return result;
        }
        var (rDrive, rRoot, rPath) = NtSplit(a);
        foreach (var p in parts)
        {
            var (pDrive, pRoot, pPath) = NtSplit(p);
            if (pRoot.Length > 0)
            {
                if (pDrive.Length > 0 || rDrive.Length == 0)
                    rDrive = pDrive;
                rRoot = pRoot;
                rPath = pPath;
                continue;
            }
            if (pDrive.Length > 0 && pDrive != rDrive)
            {
                if (!string.Equals(pDrive, rDrive, StringComparison.OrdinalIgnoreCase))
                {
                    (rDrive, rRoot, rPath) = (pDrive, pRoot, pPath);
                    continue;
                }
                rDrive = pDrive;
            }
            if (rPath.Length > 0 && rPath[^1] != '\\' && rPath[^1] != '/')
                rPath += "\\";
            rPath += pPath;
        }
        if (rPath.Length > 0 && rRoot.Length == 0 && rDrive.Length > 0 && rDrive[^1] is not (':' or '\\' or '/'))
            return rDrive + "\\" + rPath;
        return rDrive + rRoot + rPath;
    }

    /// <summary><c>os.path.basename</c>.</summary>
    public static string Basename(string p)
    {
        if (Windows)
            p = p[PyPath.NtSplitRoot(p.Replace('/', '\\')).Drive.Length..];
        int i = p.Length;
        while (i > 0 && !IsSep(p[i - 1]))
            i--;
        return p[i..];
    }

    /// <summary><c>os.path.dirname</c>.</summary>
    public static string Dirname(string p)
    {
        if (Windows)
        {
            var drive = PyPath.NtSplitRoot(p.Replace('/', '\\')).Drive;
            var rest = p[drive.Length..];
            int i = rest.Length;
            while (i > 0 && !IsSep(rest[i - 1]))
                i--;
            var head = rest[..i];
            var trimmed = head.TrimEnd('/', '\\');
            return drive + (trimmed.Length > 0 ? trimmed : head);
        }
        int j = p.Length;
        while (j > 0 && p[j - 1] != '/')
            j--;
        var h = p[..j];
        if (h.Length > 0 && h.Trim('/').Length > 0)
            h = h.TrimEnd('/');
        return h;
    }

    /// <summary><c>os.path.isdir</c> (folgt Verknüpfungen, Fehler = False).</summary>
    public static bool IsDir(string p)
    {
        try
        {
            return p.Length > 0 && p.IndexOf('\0') < 0 && Directory.Exists(p);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary><c>os.path.isfile</c>.</summary>
    public static bool IsFile(string? p)
    {
        try
        {
            return !string.IsNullOrEmpty(p) && p.IndexOf('\0') < 0 && File.Exists(p);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
