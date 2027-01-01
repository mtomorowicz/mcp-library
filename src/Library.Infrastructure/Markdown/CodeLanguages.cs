namespace Library.Infrastructure.Markdown;

// The language ids a fenced block may carry. Publishers put CSS classes where a language belongs ("programlisting",
// "code-area"), and a reader takes whatever follows the fence for a language, so only real ids are kept.
internal static class CodeLanguages
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "shell", "zsh", "console", "powershell", "ps1", "cmd", "bat", "dockerfile", "makefile",
        "python", "py", "javascript", "js", "typescript", "ts", "jsx", "tsx", "json", "jsonc", "yaml", "yml", "toml", "ini",
        "csharp", "cs", "fsharp", "vb", "java", "kotlin", "scala", "groovy", "go", "rust", "c", "cpp", "h", "swift", "objc",
        "ruby", "rb", "php", "perl", "r", "julia", "lua", "dart", "elixir", "erlang", "haskell", "clojure", "lisp", "scheme",
        "sql", "plsql", "graphql", "html", "xml", "css", "scss", "less", "markdown", "md", "latex", "tex", "text", "txt",
        "diff", "http", "nginx", "terraform", "hcl", "protobuf", "proto", "cuda", "asm", "mermaid", "csv", "env", "properties",
        "tla", "pluscal", "cfg", "alloy", "promela", "coq", "lean", "isabelle", "ocaml", "prolog", "zig", "nim", "matlab", "wasm",
        // pandoc's label for a displayed MathML formula, which it writes as a fenced block of LaTeX.
        "math",
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tlaplus"] = "tla", ["tla+"] = "tla", ["c++"] = "cpp", ["c#"] = "csharp", ["f#"] = "fsharp",
    };

    // highlight.js and Prism write "language-x" and "lang-x"; pandoc's own highlighter writes "sourceCode x".
    private static readonly HashSet<string> Highlighters = new(StringComparer.OrdinalIgnoreCase) { "sourceCode", "highlight", "hljs", "prettyprint" };

    private static readonly string[] Prefixes = ["language-", "lang-", "highlight-source-", "highlight-"];

    // The first of the names that is a language, in lower case and without a "language-" prefix; null when none is.
    public static string? Find(IReadOnlyCollection<string> names, bool cssClasses = false)
    {
        // "sourceCode r" is pandoc's own way to say R, as bookdown and Quarto books carry it.
        var highlighted = names.Any(name => Highlighters.Contains(name.Trim('{', '}', '.', ' ')));
        foreach (var name in names)
        {
            var bare = name.Trim('{', '}', '.', ' ');
            var prefix = Prefixes.FirstOrDefault(p => bare.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            bare = prefix is null ? bare : bare[prefix.Length..];
            if (Aliases.TryGetValue(bare, out var alias))
            {
                return alias;
            }

            // Among the classes of an element, "c" and "r" are languages behind "language-" or beside the class of
            // a highlighter; alone, a class of one letter is more often a style.
            if (Known.Contains(bare) && (!cssClasses || bare.Length > 1 || prefix is not null || highlighted))
            {
                return bare.ToLowerInvariant();
            }
        }

        return null;
    }
}
