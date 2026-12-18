using System.Globalization;
using System.Text;

namespace Library.Web.Reading;

/// <summary>A cover for a book that has none: the same one every time, chosen and laid out by its slug. The upper half stays free for the title.</summary>
internal static class DrawnCover
{
    private const int Width = 300;
    private const int Height = 400;

    /// <param name="Dark">The title on it is dark.</param>
    private sealed record Palette(string From, string To, string First, string Second, bool Dark = false);

    private static readonly Palette[] Palettes =
    [
        new("#8a2346", "#3a0f24", "#ff8a6b", "#ffd0b5"),
        new("#14535c", "#0b2b33", "#f2b872", "#7fd6c8"),
        new("#2d5a3c", "#12291d", "#e7d48a", "#8cc29a"),
        new("#3350c4", "#101c4a", "#ff9fb0", "#9db7ff"),
        new("#c4501f", "#4a1509", "#ffd37a", "#ffe9d2"),
        new("#5d3487", "#24123d", "#f59fc4", "#c9b0ff"),
        new("#f3e6cd", "#e0c592", "#c4512d", "#2c4a52", Dark: true),
        new("#fbe1dc", "#eda9a6", "#7b1e3a", "#e8603c", Dark: true),
        new("#46566b", "#1c222b", "#f4c95e", "#9fc0d8"),
        new("#dcefe4", "#a3cfb8", "#1c5a4a", "#f08a5d", Dark: true),
        new("#34303c", "#0f0d12", "#ff5c8a", "#ff9d6c"),
        new("#12789b", "#062a45", "#ffe3a3", "#5fd0e0"),
    ];

    private static readonly Action<StringBuilder, Palette, Dice>[] Motifs = [Hills, Arcs, Tiles, Orbits, Bands, Halftone, Spines, Discs];

    public static bool HasDarkTitle(string slug) => Palettes[Hash(slug) % Palettes.Length].Dark;

    /// <summary>Numbers and colours only: nothing of the book gets into the markup.</summary>
    public static string Svg(string slug)
    {
        var hash = Hash(slug);
        var palette = Palettes[hash % Palettes.Length];
        var svg = new StringBuilder();
        Add(svg, $"""<svg viewBox="0 0 {Width} {Height}" preserveAspectRatio="xMidYMax slice" focusable="false"><defs><linearGradient id="c{hash:x}" x1="0" y1="0" x2=".6" y2="1"><stop stop-color="{palette.From}"/><stop offset="1" stop-color="{palette.To}"/></linearGradient></defs><rect width="{Width}" height="{Height}" fill="url(#c{hash:x})"/>""");
        Motifs[hash / 97 % Motifs.Length](svg, palette, new Dice(hash));
        return svg.Append("</svg>").ToString();
    }

    private static void Hills(StringBuilder svg, Palette p, Dice dice)
    {
        Add(svg, $"""<circle cx="{dice.Next(90, 220)}" cy="{dice.Next(255, 275)}" r="{dice.Next(40, 56)}" fill="{p.First}"/>""");
        for (var i = 0; i < 3; i++)
        {
            var top = 270 + i * 38;
            Add(svg, $"""<path d="M0 {top + dice.Next(-12, 20)}C{dice.Next(50, 110)} {top - 46} {dice.Next(170, 240)} {top + 50} {Width} {top + dice.Next(-24, 12)}V{Height}H0Z" fill="{(i == 1 ? p.First : p.Second)}" opacity="{(i + 2) * 2}0%"/>""");
        }
    }

    private static void Arcs(StringBuilder svg, Palette p, Dice dice)
    {
        var x = dice.Next(0, 2) * Width;
        for (var i = 5; i > 0; i--)
        {
            Add(svg, $"""<circle cx="{x}" cy="{Height}" r="{i * 38}" fill="{(i % 2 == 1 ? p.First : p.To)}" opacity="{(i % 2 == 1 ? 100 - i * 8 : 100)}%"/>""");
        }

        Add(svg, $"""<circle cx="{x}" cy="{Height}" r="18" fill="{p.Second}"/>""");
    }

    private static void Tiles(StringBuilder svg, Palette p, Dice dice)
    {
        const int size = 60;
        for (var y = Height - 3 * size; y < Height; y += size)
        {
            for (var x = 0; x < Width; x += size)
            {
                var (cx, cy) = (x + dice.Next(0, 2) * size, y + dice.Next(0, 2) * size);
                var (ax, bx) = (cx == x ? x + size : x, cy == y ? y + size : y);
                Add(svg, $"""<path d="M{cx} {cy}L{ax} {cy}A{size} {size} 0 0 {((cx == x) == (cy == y) ? 1 : 0)} {cx} {bx}Z" fill="{(dice.Next(0, 5) < 3 ? p.First : p.Second)}" opacity="{dice.Next(5, 11)}0%"/>""");
            }
        }
    }

    private static void Orbits(StringBuilder svg, Palette p, Dice dice)
    {
        var tilt = dice.Next(-35, 35);
        Add(svg, $"""<g transform="translate(150 300) rotate({tilt})" fill="none" stroke="{p.Second}" stroke-width="1.5">""");
        for (var i = 1; i <= 4; i++)
        {
            Add(svg, $"""<ellipse rx="{i * 38}" ry="{i * 17}" opacity="{110 - i * 18}%"/>""");
        }

        Add(svg, $"""<circle r="24" fill="{p.First}" stroke="none"/><circle cx="{dice.Next(70, 80)}" cy="{dice.Next(-4, 5)}" r="8" fill="{p.Second}" stroke="none"/><circle cx="-152" r="11" fill="{p.First}" stroke="none"/></g>""");
    }

    private static void Bands(StringBuilder svg, Palette p, Dice dice)
    {
        Add(svg, $"""<g transform="rotate({dice.Next(-38, -20)} 150 300)">""");
        for (var (i, y) = (0, 245); y < 490; i++)
        {
            var height = dice.Next(8, 44);
            Add(svg, $"""<rect x="-150" y="{y}" width="600" height="{height}" fill="{(i % 2 == 0 ? p.First : p.Second)}" opacity="{dice.Next(5, 11)}0%"/>""");
            y += height + dice.Next(5, 16);
        }

        svg.Append("</g>");
    }

    private static void Halftone(StringBuilder svg, Palette p, Dice dice)
    {
        var lean = dice.Next(-3, 4);
        for (var row = 0; row < 7; row++)
        {
            for (var column = 0; column < 9; column++)
            {
                var radius = Math.Clamp(row * 2 + lean * (column - 4) / 2 + 2, 1, 17);
                Add(svg, $"""<circle cx="{column * 36 + 6}" cy="{row * 32 + 208}" r="{radius}" fill="{((row + column) % 7 == 0 ? p.Second : p.First)}"/>""");
            }
        }
    }

    private static void Spines(StringBuilder svg, Palette p, Dice dice)
    {
        for (var x = 18; x < 270;)
        {
            var (width, height) = (dice.Next(16, 40), dice.Next(80, 160));
            var tone = dice.Next(0, 3) switch { 0 => p.Second, 1 => p.First, _ => p.To };
            Add(svg, $"""<rect x="{x}" y="{372 - height}" width="{width}" height="{height}" rx="3" fill="{tone}"/><rect x="{x}" y="{390 - height}" width="{width}" height="4" fill="{p.From}" opacity="60%"/>""");
            x += width + 4;
        }

        Add(svg, $"""<rect y="372" width="{Width}" height="5" fill="{p.Second}"/>""");
    }

    private static void Discs(StringBuilder svg, Palette p, Dice dice)
    {
        var (x, y) = (dice.Next(80, 130), dice.Next(294, 312));
        Add(svg, $"""<circle cx="{x}" cy="{y}" r="82" fill="{p.First}" opacity="90%"/><circle cx="{x + 92}" cy="{y + 34}" r="74" fill="{p.Second}" opacity="75%"/><circle cx="{x + 30}" cy="{y + 96}" r="46" fill="{p.To}" opacity="80%"/>""");
    }

    private static void Add(StringBuilder svg, FormattableString markup) => svg.Append(markup.ToString(CultureInfo.InvariantCulture));

    /// <summary>FNV-1a: <see cref="string.GetHashCode()"/> differs from one start of the process to the next.</summary>
    private static int Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return (int)((hash ^ (hash >> 15)) & 0x7fffffff);
    }

    private sealed class Dice(int seed)
    {
        private uint state = (uint)seed | 1;

        public int Next(int from, int below)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return from + (int)(state % (uint)(below - from));
        }
    }
}
