namespace Library.Web.Hosting;

/// <param name="Key">The value of the cookie and of <c>data-theme</c>.</param>
internal sealed record Theme(string Key, string Name, IReadOnlyList<string> Fonts)
{
    /// <summary>Set by app.js and read here, so that the first paint is right already.</summary>
    public const string Cookie = "library-theme";

    private static readonly string[] Lounge = ["figtree-latin", "bodoni-moda-latin"];

    /// <summary>The first one is the default.</summary>
    public static IReadOnlyList<Theme> All { get; } =
    [
        new("dark", "Dark", Lounge),
        new("light", "Light", Lounge),
        new("terminal", "Terminal", ["jetbrains-mono-latin", "departure-mono-latin"]),
    ];

    public static Theme Of(HttpContext context) => All.FirstOrDefault(t => t.Key == context.Request.Cookies[Cookie]) ?? All[0];
}
