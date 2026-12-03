using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace NovaTally.Core;

/// <summary>Fehlerarten wie in Python, damit Server und Bibliothek dieselben Fälle unterscheiden wie die Vorlage.</summary>
public enum PyErrorKind
{
    TypeError,
    ValueError,
    OverflowError,
}

public sealed class PyException(PyErrorKind kind, string message) : Exception(message)
{
    public PyErrorKind Kind { get; } = kind;
}

/// <summary>Werte und Grundfunktionen wie in Python (für die Prüfungen der API und das Lesen fremder Dateien).
///
/// Ein „Python-Wert“ aus <see cref="ParseJson"/> ist <c>null</c> (None), <c>bool</c>, <see cref="BigInteger"/> (int),
/// <c>double</c> (float), <c>string</c>, <see cref="List{T}"/> (list) oder <see cref="PyDict"/> (dict) – genau wie
/// <c>json.loads</c> es liefert: Zahlen ohne Punkt/Exponent sind Ganzzahlen beliebiger Größe, doppelte Schlüssel
/// überschreiben (der letzte gilt).</summary>
public static class Py
{
    // ------------------------------------------------------------------ JSON
    /// <summary><c>json.loads</c>. Wirft <see cref="PyException"/> (ValueError) bei ungültigem JSON.</summary>
    public static object? ParseJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1000 });
            return FromElement(doc.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new PyException(PyErrorKind.ValueError, "Ungültiges JSON");
        }
    }

    private static object? FromElement(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var d = new PyDict();
                foreach (var p in e.EnumerateObject())
                    d[p.Name] = FromElement(p.Value);
                return d;
            case JsonValueKind.Array:
                return e.EnumerateArray().Select(FromElement).ToList();
            case JsonValueKind.String:
                return e.GetString();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Null:
                return null;
            default:
                var raw = e.GetRawText();
                if (raw.IndexOfAny(['.', 'e', 'E']) >= 0)
                    return double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);  // zu groß: ±inf wie Python
                return BigInteger.Parse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }
    }

    // ------------------------------------------------------------ Wahrheit
    /// <summary><c>bool(x)</c>.</summary>
    public static bool Truthy(object? x) => x switch
    {
        null => false,
        bool b => b,
        BigInteger i => !i.IsZero,
        long l => l != 0,
        int n => n != 0,
        double f => f != 0.0,  // NaN ist wahr wie in Python
        string s => s.Length > 0,
        System.Collections.ICollection c => c.Count > 0,
        _ => true,
    };

    /// <summary><c>bool(x)</c> für einen gespeicherten JSON-Wert (z. B. eine Einstellung).</summary>
    public static bool JsonTruthy(System.Text.Json.Nodes.JsonNode? n) => n switch
    {
        null => false,
        System.Text.Json.Nodes.JsonArray a => a.Count > 0,
        System.Text.Json.Nodes.JsonObject o => o.Count > 0,
        System.Text.Json.Nodes.JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False or JsonValueKind.Null => false,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => v.TryGetValue<double>(out var d) ? d != 0
                : v.TryGetValue<JsonElement>(out var e) && e.GetDouble() != 0,
            _ => true,
        },
        _ => true,
    };

    /// <summary><c>isinstance(x, (int, float)) and not isinstance(x, bool)</c>.</summary>
    public static bool IsNumber(object? x) => x is BigInteger or double or long or int;

    // -------------------------------------------------------------- int()
    /// <summary><c>int(x)</c> für Python-Werte: Text wie Python (Leerraum, Vorzeichen, Unterstriche zwischen Ziffern,
    /// Unicode-Ziffern), Gleitkomma abgeschnitten, bool als 0/1.</summary>
    public static BigInteger Int(object? x)
    {
        switch (x)
        {
            case bool b:
                return b ? BigInteger.One : BigInteger.Zero;
            case BigInteger i:
                return i;
            case long l:
                return l;
            case int n:
                return n;
            case double f:
                if (double.IsNaN(f))
                    throw new PyException(PyErrorKind.ValueError, "cannot convert float NaN to integer");
                if (double.IsInfinity(f))
                    throw new PyException(PyErrorKind.OverflowError, "cannot convert float infinity to integer");
                return new BigInteger(Math.Truncate(f));
            case string s:
                return ParseInt(s) ?? throw new PyException(PyErrorKind.ValueError, $"invalid literal for int() with base 10: {Repr(s)}");
            default:
                throw new PyException(PyErrorKind.TypeError, "int() argument must be a string, a bytes-like object or a real number");
        }
    }

    /// <summary><c>int(text)</c> zur Basis 10 – null, wenn Python ValueError würfe.</summary>
    public static BigInteger? ParseInt(string text)
    {
        var s = Strip(text);
        int i = 0;
        bool negative = false;
        if (i < s.Length && (s[i] == '+' || s[i] == '-'))
        {
            negative = s[i] == '-';
            i++;
        }
        var digits = new StringBuilder();
        bool lastUnderscore = true;  // am Anfang ist kein Unterstrich erlaubt
        for (; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '_')
            {
                if (lastUnderscore)
                    return null;
                lastUnderscore = true;
                continue;
            }
            if (!char.IsDigit(c))
                return null;
            digits.Append((char)('0' + (int)char.GetNumericValue(c)));
            lastUnderscore = false;
        }
        if (digits.Length == 0 || lastUnderscore)
            return null;
        var v = BigInteger.Parse(digits.ToString(), CultureInfo.InvariantCulture);
        return negative ? -v : v;
    }

    /// <summary>Passt die Ganzzahl in eine SQLite-Spalte? Sonst wirft Python (sqlite3) OverflowError.</summary>
    public static long ToInt64(BigInteger v) =>
        v >= long.MinValue && v <= long.MaxValue ? (long)v
            : throw new PyException(PyErrorKind.OverflowError, "Python int too large to convert to SQLite INTEGER");

    // -------------------------------------------------------------- str()
    /// <summary><c>str(x)</c>.</summary>
    public static string Str(object? x) => x switch
    {
        string s => s,
        _ => Repr(x),
    };

    /// <summary><c>repr(x)</c> für Python-Werte.</summary>
    public static string Repr(object? x) => x switch
    {
        null => "None",
        bool b => b ? "True" : "False",
        BigInteger i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        int n => n.ToString(CultureInfo.InvariantCulture),
        double f => FloatRepr(f),
        string s => StrRepr(s),
        PyDict d => "{" + string.Join(", ", d.Select(kv => StrRepr(kv.Key) + ": " + Repr(kv.Value))) + "}",
        System.Collections.IEnumerable list => "[" + string.Join(", ", list.Cast<object?>().Select(Repr)) + "]",
        _ => x.ToString() ?? "",
    };

    private static string StrRepr(string s)
    {
        char quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder();
        sb.Append(quote);
        foreach (var rune in s.EnumerateRunes())
        {
            int c = rune.Value;
            if (c == quote || c == '\\')
                sb.Append('\\').Append((char)c);
            else if (c == '\t')
                sb.Append("\\t");
            else if (c == '\n')
                sb.Append("\\n");
            else if (c == '\r')
                sb.Append("\\r");
            else if (c < 0x20 || c == 0x7f)
                sb.Append($"\\x{c:x2}");
            else if (!IsPrintable(rune))
                sb.Append(c <= 0xff ? $"\\x{c:x2}" : c <= 0xffff ? $"\\u{c:x4}" : $"\\U{c:x8}");
            else
                sb.Append(rune.ToString());
        }
        return sb.Append(quote).ToString();
    }

    private static bool IsPrintable(Rune r)
    {
        if (r.Value == ' ')
            return true;
        return Rune.GetUnicodeCategory(r) switch
        {
            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.SpaceSeparator => false,
            _ => true,
        };
    }

    /// <summary><c>repr(float)</c>: kürzeste Darstellung, wissenschaftlich ab 1e16 bzw. unter 1e-4.</summary>
    public static string FloatRepr(double f)
    {
        if (double.IsNaN(f))
            return "nan";
        if (double.IsInfinity(f))
            return f > 0 ? "inf" : "-inf";
        if (f == 0)
            return double.IsNegative(f) ? "-0.0" : "0.0";
        var r = f.ToString("E16", CultureInfo.InvariantCulture);
        // kürzeste Ziffernfolge, die wieder f ergibt
        for (int p = 0; p <= 16; p++)
        {
            var cand = f.ToString("E" + p, CultureInfo.InvariantCulture);
            if (double.Parse(cand, CultureInfo.InvariantCulture) == f)
            {
                r = cand;
                break;
            }
        }
        bool neg = r.StartsWith('-');
        if (neg)
            r = r[1..];
        int ePos = r.IndexOf('E');
        var digits = r[..ePos].Replace(".", "").TrimEnd('0');
        if (digits.Length == 0)
            digits = "0";
        int exp = int.Parse(r[(ePos + 1)..], CultureInfo.InvariantCulture);
        string body;
        if (exp < -4 || exp >= 16)
        {
            var mant = digits.Length == 1 ? digits : digits[..1] + "." + digits[1..];
            body = mant + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00", CultureInfo.InvariantCulture);
        }
        else if (exp >= 0)
        {
            var intPart = digits.Length > exp + 1 ? digits[..(exp + 1)] : digits.PadRight(exp + 1, '0');
            var frac = digits.Length > exp + 1 ? digits[(exp + 1)..] : "0";
            body = intPart + "." + frac;
        }
        else
            body = "0." + new string('0', -exp - 1) + digits;
        return (neg ? "-" : "") + body;
    }

    /// <summary><c>round(x, ndigits)</c> wie Python: exakt auf dem Binärwert, Hälften zur geraden Ziffer.</summary>
    public static double Round(double x, int ndigits)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || x == 0)
            return x;
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long mant = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0)
            exp = 1;
        else
            mant |= 1L << 52;
        exp -= 1075;  // x = mant * 2^exp
        if (exp >= 0)
            return x;  // ganze Zahl
        var pow10 = BigInteger.Pow(10, ndigits);
        var num = new BigInteger(mant) * pow10;
        var den = BigInteger.One << -exp;
        var q = BigInteger.DivRem(num, den, out var rem);
        int cmp = (rem * 2).CompareTo(den);
        if (cmp > 0 || (cmp == 0 && !q.IsEven))
            q += 1;
        double result = (double)q / Math.Pow(10, ndigits);
        return neg ? -result : result;
    }

    // ------------------------------------------------------------ Strings
    /// <summary><c>str.isspace</c> für ein Zeichen.</summary>
    public static bool IsSpace(char c) =>
        c is ' ' or '\t' or '\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x1f' or '\x85'
        || (c > 0x7f && char.IsWhiteSpace(c) && c != '​');

    /// <summary><c>str.strip()</c>.</summary>
    public static string Strip(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a]))
            a++;
        while (b > a && IsSpace(s[b - 1]))
            b--;
        return s[a..b];
    }

    /// <summary><c>str.strip(chars)</c>.</summary>
    public static string Strip(string s, string chars) => s.Trim(chars.ToCharArray());

    /// <summary><c>len(str)</c>: Codepunkte, nicht UTF-16-Einheiten.</summary>
    public static int Len(string s) => s.EnumerateRunes().Count();
}

/// <summary>Python-dict mit fester Einfügereihenfolge (Schlüssel: Text).</summary>
public sealed class PyDict : OrderedDictionary<string, object?>
{
    public PyDict() : base(StringComparer.Ordinal)
    {
    }

    /// <summary><c>d.get(key, default)</c>.</summary>
    public object? Get(string key, object? fallback = null) => TryGetValue(key, out var v) ? v : fallback;
}
