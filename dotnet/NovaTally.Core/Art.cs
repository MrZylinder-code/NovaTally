using System.Buffers.Binary;
using System.IO.Compression;
using NovaTally.Core.Data;

namespace NovaTally.Core;

/// <summary>Spiel-Logos wie <c>novatally/art.py</c>: Programmsymbol aus der Spiel-EXE und eigene Bilder pro Spiel.
///
/// Dateien liegen neben der Datenbank im Ordner <c>art/</c>: <c>icon_&lt;id&gt;.png</c> (automatisch aus der EXE, nur
/// Windows) und <c>cover_&lt;id&gt;</c> (vom Nutzer gewählt: PNG, JPEG, WebP oder GIF). <c>icon_v</c>/<c>cover_v</c> in
/// <c>games</c> merken sich den Zeitpunkt (Cache-Schlüssel im Browser).</summary>
public static class Art
{
    public const int IconSize = 256;
    public const int MaxUpload = 10 * 1024 * 1024;
    public const int FindMaxDepth = 3;
    public const int FindMaxEntries = 20000;

    public static string ArtDir(Database db) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(db.Path))!, "art");

    public static string IconPath(Database db, long gameId) => System.IO.Path.Combine(ArtDir(db), $"icon_{gameId}.png");

    public static string CoverPath(Database db, long gameId) => System.IO.Path.Combine(ArtDir(db), $"cover_{gameId}");

    // ------------------------------------------------------------------ Bildformate
    private static ReadOnlySpan<byte> PngMagic => [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
    private static ReadOnlySpan<byte> JpegMagic => [0xff, 0xd8, 0xff];

    /// <summary>Bildtyp anhand der ersten Bytes – null, wenn es kein unterstütztes Bild ist.</summary>
    public static string? Sniff(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(PngMagic))
            return "image/png";
        if (data.StartsWith(JpegMagic))
            return "image/jpeg";
        if (data.StartsWith("RIFF"u8) && data.Length >= 12 && data[8..12].SequenceEqual("WEBP"u8))
            return "image/webp";
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
            return "image/gif";
        return null;
    }

    /// <summary>RGBA-Pixel (Zeilen von oben nach unten) als PNG.</summary>
    public static byte[] PngEncode(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length != width * height * 4)
            throw new ArgumentException("Pixelanzahl passt nicht zur Größe");
        int stride = width * 4;
        var raw = new byte[(stride + 1) * height];
        for (int y = 0; y < height; y++)
            rgba.Slice(y * stride, stride).CopyTo(raw.AsSpan(y * (stride + 1) + 1));
        using var zipped = new MemoryStream();
        using (var z = new ZLibStream(zipped, CompressionLevel.SmallestSize, leaveOpen: true))
            z.Write(raw);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8;  // Bit je Kanal
        ihdr[9] = 6;  // RGBA
        using var png = new MemoryStream();
        png.Write(PngMagic);
        Chunk(png, "IHDR"u8, ihdr);
        Chunk(png, "IDAT"u8, zipped.ToArray());
        Chunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> payload)
    {
        Span<byte> n = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(n, (uint)payload.Length);
        s.Write(n);
        s.Write(tag);
        s.Write(payload);
        uint crc = Crc32.Update(Crc32.Update(0xFFFFFFFF, tag), payload) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(n, crc);
        s.Write(n);
    }

    /// <summary>Windows liefert BGRA. Symbole ohne Alphakanal bekommen ihn aus der Maske (Maske schwarz = sichtbar).</summary>
    public static byte[] BgraToRgba(ReadOnlySpan<byte> bgra, ReadOnlySpan<byte> mask = default)
    {
        var output = new byte[bgra.Length];
        bool anyAlpha = false;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            output[i] = bgra[i + 2];
            output[i + 1] = bgra[i + 1];
            output[i + 2] = bgra[i];
            output[i + 3] = bgra[i + 3];
            anyAlpha |= bgra[i + 3] != 0;
        }
        if (!anyAlpha)
        {
            bool useMask = mask.Length == bgra.Length && mask.Length > 0;
            for (int i = 0; i + 3 < bgra.Length; i += 4)
                output[i + 3] = useMask ? (mask[i] != 0 ? (byte)0 : (byte)255) : (byte)255;
        }
        return output;
    }

    public static bool IsBlank(ReadOnlySpan<byte> rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4)
            if (rgba[i] != 0)
                return false;
        return true;
    }

    /// <summary>Eine der EXE-Dateien (Namen werden klein verglichen) im Spielordner suchen – flach zuerst, begrenzt.</summary>
    public static string? FindExe(string? folder, IEnumerable<string?> names, int maxDepth = FindMaxDepth, int maxEntries = FindMaxEntries)
    {
        var wanted = names.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(folder) || wanted.Count == 0 || !PyOsPath.IsDir(folder))
            return null;
        var level = new List<string> { folder };
        int seen = 0;
        for (int depth = 0; depth <= maxDepth; depth++)
        {
            var next = new List<string>();
            foreach (var d in level)
            {
                IEnumerable<FileSystemInfo> items;
                try
                {
                    items = new DirectoryInfo(d).EnumerateFileSystemInfos("*",
                        new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, MatchType = MatchType.Simple });
                    foreach (var e in items)
                    {
                        if (++seen > maxEntries)
                            return null;
                        var path = PyOsPath.Join(d, e.Name);
                        if (e is FileInfo && wanted.Contains(e.Name.ToLowerInvariant()))
                            return path;
                        if (e is DirectoryInfo && e.LinkTarget is null)
                            next.Add(path);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                }
            }
            level = next;
        }
        return null;
    }

    // ------------------------------------------------------------------ Speichern
    private static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    public static bool SaveIcon(Database db, long gameId, (int Width, int Height, byte[] Rgba) icon)
    {
        if (IsBlank(icon.Rgba))
            return false;
        Write(IconPath(db, gameId), PngEncode(icon.Width, icon.Height, icon.Rgba));
        db.SetArtVersion(gameId, "icon_v", (long)Math.Floor(db.Clock()));
        return true;
    }

    /// <summary>Eigenes Bild speichern. <see cref="ArgumentException"/> (wie ValueError) mit Text für die Oberfläche.</summary>
    public static void SaveCover(Database db, long gameId, byte[] data)
    {
        if (data.Length > MaxUpload)
            throw new ArgumentException("Das Bild ist zu groß (max. 10 MB).");
        if (Sniff(data) is null)
            throw new ArgumentException("Bitte ein PNG-, JPEG-, WebP- oder GIF-Bild wählen.");
        Write(CoverPath(db, gameId), data);
        db.SetArtVersion(gameId, "cover_v", (long)Math.Floor(db.Clock() * 1000));
    }

    public static void RemoveCover(Database db, long gameId)
    {
        try
        {
            File.Delete(CoverPath(db, gameId));
        }
        catch (DirectoryNotFoundException)
        {
        }
        db.SetArtVersion(gameId, "cover_v", null);
    }

    /// <summary>(Daten, Content-Type) für <c>/art/&lt;id&gt;/&lt;icon|cover&gt;</c> – null, wenn nicht vorhanden.</summary>
    public static (byte[] Data, string ContentType)? Read(Database db, long gameId, string kind)
    {
        var path = kind == "icon" ? IconPath(db, gameId) : CoverPath(db, gameId);
        byte[] data;
        try
        {
            // höchstens MaxUpload + 1 Byte wie f.read(MAX_UPLOAD + 1) – aber ohne 10-MB-Puffer für jedes kleine Symbol
            using var f = File.OpenRead(path);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int r;
            while (ms.Length <= MaxUpload && (r = f.Read(buf, 0, (int)Math.Min(buf.Length, MaxUpload + 1 - ms.Length))) > 0)
                ms.Write(buf, 0, r);
            data = ms.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var ctype = Sniff(data);
        return ctype is null ? null : (data, ctype);
    }

    private static class Crc32
    {
        private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
        {
            uint c = (uint)n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();

        public static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (var b in data)
                crc = Table[(crc ^ b) & 0xff] ^ (crc >> 8);
            return crc;
        }
    }
}

/// <summary>Liest Programmsymbole im Hintergrund – der Tracker wartet nie darauf.
///
/// Beim Spielstart (mit dem Pfad des laufenden Programms) höchstens ein Versuch pro Spiel und Programmlauf. Nachholen
/// für schon gespielte Spiele (Suche im Spielordner) nur einmal pro Spiel überhaupt – gemerkt in <c>icon_backfill</c>.</summary>
public sealed class IconFetcher(Database db, Func<string, (int, int, byte[])?>? extract = null, bool background = true,
                                Action<string, Exception?>? log = null)
{
    public const string BackfillSetting = "icon_backfill";

    private readonly Func<string, (int, int, byte[])?> _extract = extract ?? ExeIcon.Extract;
    private readonly Action<string, Exception?> _log = log ?? ((_, _) => { });
    private readonly HashSet<long> _tried = [];
    private readonly Lock _lock = new();

    /// <summary>Symbol für ein Spiel holen, falls es noch keines hat (<paramref name="exePath"/>: laufendes Programm).</summary>
    public void Request(long gameId, string? exePath)
    {
        lock (_lock)
        {
            if (!_tried.Add(gameId))
                return;
        }
        if (background)
            _ = Task.Run(() => Fetch(gameId, exePath));
        else
            Fetch(gameId, exePath);
    }

    /// <summary>Für schon gespielte Spiele ohne Symbol die EXE im Spielordner suchen (einmal pro Spiel).</summary>
    public void Backfill()
    {
        void Run()
        {
            try
            {
                var done = new SortedSet<long>(db.GetSetting<List<long>?>(BackfillSetting, null) ?? []);
                var todo = db.GamesWithoutIcon().Where(g => !done.Contains(g.Id)).ToList();
                foreach (var g in todo)
                {
                    Fetch(g.Id, null);
                    done.Add(g.Id);
                }
                if (todo.Count > 0)
                    db.SetSetting(BackfillSetting, done.ToList());
            }
            catch (Exception e)
            {
                _log("Symbole konnten nicht nachgeholt werden", e);
            }
        }
        if (background)
            _ = Task.Run(Run);
        else
            Run();
    }

    private string? ExeFor(Game game, string? exePath)
    {
        if (!string.IsNullOrEmpty(exePath) && PyOsPath.IsFile(exePath))
            return exePath;
        if (game.Key.StartsWith("exe:", StringComparison.Ordinal))
        {
            var path = game.Key["exe:".Length..];
            return PyOsPath.IsFile(path) ? path : null;
        }
        if (!string.IsNullOrEmpty(game.OnlyExe))  // z. B. LoL: das Symbol des Spiels, nicht das des Clients
        {
            var found = Art.FindExe(game.Path, [game.OnlyExe]);
            if (found is not null)
                return found;
        }
        return Art.FindExe(game.Path, db.GameExes(game.Id).Select(e => (string?)e.Exe));
    }

    private void Fetch(long gameId, string? exePath)
    {
        try
        {
            var game = db.Game(gameId);
            if (game is null || game.IconV is not (null or 0))
                return;
            var exe = ExeFor(game, exePath);
            if (exe is null)
                return;
            var img = _extract(exe);
            if (img is { } icon && Art.SaveIcon(db, gameId, icon))
                _log($"Symbol für {game.Name} aus {PyOsPath.Basename(PyPath.NormPath(exe))} gelesen", null);
        }
        catch (Exception e)
        {
            _log("Symbol konnte nicht gelesen werden", e);
        }
    }
}
