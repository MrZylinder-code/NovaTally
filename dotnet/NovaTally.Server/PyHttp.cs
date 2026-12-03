using System.Text;

namespace NovaTally.Server;

/// <summary>URL-Zerlegung wie Pythons <c>urllib.parse</c> (<c>urlparse</c>, <c>parse_qs</c>, <c>unquote</c>), damit
/// dieselbe Anfrage zur selben Route führt wie bei NovaTally 1.x – ohne Prozent-Dekodierung des Pfads.</summary>
public static class PyHttp
{
    /// <summary>(Pfad, Query) wie <c>urlparse(self.path)</c>: Fragment und Query abtrennen, <c>;params</c> des letzten
    /// Abschnitts weglassen.</summary>
    public static (string Path, string Query) UrlParse(string target)
    {
        var rest = target;
        // absolute Form (http://host/pfad) – selten, aber erlaubt
        int scheme = rest.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0 && rest[..scheme].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
        {
            rest = rest[(scheme + 3)..];
            int slash = rest.IndexOfAny(['/', '?', '#']);
            rest = slash < 0 ? "" : rest[slash..];
        }
        int hash = rest.IndexOf('#');
        if (hash >= 0)
            rest = rest[..hash];
        string query = "";
        int q = rest.IndexOf('?');
        if (q >= 0)
        {
            query = rest[(q + 1)..];
            rest = rest[..q];
        }
        int lastSlash = rest.LastIndexOf('/');
        if (lastSlash >= 0)
        {
            int semi = rest.IndexOf(';', lastSlash);
            if (semi >= 0)
                rest = rest[..semi];
        }
        else
        {
            int semi = rest.IndexOf(';');
            if (semi >= 0)
                rest = rest[..semi];
        }
        return (rest, query);
    }

    /// <summary><c>parse_qs(query)</c>: leere Werte fallen weg, Reihenfolge bleibt.</summary>
    public static Dictionary<string, List<string>> ParseQs(string query)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0)
                continue;
            int eq = part.IndexOf('=');
            if (eq < 0)
                continue;
            var value = part[(eq + 1)..];
            if (value.Length == 0)
                continue;
            var name = Unquote(part[..eq].Replace('+', ' '));
            if (!result.TryGetValue(name, out var list))
                result[name] = list = [];
            list.Add(Unquote(value.Replace('+', ' ')));
        }
        return result;
    }

    /// <summary><c>unquote(s)</c>: %XX als UTF-8 (ungültige Folgen als Ersatzzeichen), Rest unverändert.</summary>
    public static string Unquote(string s)
    {
        if (!s.Contains('%'))
            return s;
        var sb = new StringBuilder();
        var bytes = new List<byte>();
        void Flush()
        {
            if (bytes.Count > 0)
            {
                sb.Append(new UTF8Encoding(false, false).GetString(bytes.ToArray()));
                bytes.Clear();
            }
        }
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
            {
                bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
            {
                Flush();
                sb.Append(s[i]);
            }
        }
        Flush();
        return sb.ToString();
    }
}
