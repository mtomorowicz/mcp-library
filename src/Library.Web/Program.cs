using System.Net;
using Library.Infrastructure.Configuration;
using Library.Web.Components;
using Library.Web.Hosting;
using Library.Web.Reading;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentAliases(
    ("PG_CONNECTION", "Library:ConnectionString"),
    ("WEB_PASSWORD", "Web:Password"),
    ("LIBRARY_TOKEN", "Web:McpToken"));

// Neither migrates nor checks the model at start: the Status page has to work while those services are down.
builder.Services.AddLibraryInfrastructure(builder.Configuration);
builder.Services.AddLibraryHealthChecks().AddCheck<SchemaHealthCheck>("schema");
builder.Services.AddOptions<WebOptions>()
    .Bind(builder.Configuration.GetSection(WebOptions.Section))
    .ValidateDataAnnotations()
    .Validate(o => string.IsNullOrEmpty(o.ProxyAddress) || IPAddress.TryParse(o.ProxyAddress, out _), "Web:ProxyAddress is not an IP address")
    .ValidateOnStart();
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<WebOptions>>((headers, options) =>
{
    if (!string.IsNullOrEmpty(options.Value.ProxyAddress))
    {
        headers.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        // Loopback is trusted by default.
        headers.KnownIPNetworks.Clear();
        headers.KnownProxies.Clear();
        headers.KnownProxies.Add(IPAddress.Parse(options.Value.ProxyAddress));
    }
});
builder.Services.AddSingleton<SchemaGate>();
builder.Services.AddSingleton<StatusReader>();
builder.Services.AddSingleton<UploadStore>();
builder.Services.AddSingleton<UiUsageRecorder>();
builder.Services.AddSingleton<BookFiles>();
builder.Services.AddSingleton<Covers>();
builder.Services.AddSingleton<LoadHistory>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LoadHistory>());

// The container has no writable folder of its own, so the keys end with the process and a restart signs everybody out.
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddSignIn();
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddAntiforgery(o => o.Cookie.Name = "library-web-form");
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler("/problem/500", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/problem/{0}", createScopeForStatusCodePages: true);
app.Use((context, next) =>
{
    // The problem page is only shown, never posted to; as a POST it would read the very form that was refused.
    if (context.Features.Get<IStatusCodeReExecuteFeature>() is not null || context.Features.Get<IExceptionHandlerFeature>() is not null)
    {
        context.Request.Method = HttpMethods.Get;
    }

    return next(context);
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.UseMiddleware<SchemaGateMiddleware>();

// The process only, so that the container is not called unhealthy for a model server that is still loading; the Status page names each service.
app.MapHealthChecks("/healthz", new() { Predicate = _ => false }).AllowAnonymous();
app.MapStaticAssets().AllowAnonymous();
app.MapSignIn();
app.MapUpload();
app.MapAssets();
app.MapCovers();
app.MapLoad();
app.MapDies();
app.MapRazorComponents<App>()
    // SecurityHeadersMiddleware sends the whole policy; two headers would be checked one after the other.
    .AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null);

await app.RunAsync();

public partial class Program;
