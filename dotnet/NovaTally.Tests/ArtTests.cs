using System.Buffers.Binary;
using System.IO.Compression;
using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

/// <summary>Spiel-Logos: PNG, Bildtyp, EXE-Suche, Symbole holen (übertragen aus <c>BildformatTest</c> und <c>SymbolTest</c>).</summary>
public sealed class ArtTests : IDisposable
{
    private readonly TempDb _t = new();
    private readonly List<string> _calls = [];

    private Database Db => _t.Db;
    private string Root => _t.Dir;

    public void Dispose() => _t.Dispose();

    /// <summary>Minimaler PNG-Leser für die eigenen PNGs (RGBA, Filter 0) – prüft auch die CRCs.</summary>
    public static (int W, int H, byte[] Px) PngPixels(byte[] data)
    {
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], data[..8]);
        int pos = 8, w = 0, h = 0;
        using var idat = new MemoryStream();
        while (pos < data.Length)
        {
            int n = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
            var tagAndPayload = data.AsSpan(pos + 4, 4 + n);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 8 + n));
            Assert.Equal(Crc32(tagAndPayload), crc);
            var tag = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
            if (tag == "IHDR")
            {
                w = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 8));
                h = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 12));
            }
            else if (tag == "IDAT")
                idat.Write(data, pos + 8, n);
            pos += 12 + n;
        }
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var bytes = raw.ToArray();
        var px = new List<byte>();
        for (int y = 0; y < h; y++)
        {
            Assert.Equal(0, bytes[y * (w * 4 + 1)]);
            px.AddRange(bytes.AsSpan(y * (w * 4 + 1) + 1, w * 4).ToArray());
        }
        return (w, h, px.ToArray());
    }

    /// <summary>CRC-32 wie <c>zlib.crc32</c> (bitweise, unabhängig von der Umsetzung in <see cref="Art"/>).</summary>
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFF;
    }

    public static (int, int, byte[]) FakeIcon(int w = 4, int h = 3) =>
        (w, h, Enumerable.Repeat(new byte[] { 200, 40, 30, 255 }, w * h).SelectMany(x => x).ToArray());

    private (int, int, byte[])? Extract(string path)
    {
        lock (_calls)
            _calls.Add(path);
        return FakeIcon();
    }

    private string MakeExe(params string[] parts)
    {
        var p = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, "MZ"u8.ToArray());
        return p;
    }

    [Fact]
    public void Png_selbst_kodiert()
    {
        var rgba = Enumerable.Range(0, 48).Select(i => (byte)i).ToArray();
        var (w, h, px) = PngPixels(Art.PngEncode(4, 3, rgba));
        Assert.Equal((4, 3), (w, h));
        Assert.Equal(rgba, px);
        Assert.Throws<ArgumentException>(() => Art.PngEncode(4, 4, rgba));
    }

    [Fact]
    public void Bgra_und_maske()
    {
        byte[] bgra = [1, 2, 3, 200, 4, 5, 6, 0];
        Assert.Equal([3, 2, 1, 200, 6, 5, 4, 0], Art.BgraToRgba(bgra));
        // alte Symbole ohne Alphakanal: Maske schwarz = sichtbar, weiß = durchsichtig
        byte[] old = [1, 2, 3, 0, 4, 5, 6, 0];
        byte[] mask = [0, 0, 0, 0, 255, 255, 255, 0];
        Assert.Equal([3, 2, 1, 255, 6, 5, 4, 0], Art.BgraToRgba(old, mask));
        var noMask = Art.BgraToRgba(old);
        Assert.Equal((255, 255), (noMask[3], noMask[7]));
        Assert.True(Art.IsBlank(new byte[8]));
        Assert.False(Art.IsBlank(bgra));
    }

    [Fact]
    public void Bildtyp_erkennen()
    {
        var (w, h, px) = FakeIcon();
        Assert.Equal("image/png", Art.Sniff(Art.PngEncode(w, h, px)));
        Assert.Equal("image/jpeg", Art.Sniff([0xFF, 0xD8, 0xFF, 0xE0, (byte)'r']));
        Assert.Equal("image/webp", Art.Sniff("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Equal("image/gif", Art.Sniff("GIF89a..."u8));
        Assert.Equal("image/gif", Art.Sniff("GIF87a"u8));
        Assert.Null(Art.Sniff("<svg onload=alert(1)>"u8));
        Assert.Null(Art.Sniff([(byte)'M', (byte)'Z', 0x90, 0]));
        Assert.Null(Art.Sniff("RIFF\0\0\0\0WAVE"u8));
        Assert.Null(Art.Sniff([]));
    }

    [Fact]
    public void Exe_suchen_flach_zuerst_und_begrenzt()
    {
        var deep = MakeExe("game", "a", "b", "c", "d", "PathOfExile.exe");
        var flat = MakeExe("game", "bin", "PathOfExile.exe");
        var folder = Path.Combine(Root, "game");
        Assert.Equal(flat, Art.FindExe(folder, ["pathofexile.exe"]));
        File.Delete(flat);
        Assert.Null(Art.FindExe(folder, ["pathofexile.exe"]));  // zu tief (Tiefe 4)
        Assert.Equal(deep, Art.FindExe(folder, ["pathofexile.exe"], maxDepth: 4));
        Assert.Null(Art.FindExe(folder, ["pathofexile.exe"], maxDepth: 4, maxEntries: 3));
        Assert.Null(Art.FindExe(Path.Combine(Root, "fehlt"), ["x.exe"]));
        Assert.Null(Art.FindExe(folder, []));
        Assert.Null(Art.FindExe(null, ["x.exe"]));
        Assert.Equal(deep, Art.FindExe(folder, [null, "", "PATHOFEXILE.EXE"], maxDepth: 4));
    }

    [Fact]
    public void Kein_symbol_kein_absturz()
    {
        var exe = MakeExe("Spiel", "spiel.exe");
        var g = Db.GetOrCreateGame("exe:" + exe, "Spiel", "manual");
        foreach (var result in new (int, int, byte[])?[] { null, (2, 1, new byte[8]) })  // keins / komplett durchsichtig
        {
            new IconFetcher(Db, _ => result, background: false).Request(g.Id, exe);
            Assert.Null(Db.Game(g.Id)!.IconV);
        }
        var logs = new List<string>();
        new IconFetcher(Db, _ => throw new IOException("kaputt"), background: false, log: (m, _) => logs.Add(m)).Request(g.Id, exe);
        Assert.Null(Db.Game(g.Id)!.IconV);  // wird nur geloggt
        Assert.Single(logs);
    }

    [Fact]
    public void Symbol_beim_spielstart_einmal()
    {
        var exe = MakeExe("Grinding Gear Games", "Path of Exile", "PathOfExile.exe");
        var g = Db.GetOrCreateGame("folder:poe", "Path of Exile", "ggg", null, Path.GetDirectoryName(exe));
        Db.Clock = () => 1000;
        var fetcher = new IconFetcher(Db, Extract, background: false);
        fetcher.Request(g.Id, exe);
        fetcher.Request(g.Id, exe);  // ein Versuch pro Spiel und Programmlauf
        Assert.Equal([exe], _calls);
        Assert.Equal(1000, Db.Game(g.Id)!.IconV);
        var (w, h, _) = PngPixels(File.ReadAllBytes(Art.IconPath(Db, g.Id)));
        Assert.Equal((4, 3), (w, h));
        new IconFetcher(Db, Extract, background: false).Request(g.Id, exe);  // hat schon ein Symbol
        Assert.Single(_calls);
    }

    [Fact]
    public void Symbol_im_hintergrund()
    {
        var exe = MakeExe("Spiel", "spiel.exe");
        var g = Db.GetOrCreateGame("exe:" + exe, "Spiel", "manual");
        new IconFetcher(Db, Extract, background: true).Request(g.Id, null);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (Db.Game(g.Id)!.IconV is null && DateTime.UtcNow < until)
            Thread.Sleep(20);
        Assert.NotNull(Db.Game(g.Id)!.IconV);
    }

    [Fact]
    public void Nachholen_fuer_alte_spiele()
    {
        var folder = Path.Combine(Root, "Riot Games", "League of Legends");
        MakeExe("Riot Games", "League of Legends", "LeagueClient.exe");
        var match = MakeExe("Riot Games", "League of Legends", "Game", "League of Legends.exe");
        var lol = Db.GetOrCreateGame("folder:lol", "League of Legends", "riot", null, folder);
        var manualExe = MakeExe("Tools", "emu.exe");
        var manual = Db.AddManualGame(manualExe, "Emulator");
        var nie = Db.GetOrCreateGame("folder:nie", "Nie gespielt", "custom", null, folder);
        foreach (var g in new[] { lol, manual, nie })
            Db.RecordExe(g.Key, "leagueclient.exe", "LeagueClient.exe", 1);
        foreach (var g in new[] { lol, manual })
        {
            long sid = Db.StartSession(g.Id, 0);
            Db.EndSession(sid, 3600);
        }
        Assert.Equal(new[] { lol.Id, manual.Id }.Order(), Db.GamesWithoutIcon().Select(g => g.Id).Order());
        new IconFetcher(Db, Extract, background: false).Backfill();
        // LoL: nur das Match-Programm (only_exe) liefert das Symbol, nicht der Client
        Assert.Equal(new[] { match, PyPath.NormPath(manualExe) }.Order(StringComparer.Ordinal), _calls.Order(StringComparer.Ordinal));
        Assert.Empty(Db.GamesWithoutIcon());
    }

    [Fact]
    public void Ordnersuche_nur_einmal_pro_spiel()
    {
        // Ohne Treffer wird der Spielordner nicht bei jedem Start erneut durchsucht – beim echten Spielstart aber schon.
        var folder = Path.Combine(Root, "Spiel");
        var exe = MakeExe("Spiel", "bin", "spiel.exe");
        var g = Db.GetOrCreateGame("folder:spiel", "Spiel", "custom", null, folder);
        Db.RecordExe(g.Key, "spiel.exe", "spiel.exe", 1);
        long sid = Db.StartSession(g.Id, 0);
        Db.EndSession(sid, 3600);
        var calls = new List<string>();
        (int, int, byte[])? None(string p)
        {
            calls.Add(p);
            return null;  // z. B. EXE ohne Symbol
        }
        new IconFetcher(Db, None, background: false).Backfill();
        Assert.Equal([exe], calls);
        Assert.Equal($"[{g.Id}]", Db.GetSettingJson(IconFetcher.BackfillSetting)!.ToJsonString());
        new IconFetcher(Db, None, background: false).Backfill();  // nächster Programmstart
        Assert.Equal([exe], calls);  // nicht noch einmal gesucht
        var fetcher = new IconFetcher(Db, Extract, background: false);
        fetcher.Backfill();
        fetcher.Request(g.Id, exe);  // Spiel läuft: direkter Versuch klappt
        Assert.Equal([exe], _calls);
        Assert.NotNull(Db.Game(g.Id)!.IconV);
    }

    [Fact]
    public void Eigenes_bild_speichern_lesen_entfernen()
    {
        var g = Db.GetOrCreateGame("folder:x", "X", "custom");
        Db.Clock = () => 1234.5678;
        Assert.Null(Art.Read(Db, g.Id, "cover"));
        Assert.Equal("Bitte ein PNG-, JPEG-, WebP- oder GIF-Bild wählen.",
                     Assert.Throws<ArgumentException>(() => Art.SaveCover(Db, g.Id, "<svg/>"u8.ToArray())).Message);
        Assert.Equal("Das Bild ist zu groß (max. 10 MB).",
                     Assert.Throws<ArgumentException>(() => Art.SaveCover(Db, g.Id, new byte[Art.MaxUpload + 1])).Message);
        var gif = "GIF89a"u8.ToArray();
        Art.SaveCover(Db, g.Id, gif);
        Assert.Equal(1234567, Db.Game(g.Id)!.CoverV);
        var read = Art.Read(Db, g.Id, "cover")!.Value;
        Assert.Equal(gif, read.Data);
        Assert.Equal("image/gif", read.ContentType);
        Assert.False(File.Exists(Art.CoverPath(Db, g.Id) + ".tmp"));
        Art.RemoveCover(Db, g.Id);
        Assert.Null(Db.Game(g.Id)!.CoverV);
        Assert.Null(Art.Read(Db, g.Id, "cover"));
        Art.RemoveCover(Db, g.Id);  // zweimal geht
        // größere Datei (von Hand abgelegt): gelesen wird wie f.read(MAX_UPLOAD + 1) höchstens ein Byte mehr als erlaubt
        var big = new byte[Art.MaxUpload + 5000];
        "GIF89a"u8.CopyTo(big);
        File.WriteAllBytes(Art.CoverPath(Db, g.Id), big);
        Assert.Equal(Art.MaxUpload + 1, Art.Read(Db, g.Id, "cover")!.Value.Data.Length);
        File.Delete(Art.CoverPath(Db, g.Id));
        Assert.False(Art.SaveIcon(Db, g.Id, (1, 1, new byte[4])));  // durchsichtig: nicht gespeichert
        Assert.Null(Art.Read(Db, g.Id, "icon"));
    }

    [Fact]
    public void Echtes_windows_symbol()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(ExeIcon.Extract(MakeExe("x.exe")));  // ohne Windows: nie ein Symbol, nie ein Absturz
            return;
        }
        var windir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
        foreach (var exe in new[] { Path.Combine(windir, "explorer.exe"), Path.Combine(windir, "notepad.exe") })
        {
            var icon = ExeIcon.Extract(exe);
            Assert.NotNull(icon);
            var (w, h, rgba) = icon.Value;
            Assert.True(Math.Min(w, h) >= 32, exe);
            Assert.Equal(w * h * 4, rgba.Length);
            Assert.False(Art.IsBlank(rgba), exe);
            PngPixels(Art.PngEncode(w, h, rgba));
        }
        // Datei ohne Symbol / gar keine EXE: null statt Absturz
        var txt = Path.Combine(Root, "kein.exe");
        File.WriteAllText(txt, "kein Programm");
        Assert.Null(ExeIcon.Extract(txt));
        Assert.Null(ExeIcon.Extract(Path.Combine(Root, "fehlt.exe")));
    }
}
