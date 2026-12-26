using System.Globalization;

namespace Codalus.Workbench.Languages;

/// <summary>The ways CSS writes a color that the editor reads and writes.</summary>
public enum CssColorFormat
{
    Hex,
    Rgb,
    Hsl,
    Hwb,
    Lab,
    Lch,
    Oklab,
    Oklch,
    Name,
}

/// <summary>
/// How a color is written: its format, and what a change of it keeps: commas (<c>rgba(1, 2, 3, 0.5)</c>) or spaces
/// (<c>rgb(1 2 3 / 50%)</c>), a hex color's capitals and its short form (<c>#abc</c>).
/// </summary>
public readonly record struct CssColorSyntax(CssColorFormat Format, bool Commas = false, bool Capitals = false, bool Short = false);

/// <summary>One number of a format: its label, range, the step an arrow key takes, the decimals written and its unit.</summary>
public sealed record CssColorChannel(string Label, double Minimum, double Maximum, double Step, int Decimals, string Unit = "")
{
    /// <summary>A value as CSS writes it, without the unit: no more decimals than it needs.</summary>
    public string Format(double value) => CssColor.Number(value, Decimals);
}

/// <summary>
/// A CSS color: sRGB channels from 0 to 1 and alpha. The channels aren't clamped, so a color outside sRGB (a vivid
/// <c>oklch()</c>) keeps its value through a change of format to another that can write it; hex, <c>rgb()</c>,
/// <c>hsl()</c>, <c>hwb()</c> and what's drawn take the nearest value in range.
/// </summary>
public readonly record struct CssColor(double R, double G, double B, double Alpha)
{
    private static readonly CssColorChannel s_hue = new("H", 0, 360, 1, 1);

    private static readonly CssColorChannel[][] s_channels =
    [
        [],
        [new("R", 0, 255, 1, 0), new("G", 0, 255, 1, 0), new("B", 0, 255, 1, 0)],
        [s_hue, new("S", 0, 100, 1, 1, "%"), new("L", 0, 100, 1, 1, "%")],
        [s_hue, new("W", 0, 100, 1, 1, "%"), new("B", 0, 100, 1, 1, "%")],
        [new("L", 0, 100, 1, 2), new("A", -125, 125, 1, 2), new("B", -125, 125, 1, 2)],
        [new("L", 0, 100, 1, 2), new("C", 0, 150, 1, 2), new("H", 0, 360, 1, 2)],
        [new("L", 0, 100, 1, 2, "%"), new("A", -0.4, 0.4, 0.01, 4), new("B", -0.4, 0.4, 0.01, 4)],
        [new("L", 0, 100, 1, 2, "%"), new("C", 0, 0.4, 0.01, 4), new("H", 0, 360, 1, 2)],
        [],
    ];

    /// <summary>The numbers a format has besides alpha; none for a hex color and a name.</summary>
    public static IReadOnlyList<CssColorChannel> ChannelsOf(CssColorFormat format) => s_channels[(int)format];

    public static CssColor FromBytes(byte r, byte g, byte b, byte alpha = 255) => new(r / 255d, g / 255d, b / 255d, alpha / 255d);

    /// <summary>The nearest color that 8 bits a channel can hold.</summary>
    public (byte R, byte G, byte B, byte A) ToBytes()
    {
        return (Byte(R), Byte(G), Byte(B), Byte(Alpha));

        static byte Byte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
    }

    // ------------------------------------------------------------------ channels

    /// <summary>
    /// The color's numbers in <paramref name="format"/>, in the units of <see cref="ChannelsOf"/>. A gray has no hue of its
    /// own: it takes <paramref name="hue"/>, the one a picker had before the color lost it.
    /// </summary>
    public double[] ToChannels(CssColorFormat format, double hue = 0)
    {
        switch (format)
        {
            case CssColorFormat.Rgb:
                var (r, g, b, _) = ToBytes();
                return [r, g, b];
            case CssColorFormat.Hsl:
            {
                var (h, max, min) = HueOf(hue);
                var lightness = (max + min) / 2;
                var range = 1 - Math.Abs((2 * lightness) - 1);
                return [h, range < 1e-9 ? 0 : Math.Min(1, (max - min) / range) * 100, lightness * 100];
            }

            case CssColorFormat.Hwb:
            {
                var (h, max, min) = HueOf(hue);
                return [h, min * 100, (1 - max) * 100];
            }

            case CssColorFormat.Lab:
                return ToLab();
            case CssColorFormat.Lch:
                return Polar(ToLab(), 0.015, hue);
            case CssColorFormat.Oklab:
                return ToOklab();
            case CssColorFormat.Oklch:
                return Polar(ToOklab(), 0.00004, hue);
            default:
                return [];
        }
    }

    /// <summary>The color with these numbers in <paramref name="format"/>, each brought into its range (a hue turns around).</summary>
    public static CssColor FromChannels(CssColorFormat format, IReadOnlyList<double> values, double alpha)
    {
        var channels = ChannelsOf(format);
        var v = new double[3];
        for (var i = 0; i < 3; i++)
        {
            // CSS bounds the lightness and keeps chroma and the a and b axes as they are; none is negative but a and b.
            v[i] = channels[i].Label == "H" ? Turn(values[i])
                : channels[i].Maximum is 100 or 255 ? Math.Clamp(values[i], 0, channels[i].Maximum)
                : channels[i].Label == "C" ? Math.Max(0, values[i])
                : values[i];
        }

        alpha = Math.Clamp(alpha, 0, 1);
        switch (format)
        {
            case CssColorFormat.Rgb:
                return new CssColor(v[0] / 255, v[1] / 255, v[2] / 255, alpha);
            case CssColorFormat.Hsl:
            {
                var (s, l) = (v[1] / 100, v[2] / 100);
                var value = l + (s * Math.Min(l, 1 - l));
                return FromHsv(v[0], value <= 0 ? 0 : 2 * (1 - (l / value)), value, alpha);
            }

            case CssColorFormat.Hwb:
            {
                var (white, black) = (v[1] / 100, v[2] / 100);
                if (white + black >= 1)
                {
                    var gray = white / (white + black);
                    return new CssColor(gray, gray, gray, alpha);
                }

                return FromHsv(v[0], 1 - (white / (1 - black)), 1 - black, alpha);
            }

            case CssColorFormat.Lab:
                return FromLab(v[0], v[1], v[2], alpha);
            case CssColorFormat.Lch:
                return FromLab(v[0], v[1] * Math.Cos(v[2] * Math.PI / 180), v[1] * Math.Sin(v[2] * Math.PI / 180), alpha);
            case CssColorFormat.Oklab:
                return FromOklab(v[0], v[1], v[2], alpha);
            case CssColorFormat.Oklch:
                return FromOklab(v[0], v[1] * Math.Cos(v[2] * Math.PI / 180), v[1] * Math.Sin(v[2] * Math.PI / 180), alpha);
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "The format has no channels.");
        }
    }

    /// <summary>Hue (0 to 360; <paramref name="hue"/> for a gray), saturation and value, for a picker's area and hue bar.</summary>
    public (double Hue, double Saturation, double Value) ToHsv(double hue = 0)
    {
        var (h, max, min) = HueOf(hue);
        return (h, max <= 0 ? 0 : (max - min) / max, max);
    }

    public static CssColor FromHsv(double hue, double saturation, double value, double alpha)
    {
        return new CssColor(Channel(5), Channel(3), Channel(1), alpha);

        double Channel(int n)
        {
            var k = (n + (hue / 60)) % 6;
            return value - (value * saturation * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1)));
        }
    }

    private (double Hue, double Max, double Min) HueOf(double fallback)
    {
        var (r, g, b) = (Math.Clamp(R, 0, 1), Math.Clamp(G, 0, 1), Math.Clamp(B, 0, 1));
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var range = max - min;
        if (range < 1e-6)
        {
            return (fallback, max, min);
        }

        var hue = max == r ? (g - b) / range : max == g ? ((b - r) / range) + 2 : ((r - g) / range) + 4;
        return (Turn(hue * 60), max, min);
    }

    private static double Turn(double degrees) => degrees is >= 0 and <= 360 ? degrees : ((degrees % 360) + 360) % 360;

    private static double[] Polar(double[] lab, double gray, double hue)
    {
        var chroma = Math.Sqrt((lab[1] * lab[1]) + (lab[2] * lab[2]));
        return chroma < gray ? [lab[0], 0, hue] : [lab[0], chroma, Turn(Math.Atan2(lab[2], lab[1]) * 180 / Math.PI)];
    }

    // ------------------------------------------------------------------ Lab and Oklab (CSS Color 4's conversions)

    private static double Linear(double c) => Math.Abs(c) <= 0.04045 ? c / 12.92 : Math.Sign(c) * Math.Pow((Math.Abs(c) + 0.055) / 1.055, 2.4);

    private static double Encoded(double c) => Math.Abs(c) <= 0.0031308 ? c * 12.92 : Math.Sign(c) * ((1.055 * Math.Pow(Math.Abs(c), 1 / 2.4)) - 0.055);

    private double[] ToOklab()
    {
        var (r, g, b) = (Linear(R), Linear(G), Linear(B));
        var l = Math.Cbrt((0.4122214708 * r) + (0.5363325363 * g) + (0.0514459929 * b));
        var m = Math.Cbrt((0.2119034982 * r) + (0.6806995451 * g) + (0.1073969566 * b));
        var s = Math.Cbrt((0.0883024619 * r) + (0.2817188376 * g) + (0.6299787005 * b));
        return
        [
            100 * ((0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s)),
            (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s),
            (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s),
        ];
    }

    private static CssColor FromOklab(double lightness, double a, double b, double alpha)
    {
        lightness /= 100;
        var l = Math.Pow(lightness + (0.3963377774 * a) + (0.2158037573 * b), 3);
        var m = Math.Pow(lightness - (0.1055613458 * a) - (0.0638541728 * b), 3);
        var s = Math.Pow(lightness - (0.0894841775 * a) - (1.2914855480 * b), 3);
        return new CssColor(
            Encoded((4.0767416621 * l) - (3.3077115913 * m) + (0.2309699292 * s)),
            Encoded((-1.2684380046 * l) + (2.6097574011 * m) - (0.3413193965 * s)),
            Encoded((-0.0041960863 * l) - (0.7034186147 * m) + (1.7076147010 * s)),
            alpha);
    }

    // Lab is relative to the D50 white; the matrices are sRGB's to XYZ with the Bradford adaptation from D65 to D50.
    private const double WhiteX = 0.3457 / 0.3585;
    private const double WhiteZ = (1 - 0.3457 - 0.3585) / 0.3585;
    private const double Epsilon = 216d / 24389;
    private const double Kappa = 24389d / 27;

    private double[] ToLab()
    {
        var (r, g, b) = (Linear(R), Linear(G), Linear(B));
        var x = Curve(((0.4360657468 * r) + (0.3851514688 * g) + (0.1430784448 * b)) / WhiteX);
        var y = Curve((0.2224931762 * r) + (0.7168870538 * g) + (0.0606197700 * b));
        var z = Curve(((0.0139239012 * r) + (0.0970812342 * g) + (0.7140993584 * b)) / WhiteZ);
        return [(116 * y) - 16, 500 * (x - y), 200 * (y - z)];

        static double Curve(double t) => t > Epsilon ? Math.Cbrt(t) : ((Kappa * t) + 16) / 116;
    }

    private static CssColor FromLab(double lightness, double a, double b, double alpha)
    {
        var fy = (lightness + 16) / 116;
        var x = Inverse(fy + (a / 500)) * WhiteX;
        var y = lightness > Kappa * Epsilon ? fy * fy * fy : lightness / Kappa;
        var z = Inverse(fy - (b / 200)) * WhiteZ;
        return new CssColor(
            Encoded((3.1341358529 * x) - (1.6173863321 * y) - (0.4906619460 * z)),
            Encoded((-0.9787954765 * x) + (1.9162543773 * y) + (0.0334427361 * z)),
            Encoded((0.0719554872 * x) - (0.2289768264 * y) + (1.4053860351 * z)),
            alpha);

        static double Inverse(double t) => t * t * t > Epsilon ? t * t * t : ((116 * t) - 16) / Kappa;
    }

    // ------------------------------------------------------------------ writing

    /// <summary>
    /// The color as CSS text. A color without a name is written in hex when <see cref="CssColorFormat.Name"/> is asked for.
    /// <paramref name="hue"/> is written for a gray (<see cref="ToChannels"/>).
    /// </summary>
    public string Format(CssColorSyntax syntax, double hue = 0)
    {
        if (syntax.Format == CssColorFormat.Name && CssColorNames.Find(this) is { } name)
        {
            return name;
        }

        if (syntax.Format is CssColorFormat.Hex or CssColorFormat.Name)
        {
            return Hex(syntax);
        }

        var channels = ChannelsOf(syntax.Format);
        var values = ToChannels(syntax.Format, hue);
        var parts = new string[3];

        // The format's usual decimals, and one or two more for the few colors that would come back as another without them.
        for (var more = 0; more <= 2; more++)
        {
            var written = new double[3];
            for (var i = 0; i < 3; i++)
            {
                var decimals = channels[i].Decimals + more;
                written[i] = Math.Round(values[i], decimals, MidpointRounding.AwayFromZero);
                parts[i] = Number(values[i], decimals) + channels[i].Unit;
            }

            if (syntax.Format == CssColorFormat.Rgb || FromChannels(syntax.Format, written, Alpha).ToBytes() == ToBytes())
            {
                break;
            }
        }

        var function = syntax.Format.ToString().ToLowerInvariant();
        var opaque = ToBytes().A == 255;
        if (syntax.Commas && syntax.Format is (CssColorFormat.Rgb or CssColorFormat.Hsl))
        {
            var list = string.Join(", ", parts);
            return opaque ? $"{function}({list})" : $"{function}a({list}, {Number(Alpha, 2)})";
        }

        return opaque ? $"{function}({string.Join(' ', parts)})" : $"{function}({string.Join(' ', parts)} / {Number(Alpha * 100, 1)}%)";
    }

    private string Hex(CssColorSyntax syntax)
    {
        var (r, g, b, a) = ToBytes();
        byte[] bytes = a == 255 ? [r, g, b] : [r, g, b, a];
        var text = syntax.Capitals ? Convert.ToHexString(bytes) : Convert.ToHexStringLower(bytes);
        return syntax.Short && Array.TrueForAll(bytes, v => v >> 4 == (v & 15))
            ? "#" + string.Concat(text.Where((_, i) => i % 2 == 0))
            : "#" + text;
    }

    internal static string Number(double value, int decimals)
    {
        var rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        return (rounded == 0 ? 0 : rounded).ToString("0.######", CultureInfo.InvariantCulture); // never "-0"
    }

    // ------------------------------------------------------------------ reading

    /// <summary>
    /// Reads a color as CSS writes it: a hex color, a name, or a color function with plain numbers (one with
    /// <c>var()</c>, <c>calc()</c>, a preprocessor's variable or a color to start <c>from</c> isn't read).
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> text, out CssColor color, out CssColorSyntax syntax)
    {
        text = text.Trim();
        color = default;
        syntax = default;
        if (text.IsEmpty)
        {
            return false;
        }

        if (text[0] == '#')
        {
            return TryParseHex(text[1..], out color, out syntax);
        }

        var open = text.IndexOf('(');
        if (open < 0)
        {
            syntax = new CssColorSyntax(CssColorFormat.Name);
            return CssColorNames.TryGet(text, out color);
        }

        return text[^1] == ')' && FormatOf(text[..open]) is { } format && TryParseFunction(format, text[(open + 1)..^1], out color, out syntax);
    }

    /// <summary>The format a color function's name writes (<c>rgba</c> is <c>rgb</c>'s), or null for another function.</summary>
    public static CssColorFormat? FormatOf(ReadOnlySpan<char> function)
    {
        Span<char> lower = stackalloc char[5];
        return function.Length > lower.Length ? null : lower[..Math.Max(0, function.ToLowerInvariant(lower))] switch
        {
            "rgb" or "rgba" => CssColorFormat.Rgb,
            "hsl" or "hsla" => CssColorFormat.Hsl,
            "hwb" => CssColorFormat.Hwb,
            "lab" => CssColorFormat.Lab,
            "lch" => CssColorFormat.Lch,
            "oklab" => CssColorFormat.Oklab,
            "oklch" => CssColorFormat.Oklch,
            _ => null,
        };
    }

    private static bool TryParseHex(ReadOnlySpan<char> digits, out CssColor color, out CssColorSyntax syntax)
    {
        color = default;
        syntax = default;
        if (digits.Length is not (3 or 4 or 6 or 8) || !uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        var isShort = digits.Length <= 4;
        if (digits.Length is 3 or 6)
        {
            value = isShort ? (value << 4) | 0xF : (value << 8) | 0xFF;
        }

        color = isShort
            ? FromBytes(Double(value >> 12), Double(value >> 8), Double(value >> 4), Double(value))
            : FromBytes((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        syntax = new CssColorSyntax(CssColorFormat.Hex, Capitals: digits.ContainsAnyInRange('A', 'F') && !digits.ContainsAnyInRange('a', 'f'), Short: isShort);
        return true;

        static byte Double(uint digit) => (byte)((digit & 15) * 17);
    }

    private static bool TryParseFunction(CssColorFormat format, ReadOnlySpan<char> arguments, out CssColor color, out CssColorSyntax syntax)
    {
        color = default;
        var commas = arguments.Contains(',');
        syntax = new CssColorSyntax(format, commas);
        if (commas && format is not (CssColorFormat.Rgb or CssColorFormat.Hsl))
        {
            return false;
        }

        Span<double> values = stackalloc double[4];
        values[3] = 1;
        var channels = ChannelsOf(format);
        var count = 0;
        var at = 0;
        while (true)
        {
            // Between two numbers: spaces, or one comma; before alpha a slash instead (a comma where the rest has them).
            var spaces = Spaces(arguments, ref at);
            if (at == arguments.Length)
            {
                break;
            }

            if (count > 0)
            {
                if (arguments[at] == (commas ? ',' : '/') && (commas || count == 3))
                {
                    at++;
                    Spaces(arguments, ref at);
                }
                else if (commas || count == 3 || !spaces)
                {
                    return false;
                }
            }

            if (count == 4 || !TryParseNumber(arguments, ref at, count == 3 ? null : channels[count], format, out values[count]))
            {
                return false;
            }

            count++;
        }

        if (count < 3)
        {
            return false;
        }

        color = FromChannels(format, values[..3].ToArray(), values[3]);
        return true;

        static bool Spaces(ReadOnlySpan<char> text, ref int at)
        {
            var start = at;
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            return at > start;
        }
    }

    /// <summary>One number with its unit, in the channel's own units (null: alpha, 0 to 1).</summary>
    private static bool TryParseNumber(ReadOnlySpan<char> text, ref int at, CssColorChannel? channel, CssColorFormat format, out double value)
    {
        value = 0;
        var start = at;
        if (text[at..].StartsWith("none", StringComparison.OrdinalIgnoreCase))
        {
            at += 4;
            return true;
        }

        while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] is '.' or '+' or '-'
            || (text[at] is 'e' or 'E' && at + 1 < text.Length && (char.IsAsciiDigit(text[at + 1]) || text[at + 1] is '+' or '-'))))
        {
            at++;
        }

        if (!double.TryParse(text[start..at], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out value)
            || !double.IsFinite(value))
        {
            return false;
        }

        var unitStart = at;
        while (at < text.Length && (char.IsAsciiLetter(text[at]) || text[at] == '%'))
        {
            at++;
        }

        var unit = text[unitStart..at];
        if (channel is { Label: "H" })
        {
            value *= unit switch
            {
                "" or "deg" => 1,
                "rad" => 180 / Math.PI,
                "grad" => 0.9,
                "turn" => 360,
                _ => double.NaN,
            };
            return !double.IsNaN(value);
        }

        if (unit is "%")
        {
            value = channel is null ? value / 100 : value * channel.Maximum / 100;
            return true;
        }

        // Oklab's lightness is 0 to 1 as a number, and written here as a percentage.
        if (channel is { Label: "L" } && format is (CssColorFormat.Oklab or CssColorFormat.Oklch))
        {
            value *= 100;
        }

        return unit.IsEmpty;
    }
}
