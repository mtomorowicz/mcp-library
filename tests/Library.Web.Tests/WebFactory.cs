using System.Net;
using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Library.Web.Tests;

/// <summary>Boots the real host against a test database; the model servers are fakes for searching and a URL for the health checks.</summary>
internal sealed partial class WebFactory(string? connectionString, string dataRoot, Uri? models = null, string password = WebFactory.Password) : WebApplicationFactory<Program>
{
    public const string Password = "correct horse battery";

    /// <summary>Nothing listens here.</summary>
    private static readonly Uri Nowhere = new("http://127.0.0.1:9");

    private bool onSocket;

    /// <summary>Replaces the fake that embeds by words.</summary>
    public IEmbeddingClient Embeddings { get; init; } = new WordEmbeddingClient();

    /// <summary>Replaces the fake that scores by shared words.</summary>
    public IRerankClient Reranker { get; init; } = new OverlapRerankClient();

    /// <summary>Further settings, applied last.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Web:Password", password);
        builder.UseSetting("Web:McpToken", "mcp-token-0123456789");
        builder.UseSetting("Library:DataRoot", dataRoot);
        builder.UseSetting("Library:ConnectionString", connectionString ?? "");
        builder.UseSetting("Models:EmbedUrl", (models ?? Nowhere).ToString());
        builder.UseSetting("Models:RerankUrl", (models ?? Nowhere).ToString());
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmbeddingClient>();
            services.AddSingleton(Embeddings);
            services.RemoveAll<IRerankClient>();
            services.AddSingleton(Reranker);
        });
    }

    /// <summary>A client that keeps cookies and shows redirects instead of following them.</summary>
    public HttpClient CreateBrowser()
    {
        if (!onSocket)
        {
            return CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        }

        // The factory's own client for Kestrel follows redirects whatever the options say.
        StartServer();
        return new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = ClientOptions.BaseAddress };
    }

    /// <summary>Real Kestrel on a free port instead of the in-memory server.</summary>
    public void ListenOnSocket()
    {
        onSocket = true;
        UseKestrel(0);
    }

    public async Task<HttpClient> SignedInAsync()
    {
        var browser = CreateBrowser();
        using var response = await SignInAsync(browser, password);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldBe("/");
        return browser;
    }

    public static async Task<HttpResponseMessage> SignInAsync(HttpClient browser, string password, string returnUrl = "") =>
        await PostFormAsync(browser, "/login", "/login", ("password", password), ("returnUrl", returnUrl));

    /// <summary>Opens the page for its antiforgery token, then sends the form the way a browser does.</summary>
    public static async Task<HttpResponseMessage> PostFormAsync(HttpClient browser, string page, string action, params (string Name, string Value)[] fields)
    {
        var token = TokenIn(await browser.GetStringAsync(page));
        using var form = new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
        return await browser.PostAsync(action, form);
    }

    public static string TokenIn(string html) => WebUtility.HtmlDecode(Token().Match(html).Groups[1].Value);

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private sealed class WordEmbeddingClient : IEmbeddingClient
    {
        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(Embed).ToList());

        private static ReadOnlyMemory<float> Embed(string text)
        {
            var vector = new float[1024];
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                vector[Math.Abs(string.GetHashCode(word, StringComparison.OrdinalIgnoreCase)) % vector.Length] += 1;
            }

            var norm = MathF.Sqrt(vector.Sum(v => v * v));
            return norm == 0 ? vector : vector.Select(v => v / norm).ToArray();
        }
    }

    private sealed class OverlapRerankClient : IRerankClient
    {
        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken)
        {
            var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Task.FromResult<IReadOnlyList<RerankScore>>(documents
                .Select((d, i) => new RerankScore(i, d.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(terms.Contains)))
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Index)
                .ToList());
        }
    }
}
