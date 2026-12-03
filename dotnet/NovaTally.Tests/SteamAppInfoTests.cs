using System.Text;
using NovaTally.Core.Library;

namespace NovaTally.Tests;

/// <summary>Kleine, selbst gebaute <c>appinfo.vdf</c>-Dateien im Format, wie Steam sie schreibt.</summary>
public static class AppInfoFile
{
    /// <summary>Eine App: appid, Name (null: ohne „common/name“), Art.</summary>
    public sealed record App(uint Appid, string? Name, string? Type = "Game", byte[]? RawKv = null);

    public static byte[] Build(uint magic, params App[] apps)
    {
        bool v29 = magic == SteamAppInfo.Magic29;
        var strings = new List<string>();
        int Str(string s)
        {
            int i = strings.IndexOf(s);
            if (i < 0)
            {
                strings.Add(s);
                i = strings.Count - 1;
            }
            return i;
        }
        void Key(BinaryWriter w, string k)
        {
            if (v29)
                w.Write((uint)Str(k));
            else
                CStr(w, k);
        }
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(magic);
        w.Write(1u);  // Universe
        long tablePos = 0;
        if (v29)
        {
            tablePos = ms.Position;
            w.Write(0L);
        }
        foreach (var app in apps)
        {
            using var kvs = new MemoryStream();
            using (var kv = new BinaryWriter(kvs, Encoding.UTF8, leaveOpen: true))
            {
                if (app.RawKv is not null)
                    kv.Write(app.RawKv);
                else
                {
                    kv.Write((byte)0x00); Key(kv, "appinfo");
                    kv.Write((byte)0x02); Key(kv, "appid"); kv.Write((int)app.Appid);
                    kv.Write((byte)0x00); Key(kv, "common");
                    if (app.Name is not null)
                    {
                        kv.Write((byte)0x01); Key(kv, "name"); CStr(kv, app.Name);
                    }
                    kv.Write((byte)0x07); Key(kv, "gameid"); kv.Write((ulong)app.Appid);
                    if (app.Type is not null)
                    {
                        kv.Write((byte)0x01); Key(kv, "type"); CStr(kv, app.Type);
                    }
                    kv.Write((byte)0x08);  // common
                    kv.Write((byte)0x00); Key(kv, "extended");
                    kv.Write((byte)0x01); Key(kv, "developer"); CStr(kv, "Jemand");
                    kv.Write((byte)0x08);
                    kv.Write((byte)0x08);  // appinfo
                    kv.Write((byte)0x08);  // Wurzel
                }
            }
            var head = new byte[4 + 4 + 8 + 20 + 4 + (magic == SteamAppInfo.Magic27 ? 0 : 20)];
            w.Write(app.Appid);
            w.Write((uint)(head.Length + kvs.Length));
            w.Write(head);
            w.Write(kvs.ToArray());
        }
        w.Write(0u);  // Ende der Apps
        if (v29)
        {
            long at = ms.Position;
            w.Write((uint)strings.Count);
            foreach (var s in strings)
                CStr(w, s);
            ms.Position = tablePos;
            w.Write(at);
        }
        w.Flush();
        return ms.ToArray();
    }

    private static void CStr(BinaryWriter w, string s)
    {
        w.Write(Encoding.UTF8.GetBytes(s));
        w.Write((byte)0);
    }
}

public sealed class SteamAppInfoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "novatally-appinfo-" + Guid.NewGuid().ToString("N"));

    public SteamAppInfoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private string Write(byte[] data)
    {
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".vdf");
        File.WriteAllBytes(f, data);
        return f;
    }

    private static HashSet<string> Ids(params string[] ids) => ids.ToHashSet(StringComparer.Ordinal);

    public static TheoryData<uint> Versions => [SteamAppInfo.Magic27, SteamAppInfo.Magic28, SteamAppInfo.Magic29];

    [Theory]
    [MemberData(nameof(Versions))]
    public void Namen_aus_allen_bekannten_versionen(uint magic)
    {
        var f = Write(AppInfoFile.Build(magic, new AppInfoFile.App(10, "Counter-Strike"), new AppInfoFile.App(620, "Portal 2"),
                                        new AppInfoFile.App(1493710, "Proton Experimental", "Tool"), new AppInfoFile.App(70, "Half-Life – Ümläut ✓")));
        var names = SteamAppInfo.ReadNames(f, Ids("620", "1493710", "70", "999"));
        Assert.Equal(3, names.Count);  // 999 gibt es nicht, 10 war nicht gefragt
        Assert.Equal(new SteamAppName("Portal 2", "Game"), names["620"]);
        Assert.Equal(new SteamAppName("Proton Experimental", "Tool"), names["1493710"]);
        Assert.Equal("Half-Life – Ümläut ✓", names["70"].Name);
    }

    [Fact]
    public void App_ohne_namen_fehlt()
    {
        var f = Write(AppInfoFile.Build(SteamAppInfo.Magic29, new AppInfoFile.App(5, null), new AppInfoFile.App(6, "   "), new AppInfoFile.App(7, "Sieben", null)));
        var names = SteamAppInfo.ReadNames(f, Ids("5", "6", "7"));
        Assert.Equal(["7"], names.Keys);
        Assert.Null(names["7"].Type);
    }

    [Fact]
    public void Fehlende_leere_und_unbekannte_dateien()
    {
        var logged = new List<string>();
        void Log(string m, Exception e) => logged.Add(m + ": " + e.Message);
        Assert.Empty(SteamAppInfo.ReadNames(Path.Combine(_dir, "fehlt.vdf"), Ids("1"), Log));
        Assert.Empty(SteamAppInfo.ReadNames(Write([]), Ids("1"), Log));
        Assert.Empty(SteamAppInfo.ReadNames(Write([1, 2, 3]), Ids("1"), Log));
        // eine (noch) unbekannte Version: nichts lesen statt raten
        var future = AppInfoFile.Build(SteamAppInfo.Magic29, new AppInfoFile.App(1, "Eins"));
        future[0] = 0x2A;
        Assert.Empty(SteamAppInfo.ReadNames(Write(future), Ids("1"), Log));
        Assert.Contains(logged, m => m.Contains("0x0756442A"));
        Assert.Empty(SteamAppInfo.ReadNames(Write(AppInfoFile.Build(SteamAppInfo.Magic28)), Ids("1"), Log));
        Assert.Empty(SteamAppInfo.ReadNames(Write(AppInfoFile.Build(SteamAppInfo.Magic28, new AppInfoFile.App(1, "Eins"))), Ids(), Log));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Abgeschnittene_datei_liefert_was_lesbar_war(uint magic)
    {
        var full = AppInfoFile.Build(magic, new AppInfoFile.App(1, "Eins"), new AppInfoFile.App(2, "Zwei"), new AppInfoFile.App(3, "Drei"));
        var logged = 0;
        for (int cut = 0; cut < full.Length; cut++)
        {
            var names = SteamAppInfo.ReadNames(Write(full[..cut]), Ids("1", "2", "3"), (_, _) => logged++);
            Assert.True(names.Count <= 3);
            Assert.All(names, kv => Assert.Equal(kv.Key switch { "1" => "Eins", "2" => "Zwei", _ => "Drei" }, kv.Value.Name));
        }
        Assert.True(logged > 0);
    }

    [Fact]
    public void Zufaellige_bytes_werfen_nie()
    {
        var rng = new Random(7);
        var good = AppInfoFile.Build(SteamAppInfo.Magic29, new AppInfoFile.App(1, "Eins"), new AppInfoFile.App(2, "Zwei"), new AppInfoFile.App(3, "Drei"));
        for (int i = 0; i < 300; i++)
        {
            var bad = (byte[])good.Clone();
            for (int k = 0; k < 1 + i % 5; k++)
                bad[8 + rng.Next(bad.Length - 8)] = (byte)rng.Next(256);
            SteamAppInfo.ReadNames(Write(bad), Ids("1", "2", "3"));  // darf nicht werfen
        }
    }

    [Fact]
    public void Kaputter_eintrag_wird_uebersprungen()
    {
        // Eintrag 2 hat einen unbekannten Typ in den Daten, seine Größe stimmt aber – 1 und 3 bleiben lesbar
        var f = Write(AppInfoFile.Build(SteamAppInfo.Magic28, new AppInfoFile.App(1, "Eins"), new AppInfoFile.App(2, null, RawKv: [0x00, (byte)'a', 0, 0x42, (byte)'b', 0]),
                                        new AppInfoFile.App(3, "Drei")));
        var names = SteamAppInfo.ReadNames(f, Ids("1", "2", "3"));
        Assert.Equal(["1", "3"], names.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Gesperrte_datei_kann_trotzdem_gelesen_werden()
    {
        // Steam hält die Datei zum Schreiben offen
        var f = Write(AppInfoFile.Build(SteamAppInfo.Magic29, new AppInfoFile.App(1, "Eins")));
        using var held = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal("Eins", SteamAppInfo.ReadNames(f, Ids("1"))["1"].Name);
    }

    [Fact]
    public void Pfad_im_steam_ordner()
    {
        Assert.EndsWith(Path.Combine("appcache", "appinfo.vdf"), SteamAppInfo.PathIn(_dir));
    }
}
