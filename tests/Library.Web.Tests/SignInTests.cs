using System.Net;
using System.Text.RegularExpressions;
using Library.Web.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed partial class SignInTests(WebFixture web)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/books/flatland")]
    [InlineData("/status")]
    [InlineData("/add")]
    [InlineData("/books/flatland/remove")]
    [InlineData("/no/such/page")]
    public async Task A_page_sends_a_stranger_to_the_sign_in_page(string path)
    {
        using var browser = web.Factory.CreateBrowser();

        using var response = await browser.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.PathAndQuery.ShouldStartWith("/login?ReturnUrl=");
    }

    /// <summary>Asks the routing table instead of a list kept by hand, so that a new endpoint is open only on purpose.</summary>
    [Fact]
    public async Task Only_the_sign_in_page_the_problem_page_the_health_check_and_static_files_are_open()
    {
        using var browser = web.Factory.CreateBrowser();
        _ = await browser.GetStringAsync("/login");
        var endpoints = web.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var open = endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => !IsStaticFile(p))
            .Distinct().Order(StringComparer.Ordinal);
        open.ShouldBe(["/healthz", "/login", "/problem/{Code:int}"]);

        foreach (var endpoint in endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null))
        {
            var path = "/" + Parameter().Replace(endpoint.RoutePattern.RawText!.TrimStart('/'), "1");
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods is [var first, ..] ? first : "GET";
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            using var response = await browser.SendAsync(request);
            response.StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task The_right_password_leads_back_to_the_page_that_was_asked_for()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot);
        using var browser = factory.CreateBrowser();

        using var response = await WebFactory.SignInAsync(browser, WebFactory.Password, "/books/flatland");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldBe("/books/flatland");
        (await browser.GetAsync("/books/flatland")).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var signedOut = await WebFactory.PostFormAsync(browser, "/", "/logout");
        signedOut.Headers.Location!.ToString().ShouldBe("/login");
        (await browser.GetAsync("/books/flatland")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task Another_site_cannot_sign_somebody_out()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot);
        using var browser = await factory.SignedInAsync();

        using var forged = await browser.PostAsync("/logout", new FormUrlEncodedContent([]));

        forged.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await browser.GetAsync("/books/flatland")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    public async Task Signing_in_never_leads_to_another_site(string returnUrl)
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot);
        using var browser = factory.CreateBrowser();

        using var response = await WebFactory.SignInAsync(browser, WebFactory.Password, returnUrl);

        response.Headers.Location!.ToString().ShouldBe("/");
    }

    [Theory]
    [InlineData("/login?wrong=x")]
    [InlineData("/login?wrong=")]
    [InlineData("/login?wrong=true&wrong=false")]
    public async Task A_value_in_the_address_that_makes_no_sense_is_still_the_sign_in_page(string address)
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot);
        using var browser = factory.CreateBrowser();

        using var response = await browser.GetAsync(address);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("name=\"password\"");
    }

    [Fact]
    public async Task Wrong_passwords_are_refused_and_then_slowed_down()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot);
        using var browser = factory.CreateBrowser();

        for (var i = 0; i < SignIn.AttemptsPerMinute; i++)
        {
            using var refused = await WebFactory.SignInAsync(browser, "guess " + i);
            refused.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            refused.Headers.Location!.ToString().ShouldStartWith("/login?wrong=true");
        }

        (await browser.GetStringAsync("/login?wrong=true")).ShouldContain("That password is not right.");

        // The right password has to wait as well, otherwise the limit would tell a guesser which one it is.
        using var limited = await WebFactory.SignInAsync(browser, WebFactory.Password);
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await limited.Content.ReadAsStringAsync()).ShouldContain("Wait a minute");
        (await browser.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task A_form_without_its_token_is_refused()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot);
        using var browser = factory.CreateBrowser();
        using var form = new FormUrlEncodedContent([KeyValuePair.Create("password", WebFactory.Password)]);

        using var response = await browser.PostAsync("/login", form);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("This page is out of date");
    }

    [Theory]
    [InlineData("", "Set WEB_PASSWORD")]
    [InlineData("change-me", "at least 10 characters")]
    public async Task The_host_does_not_start_without_a_real_password(string password, string reason)
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot, password: password);

        Should.Throw<Exception>(() => factory.CreateClient()).ToString().ShouldContain(reason);
    }

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    [Fact]
    public async Task The_sign_in_page_brings_its_font()
    {
        using var browser = web.Factory.CreateBrowser();
        var html = await browser.GetStringAsync("/login");
        var font = Preload().Match(html).Groups[1].Value;

        using var response = await browser.GetAsync(font);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("font/woff2");
        (await browser.GetStringAsync(Stylesheet().Match(html).Groups[1].Value)).ShouldContain(Path.GetFileName(font));
    }

    [GeneratedRegex("<link rel=\"preload\" href=\"([^\"]+)\" as=\"font\"")]
    private static partial Regex Preload();

    [GeneratedRegex("<link rel=\"stylesheet\" href=\"([^\"]+)\"")]
    private static partial Regex Stylesheet();

    private static bool IsStaticFile(string path) => Path.HasExtension(path) && !path.StartsWith("/_blazor", StringComparison.Ordinal);
}
