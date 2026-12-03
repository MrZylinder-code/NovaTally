using System.Numerics;
using NovaTally.Core;
using NovaTally.Core.Library;

namespace NovaTally.Tests;

/// <summary>Spielebibliothek (übertragen aus <c>LibraryTest</c> und <c>SteamSpielzeitTest</c>, dazu die
/// Registry-Quellen mit <see cref="FakeRegistry"/>).</summary>
public sealed class LibraryTests : IDisposable
{
    private readonly string _tmp = Directory.CreateTempSubdirectory("novatally-lib-").FullName;
    private static readonly string Sep = Path.DirectorySeparatorChar.ToString();

    public void Dispose() => Directory.Delete(_tmp, true);

    private static GameLibrary Lib(FakeRegistry? reg = null, Dictionary<string, string>? env = null,
                                   IReadOnlyList<string>? drives = null) =>
        new(reg is not null, reg, () => drives ?? [], k => env?.GetValueOrDefault(k));

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Steam()
    {
        var steam = Path.Combine(_tmp, "Steam");
        var lib2 = Path.Combine(_tmp, "Bib2");
        Write(Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
              $"\"libraryfolders\"\n{{\n \"0\"\n {{\n  \"path\"  \"{steam.Replace("\\", "\\\\")}\"\n }}\n \"1\"\n {{\n  \"path\"  \"{lib2.Replace("\\", "\\\\")}\"\n }}\n}}\n");

        void Acf(string folder, string appid, string name, string inst) =>
            Write(Path.Combine(folder, "steamapps", $"appmanifest_{appid}.acf"),
                  $"\"AppState\"\n{{\n \"appid\"  \"{appid}\"\n \"name\"  \"{name}\"\n \"installdir\"  \"{inst}\"\n}}\n");

        Acf(steam, "730", "Counter-Strike 2", "Counter-Strike Global Offensive");
        Acf(steam, "228980", "Steamworks Common Redistributables", "Steamworks Shared");
        Acf(lib2, "1145350", "Hades II", "Hades II");
        Acf(lib2, "1493710", "Proton Experimental", "Proton - Experimental");
        Acf(lib2, "431960", "Wallpaper Engine", "wallpaper_engine");
        Acf(lib2, "999", "Ohne Ordner", "");
        var games = Lib().SteamGames(steam);
        Assert.Equal(["Counter-Strike 2", "Hades II"], games.Select(g => g.Name).Order(StringComparer.Ordinal));
        var hades = games.Single(g => g.Appid == "1145350");
        Assert.Equal(Path.Combine(lib2, "steamapps", "common", "Hades II"), hades.Folder);
        Assert.Equal("steam:1145350", hades.Key);
        Assert.Equal("steam", hades.Source);
        Assert.Empty(Lib().SteamGames(Path.Combine(_tmp, "fehlt")));
        Assert.Empty(Lib().SteamGames(null));  // ohne Windows kein Registry-Pfad
    }

    [Fact]
    public void Vdf_backslashes()
    {
        const string text = "\"path\"\t\t\"D:\\\\SteamLibrary\"\n\"path\" \"C:\\\\Program Files (x86)\\\\Steam\"";
        Assert.Equal(["D:\\SteamLibrary", "C:\\Program Files (x86)\\Steam"], GameLibrary.ParseLibraryFolders(text));
    }

    [Fact]
    public void Acf_lesen()
    {
        // wie Python: erster Treffer, Groß-/Kleinschreibung egal, Wert endet am ersten Anführungszeichen
        var info = GameLibrary.ParseAcf("\"AppState\"\n{\n \"appid\" \"7\"\n \"Name\" \"x\"\n \"name\" \"Spiel\"\n}");
        Assert.Equal(new Dictionary<string, string> { ["appid"] = "7", ["name"] = "x" }, info);
        Assert.Equal("D:\\Spiele", GameLibrary.ParseAcf("\"installdir\" \"D:\\\\Spiele\"")["installdir"]);
    }

    [Fact]
    public void Epic()
    {
        File.WriteAllText(Path.Combine(_tmp, "a.item"),
                          """{"DisplayName": "Fortnite", "InstallLocation": "/x/Fortnite", "AppName": "Fortnite"}""");
        File.WriteAllText(Path.Combine(_tmp, "b.item"), "kaputt");
        File.WriteAllText(Path.Combine(_tmp, "c.item"),
                          """{"DisplayName": "UE", "InstallLocation": "/x/UE_5.3", "AppName": "UE_5.3"}""");
        File.WriteAllText(Path.Combine(_tmp, "d.item"),
                          """{"DisplayName": "Tool", "InstallLocation": "/x/Tool", "bIsExecutable": false}""");
        File.WriteAllText(Path.Combine(_tmp, "e.item"), """{"DisplayName": "", "InstallLocation": "/x/Leer"}""");
        var games = Lib().EpicGames(_tmp);
        Assert.Equal([("Fortnite", "epic:fortnite", "epic")], games.Select(g => (g.Name, g.Key, g.Source)));
        Assert.Empty(Lib().EpicGames());  // ohne Windows kein Standardordner
    }

    [Fact]
    public void Epic_kein_objekt_laesst_die_quelle_scheitern()
    {
        // wie Python (AttributeError): der Gesamtscan fängt das ab und macht mit den anderen Quellen weiter
        File.WriteAllText(Path.Combine(_tmp, "a.item"), "[1, 2]");
        Assert.Throws<InvalidOperationException>(() => Lib().EpicGames(_tmp));
    }

    [Fact]
    public void Installierte_programme()
    {
        var root = Sep + "pf86";
        var poe = Path.Combine(root, "Grinding Gear Games", "Path of Exile");
        var entries = new UninstallEntry[]
        {
            // Standalone-Client: Ordner nur über das Symbol bekannt
            new("Path of Exile", "Grinding Gear Games", null, $"\"{Path.Combine(poe, "PathOfExile.exe")}\",0"),
            new("Diablo IV", "Blizzard Entertainment", Path.Combine(root, "Diablo IV") + Sep),
            new("Dragon Age: Origins", "Electronic Arts", Path.Combine(root, "Dragon Age")),
            // nicht als Spiel zählen:
            new("Riot Vanguard", "Riot Games, Inc.", Path.Combine(root, "Riot Vanguard")),
            new("Battle.net", "Blizzard Entertainment", Path.Combine(root, "Battle.net")),
            new("EA app", "Electronic Arts", Path.Combine(root, "EA")),
            new("Origin", "Electronic Arts", Path.Combine(root, "Origin")),
            new("Rockstar Games Launcher", "Rockstar Games", Path.Combine(root, "Rockstar Games", "Launcher")),
            new("Notepad++", "Notepad++ Team", Path.Combine(root, "npp")),
            new("Kaputt", "Blizzard Entertainment", Sep),
            new("Ohne Ort", "Wargaming.net", "", "x.ico"),
            new(null, "Blizzard Entertainment", Path.Combine(root, "X")),
        };
        var games = Lib().UninstallGames(entries);
        Assert.Equal([("Path of Exile", "ggg"), ("Diablo IV", "battlenet"), ("Dragon Age: Origins", "ea")],
                     games.Select(g => (g.Name, g.Source)));
        Assert.Equal(poe, games[0].Folder);
        Assert.Equal(Path.Combine(root, "Diablo IV"), games[1].Folder);  // ohne abschließenden Trenner
    }

    [Fact]
    public void Zu_allgemeine_ordner()
    {
        Assert.True(Lib().IsTooGeneric(Sep));
        Assert.True(Lib().IsTooGeneric(Sep + "Games"));
        Assert.False(Lib().IsTooGeneric(Path.Combine(Sep + "Games", "Path of Exile")));
        var programme = Path.Combine(Sep + "x", "Programme");
        var lib = Lib(env: new() { ["ProgramFiles"] = programme });
        Assert.True(lib.IsTooGeneric(programme + Sep));
        Assert.False(Lib().IsTooGeneric(programme + Sep));
    }

    [Fact]
    public void Nur_feste_laufwerke()
    {
        // Bitmaske: A, C, D, E, Z vorhanden
        long mask = (1 << 0) | (1 << 2) | (1 << 3) | (1 << 4) | (1 << 25);
        var types = new Dictionary<string, int> { ["C:\\"] = 3, ["D:\\"] = 5, ["E:\\"] = 2, ["Z:\\"] = 4 };
        Assert.Equal(["C:\\"], GameLibrary.FixedDrives(mask, r => types.GetValueOrDefault(r)));
    }

    [Fact]
    public void Unterordner()
    {
        foreach (var n in new[] { "Spiel A", "Riot Client", "Launcher", "Spiel B", ".versteckt", "Ärger", "Zeta" })
            Directory.CreateDirectory(Path.Combine(_tmp, n));
        File.WriteAllText(Path.Combine(_tmp, "datei.txt"), "x");
        var games = GameLibrary.SubfolderGames(_tmp, "custom");
        Assert.Equal(["Spiel A", "Spiel B", "Zeta", "Ärger"], games.Select(g => g.Name));  // Codepunkt-Reihenfolge wie sorted()
        Assert.Equal("folder:" + PyPath.NormPath(Path.Combine(_tmp, "Spiel A")), games[0].Key);
        Assert.Equal("custom", Lib().Scan([_tmp])[^1].Source);
        Assert.Empty(GameLibrary.SubfolderGames(Path.Combine(_tmp, "fehlt"), "custom"));
    }

    [Fact]
    public void Gesamtscan_doppelte_ordner_einmal()
    {
        Directory.CreateDirectory(Path.Combine(_tmp, "Spiel A"));
        var all = Lib().Scan([_tmp, _tmp]);
        Assert.Single(all);
        var logs = new List<string>();
        var broken = new GameLibrary(false, null, log: (m, _) => logs.Add(m));
        Assert.Empty(broken.Scan(["\0kaputt"]));  // ungültiger Pfad: nur leer, kein Absturz
    }

    [Fact]
    public void Registry_quellen()
    {
        var gog = Path.Combine(_tmp, "GOG", "Witcher");
        var reg = new FakeRegistry()
            .Add("HKEY_CURRENT_USER", @"Software\Valve\Steam", ("SteamPath", Path.Combine(_tmp, "Steam")))
            .Add("HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node\GOG.com\Games\1207664663", ("gameName", "The Witcher 3"), ("path", gog))
            .Add("HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node\GOG.com\Games\2", ("gameName", "Ohne Pfad"))
            .Add("HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\635",
                 ("InstallDir", Path.Combine(_tmp, "Ubisoft", "Anno 1800") + "/"))
            .Add("HKEY_LOCAL_MACHINE", @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\7", ("InstallDir", 5))
            .Add("HKEY_CURRENT_USER", @"Software\GrindingGearGames\Path of Exile 2",
                 ("InstallLocation", $" \"{Path.Combine(_tmp, "PoE2")}\" "))
            .Add("HKEY_LOCAL_MACHINE", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Diablo",
                 ("DisplayName", "Diablo IV"), ("Publisher", "Blizzard Entertainment"), ("InstallLocation", Path.Combine(_tmp, "Diablo IV")));
        var lib = Lib(reg);
        Assert.Equal(Path.Combine(_tmp, "Steam"), lib.FindSteamPath());
        Assert.Equal([("The Witcher 3", "gog:1207664663", gog)], lib.GogGames().Select(g => (g.Name, g.Key, g.Folder)));
        var ubi = Assert.Single(lib.UbisoftGames());  // Zahl statt Text: übersprungen
        Assert.Equal(("Anno 1800", "ubisoft", Path.Combine(_tmp, "Ubisoft", "Anno 1800")), (ubi.Name, ubi.Source, ubi.Folder));
        var ggg = Assert.Single(lib.GggGames());
        Assert.Equal(("Path of Exile 2", Path.Combine(_tmp, "PoE2")), (ggg.Name, ggg.Folder));
        // die Fake-Registry kennt keine 32/64-Bit-Ansicht: der Eintrag kommt zweimal, der Gesamtscan zählt ihn einmal
        Assert.Equal(["Diablo IV", "Diablo IV"], lib.UninstallGames().Select(g => g.Name));
        Assert.Equal(["The Witcher 3", "Anno 1800", "Path of Exile 2", "Diablo IV"], lib.Scan().Select(g => g.Name));
        // ohne Windows liest nichts die Registry
        var off = new GameLibrary(false, reg);
        Assert.Null(off.FindSteamPath());
        Assert.Empty(off.GogGames());
        Assert.Empty(off.UninstallGames());
    }

    [Fact]
    public void Typische_ordner_je_laufwerk()
    {
        var lib = Lib(new FakeRegistry(), new() { ["ProgramFiles"] = "/pf", ["ProgramFiles(x86)"] = "/pf86" }, ["/c", "/d"]);
        var f = lib.TypicalFolders();
        Assert.Equal((PyOsPath.Join("/pf", "EA Games"), "ea"), f[0]);
        Assert.Contains((PyOsPath.Join("/d", "Riot Games"), "riot"), f);
        Assert.Contains((PyOsPath.Join("/c", "XboxGames"), "xbox"), f);
        Assert.Equal(10, f.Count);
        Assert.Empty(Lib().TypicalFolders());
    }

    [Fact]
    public void Zusammenfassung_fuer_einstellungen()
    {
        var entries = new[]
        {
            new LibraryEntry("/a", "steam:1", "b-Spiel", "steam", "1"), new LibraryEntry("/b", "steam:2", "A-Spiel", "steam", "2"),
            new LibraryEntry("/c", "folder:/c", "Eigen", "custom", null), new LibraryEntry("/d", "x:1", "Fremd", "unbekannt", null),
            new LibraryEntry("/e", "steam:3", "c", "steam", "3"),
        };
        var s = GameLibrary.Summarize(entries, ["steam:2"]);
        Assert.Equal("""[{"source":"steam","label":"Steam","games":[{"name":"A-Spiel","key":"steam:2","ignored":true},{"name":"b-Spiel","key":"steam:1","ignored":false},{"name":"c","key":"steam:3","ignored":false}],"count":3},{"source":"custom","label":"Eigene Ordner","games":[{"name":"Eigen","key":"folder:/c","ignored":false}],"count":1},{"source":"unbekannt","label":"unbekannt","games":[{"name":"Fremd","key":"x:1","ignored":false}],"count":1}]""",
                     s.ToJsonString());
    }

    // ------------------------------------------------------------ Steam-Spielzeit
    private const string LocalConfig = """
        "UserLocalConfigStore"
        {
        	"Software" { "Valve" { "Steam" {
        		"apps"
        		{
        			"730" { "LastPlayed" "1700000000" "Playtime" "600" "Playtime2wks" "60" "cloud" { "quota" "1" } }
        			"440" { "playtime" "30" }
        			"228980" { "Playtime" "999" }
        			"20" { "Playtime" "0" }
        		}
        	} } }
        }
        """;

    private string SteamDir => Path.Combine(_tmp, "Steam");

    private void WriteConfig(string account, string text, DateTime mtime)
    {
        var f = Path.Combine(SteamDir, "userdata", account, "config", "localconfig.vdf");
        Write(f, text);
        File.SetLastWriteTimeUtc(f, mtime);
    }

    private static Dictionary<string, long> Plain(OrderedDictionary<string, BigInteger>? d) =>
        d!.ToDictionary(kv => kv.Key, kv => (long)kv.Value);

    [Fact]
    public void Spielzeit_verschachtelt_und_gross_klein()
    {
        WriteConfig("111", LocalConfig, DateTime.UtcNow);
        Assert.Equal(new Dictionary<string, long> { ["730"] = 600, ["440"] = 30, ["228980"] = 999 },
                     Plain(Lib().SteamPlaytimes(SteamDir)));
    }

    [Fact]
    public void Spielzeit_fehlende_datei() => Assert.Null(Lib().SteamPlaytimes(SteamDir));

    [Fact]
    public void Spielzeit_neuestes_konto_zaehlt()
    {
        WriteConfig("111", LocalConfig, DateTime.UtcNow.AddSeconds(-1000));
        WriteConfig("222", "\"UserLocalConfigStore\" { \"software\" { \"valve\" { \"steam\" { \"Apps\" { \"570\" { \"Playtime\" \"5\" } } } } } }",
                    DateTime.UtcNow);
        Assert.Equal(new Dictionary<string, long> { ["570"] = 5 }, Plain(Lib().SteamPlaytimes(SteamDir)));
    }

    [Fact]
    public void Spielzeit_kaputte_datei_wirft_nicht()
    {
        Assert.Empty(GameLibrary.SteamAppPlaytimes(GameLibrary.ParseVdf("\"a\" { \"apps\" { \"1\" { \"Playtime\" \"x\" ")));
        // Zahlen wie int(): Leerraum, Unterstrich, Vorzeichen
        var p = GameLibrary.SteamAppPlaytimes(GameLibrary.ParseVdf(
            "\"apps\" { \"1\" { \"Playtime\" \" +1_200 \" } \"2\" { \"Playtime\" \"-5\" } \"x\" { \"Playtime\" \"5\" } \"3\" { \"Playtime\" { } } }"));
        Assert.Equal(new Dictionary<string, long> { ["1"] = 1200 }, Plain(p));
    }

    [Fact]
    public void Vdf_kommentare_bedingungen_und_doppelte_bloecke()
    {
        var v = GameLibrary.ParseVdf("// Kopf\n\"a\" { \"x\" \"1\" [$WIN32] \"x\" \"2\" }\n\"a\" { \"y\" \"\\\"z\\\"\" }\n\"b\" \"c\"");
        var a = (VdfNode)v["a"];
        Assert.Equal(["x", "y"], a.Keys);
        Assert.Equal(("2", "\"z\"", "c"), ((string)a["x"], (string)a["y"], (string)v["b"]));
    }

    [Fact]
    public void Datei_lesen_wie_python()
    {
        var f = Path.Combine(_tmp, "t.txt");
        File.WriteAllBytes(f, [0xEF, 0xBB, 0xBF, (byte)'a', 0x0D, 0x0A, (byte)'b', 0x0D, (byte)'c', 0xFF]);
        Assert.Equal("\uFEFFa\nb\nc\uFFFD", GameLibrary.ReadText(f));  // BOM bleibt, Zeilenenden vereinheitlicht
    }
}
