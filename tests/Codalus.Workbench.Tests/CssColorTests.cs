using Codalus.Workbench.Languages;

namespace Codalus.Workbench.Tests;

/// <summary>CSS colors (issue 903): read, written in each format and found in a text.</summary>
public sealed class CssColorTests
{
    private static CssColor Parse(string text)
    {
        Assert.True(CssColor.TryParse(text, out var color, out _), text);
        return color;
    }

    [Theory]
    [InlineData("#f00", 255, 0, 0, 255)]
    [InlineData("#F008", 255, 0, 0, 136)]
    [InlineData("#1e90ff", 30, 144, 255, 255)]
    [InlineData("#1e90ff80", 30, 144, 255, 128)]
    [InlineData("DodgerBlue", 30, 144, 255, 255)]
    [InlineData("transparent", 0, 0, 0, 0)]
    [InlineData("rgb(30, 144, 255)", 30, 144, 255, 255)]
    [InlineData("rgba(30,144,255,.5)", 30, 144, 255, 128)]
    [InlineData("rgb(30 144 255 / 50%)", 30, 144, 255, 128)]
    [InlineData("rgb(30 144 255/0.5)", 30, 144, 255, 128)]
    [InlineData("rgb(100% 0% none)", 255, 0, 0, 255)]
    [InlineData("rgb(300 -20 0)", 255, 0, 0, 255)]
    [InlineData("rgb(1e2 0 0)", 100, 0, 0, 255)]
    [InlineData("hsl(120, 100%, 25%)", 0, 128, 0, 255)]
    [InlineData("hsl(0.5turn 100% 50%)", 0, 255, 255, 255)]
    [InlineData("hsl(-120deg 100% 50%)", 0, 0, 255, 255)]
    [InlineData("hsla(200grad, 100%, 50%, 100%)", 0, 255, 255, 255)]
    [InlineData("hwb(120 0% 50%)", 0, 128, 0, 255)]
    [InlineData("hwb(0 80% 80%)", 128, 128, 128, 255)]
    [InlineData("lab(54.29 80.8 69.89)", 255, 0, 0, 255)]
    [InlineData("lch(54.29% 106.84 40.86deg)", 255, 0, 0, 255)]
    [InlineData("oklab(0.628 0.2249 0.1258)", 255, 0, 0, 255)]
    [InlineData("oklch(62.8% 0.2577 29.23)", 255, 0, 0, 255)]
    public void Reads_every_way_CSS_writes_a_color(string text, int r, int g, int b, int a) =>
        Assert.Equal(((byte)r, (byte)g, (byte)b, (byte)a), Parse(text).ToBytes());

    [Theory]
    [InlineData("")]
    [InlineData("#")]
    [InlineData("#12")]
    [InlineData("#12345")]
    [InlineData("#ggg")]
    [InlineData("reddish")]
    [InlineData("rgb()")]
    [InlineData("rgb(1 2)")]
    [InlineData("rgb(1, 2 3)")]
    [InlineData("rgb(1 2 3 4)")]
    [InlineData("rgb(1,,2,3)")]
    [InlineData("rgb(1 2 3 / )x")]
    [InlineData("rgb(var(--r) 2 3)")]
    [InlineData("rgb(from red r g b)")]
    [InlineData("hwb(1, 2%, 3%)")]
    [InlineData("hsl(10px 1% 1%)")]
    [InlineData("translate(1 2 3)")]
    public void What_is_not_a_color_is_not_read(string text) => Assert.False(CssColor.TryParse(text, out _, out _));

    [Theory]
    [InlineData(CssColorFormat.Hex, "#ff0000")]
    [InlineData(CssColorFormat.Rgb, "rgb(255 0 0)")]
    [InlineData(CssColorFormat.Hsl, "hsl(0 100% 50%)")]
    [InlineData(CssColorFormat.Hwb, "hwb(0 0% 0%)")]
    [InlineData(CssColorFormat.Lab, "lab(54.29 80.8 69.89)")]
    [InlineData(CssColorFormat.Lch, "lch(54.29 106.84 40.86)")]
    [InlineData(CssColorFormat.Oklab, "oklab(62.8% 0.2249 0.1258)")]
    [InlineData(CssColorFormat.Oklch, "oklch(62.8% 0.2577 29.23)")]
    [InlineData(CssColorFormat.Name, "red")]
    public void Writes_red_in_each_format(CssColorFormat format, string expected) => Assert.Equal(expected, Parse("#f00").Format(new CssColorSyntax(format)));

    [Theory]
    [InlineData("#abc", "#abc")]
    [InlineData("#ABCD", "#ABCD")]
    [InlineData("#AABBCC", "#AABBCC")]
    [InlineData("#aabbcc80", "#aabbcc80")]
    [InlineData("rgba(1,2,3,.5)", "rgba(1, 2, 3, 0.5)")]
    [InlineData("rgb(1 2 3 / .5)", "rgb(1 2 3 / 50%)")]
    [InlineData("hsla(210, 50%, 40%, 0.25)", "hsla(210, 50%, 40%, 0.25)")]
    [InlineData("lab(50 -0.001 0)", "lab(50 0 0)")]
    [InlineData("tomato", "tomato")]
    public void A_color_is_written_again_as_it_was(string text, string expected)
    {
        Assert.True(CssColor.TryParse(text, out var color, out var syntax));
        Assert.Equal(expected, color.Format(syntax));
    }

    [Fact]
    public void Every_format_gives_the_same_color_back()
    {
        var formats = Enum.GetValues<CssColorFormat>().Where(f => f != CssColorFormat.Name).ToList();
        for (var r = 0; r <= 255; r += 15)
        {
            for (var g = 0; g <= 255; g += 15)
            {
                for (var b = 0; b <= 255; b += 15)
                {
                    var color = CssColor.FromBytes((byte)r, (byte)g, (byte)b, 128);
                    foreach (var format in formats)
                    {
                        var text = color.Format(new CssColorSyntax(format));
                        Assert.True(CssColor.TryParse(text, out var back, out var syntax) && back.ToBytes() == color.ToBytes() && syntax.Format == format, $"{color.ToBytes()} as {text} is {back.ToBytes()}");
                    }
                }
            }
        }
    }

    [Fact]
    public void A_color_outside_sRGB_keeps_its_value_between_the_formats_that_can_write_it()
    {
        var vivid = Parse("oklch(70% 0.35 145)");
        Assert.Equal("oklch(70% 0.35 145)", Parse(vivid.Format(new CssColorSyntax(CssColorFormat.Lab))).Format(new CssColorSyntax(CssColorFormat.Oklch)));
        Assert.StartsWith("#00", vivid.Format(new CssColorSyntax(CssColorFormat.Hex)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_gray_takes_the_hue_it_is_given()
    {
        Assert.Equal("hsl(200 0% 50.2%)", Parse("gray").Format(new CssColorSyntax(CssColorFormat.Hsl), 200));
        Assert.Equal("hsl(0 0% 50.2%)", Parse("gray").Format(new CssColorSyntax(CssColorFormat.Hsl)));
    }

    // ------------------------------------------------------------------ finding them

    /// <summary>The texts of the colors found.</summary>
    private static string[] Find(string language, string text) => [.. CssColorScanner.Scan(language, text).Select(c => text.Substring(c.Offset, c.Length))];

    [Theory]
    [InlineData("a { color: red; background: #fff url(red.png) }", "red|#fff")]
    [InlineData("a{color:red}b{color:blue}", "red|blue")]
    [InlineData("#add, .red, a:hover #fff { }", "")] // selectors
    [InlineData("a { &:hover #add { color: #bad } }", "#bad")] // nested ones
    [InlineData("/* color: red; */ a { color: /* blue */ green }", "green")]
    [InlineData("a { content: 'red'; background: url(#fff) }", "")]
    [InlineData("a { content: \"it's\\\" red\"; color: blue }", "blue")]
    [InlineData("a { --brand: #123456; color: var(--red, rgb(1 2 3)) }", "#123456|rgb(1 2 3)")]
    [InlineData("a { background: linear-gradient(to right, red 0%, hsl(10 20% 30%) 50%, #00000080) }", "red|hsl(10 20% 30%)|#00000080")]
    [InlineData("a { color: rgb(var(--x) 1 2); border: 1px solid dark-red }", "")]
    [InlineData("a { color: color-mix(in srgb, red, #00f 20%) }", "red|#00f")]
    [InlineData("a { color: rgb(from red r g b) }", "red")]
    [InlineData("a { animation: red 1s; grid-area: blue; font-family: Tan; animation-name: gold }", "")]
    [InlineData("@media (color: red) { a { color: blue } }", "blue")]
    [InlineData("a { color: RED; color: #FfF }", "RED|#FfF")]
    [InlineData("a { color: #12345; color: #1234567 }", "")]
    [InlineData("a { color: red", "red")] // being typed
    [InlineData("a { color: rgb(1 2 3\n} b { color: blue }", "blue")]
    [InlineData("a { color: rgb(\n  1\n  2\n  3\n) }", "rgb(\n  1\n  2\n  3\n)")]
    public void Finds_the_colors_of_CSS(string css, string expected) => Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), Find("css", css));

    [Theory]
    [InlineData("scss", "$brand: #369; // red\n.a { color: $red; color: lighten(blue, 10%); }", "#369|blue")]
    [InlineData("scss", "$map: (red: #f00, 'blue': navy);", "#f00|navy")]
    [InlineData("scss", "@include button(#fff, red) { color: blue }", "#fff|red|blue")]
    [InlineData("scss", "@return #abc;", "#abc")]
    [InlineData("scss", ".a-#{$red} { b-#{x}: red; }", "red")]
    [InlineData("scss", ".a { background: rgba(#fff, 0.5) }", "#fff")]
    [InlineData("less", "@brand: #369; .a { .mixin(#fff; red); color: @blue; color: fade(tan, 5%) }", "#369|#fff|red|tan")]
    [InlineData("less", ".mixin(@c: red) { color: @c }", "")]
    public void Finds_the_colors_of_Sass_and_Less(string language, string text, string expected) =>
        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), Find(language, text));

    [Theory]
    [InlineData("html", "<!-- <style>a{color:red}</style> --><style media=\"red\">a { color: blue }</style><p style=\"color: #fff\" title=\"color: red\">color: red</p>", "blue|#fff")]
    [InlineData("html", "<script>var a = '<p style=\"color:red\">';</script><p STYLE='color:tan'>", "tan")]
    [InlineData("html", "<p style=\"color:red", "")]
    [InlineData("razor", "@* <p style=\"color: red\"> *@ <p style=\"color: @color; background: tan\">\n@code { List<string> x = [\"red\"]; bool y = a <b; }", "tan")]
    [InlineData("razor", "<style>\n@@media print { a { color: blue } }\n</style>", "blue")]
    [InlineData("csharp", "a { color: red }", "")]
    public void Finds_the_colors_of_the_CSS_in_markup(string language, string text, string expected) =>
        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), Find(language, text));

    [Fact]
    public void Any_cut_of_a_text_is_scanned()
    {
        // As it's typed: every prefix, with what isn't closed yet, ends without going past the text.
        const string Text = "<style>a{b:url('x\\'');c:#fff\\;d:rgb(1 2 3/4%)/*x*/}</style><p style='a:red\\'>@*x*@<!--y-->";
        foreach (var language in new[] { "html", "razor", "css", "scss", "less" })
        {
            for (var length = 0; length <= Text.Length; length++)
            {
                Assert.All(CssColorScanner.Scan(language, Text[..length]), c => Assert.True(c.Offset + c.Length <= length));
            }
        }
    }
}
