namespace NovaTally.Core.Desktop;

/// <summary>Das Tray-Symbol wie <c>tray.draw_icon</c>: abgerundetes Quadrat mit Farbverlauf, weißer Ring und Play-Zeichen
/// (pausiert: grau mit Pause-Balken). Gezeichnet ohne Grafikbibliothek (4×4-Überabtastung je Pixel), damit es auch unter
/// Linux testbar ist; die App macht daraus nur noch ein <c>Icon</c>.</summary>
public static class TrayIconArt
{
    private const int Samples = 4;

    /// <summary>RGBA-Pixel (Zeile für Zeile, nicht vormultipliziert), <paramref name="size"/> × <paramref name="size"/>.</summary>
    public static byte[] Draw(bool paused, int size = 64)
    {
        (double R, double G, double B) top = paused ? (110, 110, 118) : (57, 135, 229);
        (double R, double G, double B) bottom = paused ? (70, 70, 78) : (98, 80, 214);
        var rgba = new byte[size * size * 4];
        for (int py = 0; py < size; py++)
        {
            for (int px = 0; px < size; px++)
            {
                double r = 0, g = 0, b = 0, a = 0;
                for (int sy = 0; sy < Samples; sy++)
                {
                    for (int sx = 0; sx < Samples; sx++)
                    {
                        // Abtastpunkt in Einheiten der Symbolgröße (0..1)
                        double x = (px + (sx + 0.5) / Samples) / size;
                        double y = (py + (sy + 0.5) / Samples) / size;
                        if (!InRoundedRect(x, y))
                            continue;
                        a += 1;
                        if (IsWhite(x, y, paused))
                        {
                            r += 255;
                            g += 255;
                            b += 255;
                        }
                        else
                        {
                            r += top.R + (bottom.R - top.R) * y;
                            g += top.G + (bottom.G - top.G) * y;
                            b += top.B + (bottom.B - top.B) * y;
                        }
                    }
                }
                int i = (py * size + px) * 4;
                if (a > 0)
                {
                    rgba[i] = (byte)Math.Round(r / a);
                    rgba[i + 1] = (byte)Math.Round(g / a);
                    rgba[i + 2] = (byte)Math.Round(b / a);
                    rgba[i + 3] = (byte)Math.Round(255 * a / (Samples * Samples));
                }
            }
        }
        return rgba;
    }

    private static bool InRoundedRect(double x, double y)
    {
        const double lo = 0.04, hi = 0.96, radius = 0.22;
        if (x < lo || x > hi || y < lo || y > hi)
            return false;
        double cx = Math.Clamp(x, lo + radius, hi - radius), cy = Math.Clamp(y, lo + radius, hi - radius);
        return (x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius;
    }

    private static bool IsWhite(double x, double y, bool paused)
    {
        // Ring: Begrenzungsrahmen 0,2–0,8, Strichbreite 0,07 nach innen (wie PIL)
        double d = Math.Sqrt((x - 0.5) * (x - 0.5) + (y - 0.5) * (y - 0.5));
        if (d <= 0.3 && d >= 0.3 - 0.07)
            return true;
        if (paused)
            return y >= 0.37 && y <= 0.63 && ((x >= 0.40 && x <= 0.46) || (x >= 0.54 && x <= 0.60));
        // Dreieck (0,43|0,36), (0,43|0,64), (0,65|0,5)
        if (x < 0.43 || x > 0.65)
            return false;
        double half = 0.14 * (0.65 - x) / 0.22;
        return Math.Abs(y - 0.5) <= half;
    }
}
