using System.Text;

namespace NovaTally.Core.Library;

/// <summary>Name und Art (<c>common/type</c>, z. B. „Game“, „Tool“) einer App aus dem Steam-Cache.</summary>
public sealed record SteamAppName(string Name, string? Type);

/// <summary>Liest Spielnamen aus dem lokalen Steam-Cache <c>appcache/appinfo.vdf</c> – ohne Internet.
///
/// Die Datei ist binäres VDF: Kopf (Magic, Universe; ab Version 0x07564429 zusätzlich der Beginn der String-Tabelle),
/// dann je App appid, Größe, Status, Zeitstempel, Token, SHA-1, Änderungsnummer (ab 0x07564428 noch ein SHA-1) und die
/// App-Daten als binäre KeyValues. Ab 0x07564429 sind die Schlüssel Verweise in die String-Tabelle am Dateiende.
///
/// Die Datei gehört Steam und ändert ihr Format gelegentlich. Darum wird sehr vorsichtig gelesen: unbekannte Version,
/// kaputte oder gesperrte Datei ergeben ein leeres oder unvollständiges Ergebnis, nie eine Ausnahme.</summary>
public static class SteamAppInfo
{
    public const uint Magic27 = 0x07564427;
    public const uint Magic28 = 0x07564428;
    public const uint Magic29 = 0x07564429;

    /// <summary>Mehr Schlüssel in der String-Tabelle sind unrealistisch (heute einige Zehntausend).</summary>
    private const int MaxStrings = 4_000_000;

    /// <summary>Größer ist kein App-Eintrag (heute wenige KB, selten einige hundert KB).</summary>
    private const int MaxEntry = 64 * 1024 * 1024;

    private const int MaxDepth = 64;

    /// <summary>Pfad im Steam-Ordner.</summary>
    public static string PathIn(string steamPath) => PyOsPath.Join(PyOsPath.NormPath(steamPath), "appcache", "appinfo.vdf");

    /// <summary>Namen der gesuchten Apps aus der Datei (fehlende Apps fehlen im Ergebnis). Nie eine Ausnahme:
    /// Fehler landen in <paramref name="log"/>, das Ergebnis enthält, was bis dahin gelesen war.</summary>
    public static Dictionary<string, SteamAppName> ReadNames(string path, IReadOnlySet<string> appids,
                                                             Action<string, Exception>? log = null)
    {
        var output = new Dictionary<string, SteamAppName>(StringComparer.Ordinal);
        if (appids.Count == 0 || !File.Exists(path))
            return output;
        try
        {
            // Steam hält die Datei offen und schreibt hinein: nur lesen, andere dürfen weiter schreiben
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            ReadNames(fs, appids, output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                                      or ArgumentException or NotSupportedException or OverflowException)
        {
            log?.Invoke("Steam-Cache (appinfo.vdf) nicht vollständig lesbar", e);
        }
        return output;
    }

    /// <summary>Wie <see cref="ReadNames(string, IReadOnlySet{string}, Action{string, Exception}?)"/> auf einem Stream
    /// (muss suchen können). Wirft bei kaputten Daten (InvalidDataException, EndOfStreamException) – was bis dahin
    /// gefunden war, steht schon in <paramref name="output"/>.</summary>
    public static void ReadNames(Stream s, IReadOnlySet<string> appids, Dictionary<string, SteamAppName> output)
    {
        var r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
        uint magic = r.ReadUInt32();
        if (magic is not (Magic27 or Magic28 or Magic29))
            throw new InvalidDataException($"Unbekannte Version 0x{magic:X8}");
        r.ReadUInt32();  // Universe
        string[]? table = null;
        long end = long.MaxValue;
        if (magic == Magic29)
        {
            long tableAt = r.ReadInt64();
            if (tableAt < 16 || tableAt > s.Length)
                throw new InvalidDataException("String-Tabelle außerhalb der Datei");
            long back = s.Position;
            s.Position = tableAt;
            table = ReadTable(r, s.Length - tableAt);
            s.Position = back;
            end = tableAt;
        }
        int fixedHead = magic == Magic27 ? 4 + 4 + 8 + 20 + 4 : 4 + 4 + 8 + 20 + 4 + 20;
        while (output.Count < appids.Count)
        {
            if (s.Position + 4 > Math.Min(s.Length, end))
                break;
            uint appid = r.ReadUInt32();
            if (appid == 0)
                break;  // Ende der App-Liste
            uint size = r.ReadUInt32();
            long next = s.Position + size;
            if (size < fixedHead || size > MaxEntry || next > Math.Min(s.Length, end))
                throw new InvalidDataException($"App {appid}: ungültige Größe {size}");
            var id = appid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (appids.Contains(id))
            {
                s.Position += fixedHead;
                try
                {
                    var data = ReadSection(r, table, next, 0);
                    if (FindName(data) is { } found)
                        output[id] = found;
                }
                catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
                {
                    // nur dieser Eintrag ist kaputt – die Größe stimmt, also mit dem nächsten weitermachen
                }
            }
            s.Position = next;
        }
    }

    private static string[] ReadTable(BinaryReader r, long available)
    {
        uint count = r.ReadUInt32();
        if (count > MaxStrings || count > available)
            throw new InvalidDataException($"String-Tabelle mit {count} Einträgen");
        var table = new string[count];
        for (int i = 0; i < table.Length; i++)
            table[i] = ReadCString(r, long.MaxValue);
        return table;
    }

    /// <summary>Nullterminierter UTF-8-Text (höchstens bis <paramref name="limit"/>).</summary>
    private static string ReadCString(BinaryReader r, long limit)
    {
        var s = r.BaseStream;
        var bytes = new List<byte>(32);
        while (true)
        {
            if (s.Position >= limit)
                throw new InvalidDataException("Text ohne Ende");
            int b = s.ReadByte();
            if (b < 0)
                throw new EndOfStreamException();
            if (b == 0)
                break;
            if (bytes.Count >= 1 << 20)
                throw new InvalidDataException("Text zu lang");
            bytes.Add((byte)b);
        }
        return new UTF8Encoding(false, false).GetString(bytes.ToArray());
    }

    private static string ReadKey(BinaryReader r, string[]? table, long limit)
    {
        if (table is null)
            return ReadCString(r, limit);
        if (r.BaseStream.Position + 4 > limit)
            throw new InvalidDataException("Schlüssel über das Eintragsende");
        uint i = r.ReadUInt32();
        if (i >= table.Length)
            throw new InvalidDataException($"Schlüssel {i} nicht in der String-Tabelle");
        return table[i];
    }

    /// <summary>Binäre KeyValues bis zum Abschlussbyte 0x08 – nur Blöcke und Texte werden behalten.</summary>
    private static Dictionary<string, object> ReadSection(BinaryReader r, string[]? table, long limit, int depth)
    {
        if (depth > MaxDepth)
            throw new InvalidDataException("Zu tief verschachtelt");
        var s = r.BaseStream;
        var node = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            if (s.Position >= limit)
                return node;  // Eintrag zu Ende (ohne Abschlussbyte: tolerieren)
            int type = s.ReadByte();
            if (type < 0)
                throw new EndOfStreamException();
            if (type is 0x08 or 0x0B)
                return node;
            var key = ReadKey(r, table, limit);
            switch (type)
            {
                case 0x00:
                    node[key] = ReadSection(r, table, limit, depth + 1);
                    break;
                case 0x01:
                    node[key] = ReadCString(r, limit);
                    break;
                case 0x02 or 0x03 or 0x04 or 0x06:  // int32, float32, Zeiger, Farbe
                    Skip(s, 4, limit);
                    break;
                case 0x07 or 0x0A:  // uint64, int64
                    Skip(s, 8, limit);
                    break;
                case 0x05:  // UTF-16-Text, mit zwei Nullbytes abgeschlossen
                    while (true)
                    {
                        if (s.Position + 2 > limit)
                            throw new InvalidDataException("Text ohne Ende");
                        if (r.ReadUInt16() == 0)
                            break;
                    }
                    break;
                default:
                    throw new InvalidDataException($"Unbekannter Typ 0x{type:X2}");
            }
        }
    }

    private static void Skip(Stream s, int n, long limit)
    {
        if (s.Position + n > limit)
            throw new InvalidDataException("Wert über das Eintragsende");
        s.Position += n;
    }

    /// <summary><c>appinfo/common/name</c> (auch ohne die äußere Ebene „appinfo“).</summary>
    private static SteamAppName? FindName(Dictionary<string, object> data)
    {
        var root = data.TryGetValue("appinfo", out var a) && a is Dictionary<string, object> ai ? ai : data;
        if (!root.TryGetValue("common", out var c) || c is not Dictionary<string, object> common)
            return null;
        if (!common.TryGetValue("name", out var n) || n is not string name || name.Trim().Length == 0)
            return null;
        return new SteamAppName(name.Trim(), common.TryGetValue("type", out var t) ? t as string : null);
    }
}
