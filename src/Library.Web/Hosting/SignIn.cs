using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Library.Web.Hosting;

/// <summary>One shared password, a cookie, and a limit on how fast the password can be guessed.</summary>
internal static partial class SignIn
{
    public const string Path = "/login";

    /// <summary>Sign-in attempts per client address and minute.</summary>
    public const int AttemptsPerMinute = 10;

    private const string RateLimit = "sign-in";

    public static IServiceCollection AddSignIn(this IServiceCollection services)
    {
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = "library-web";
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.LoginPath = Path;
            o.ExpireTimeSpan = TimeSpan.FromDays(14);
            o.Events.OnRedirectToLogin = context =>
            {
                // A script cannot use the sign-in page; a browser that asks for a page can.
                if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path.StartsWithSegments("/_blazor"))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                }
                else
                {
                    context.Response.Redirect(context.RedirectUri);
                }

                return Task.CompletedTask;
            };
        });
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = static (context, _) =>
            {
                context.HttpContext.Response.Headers.RetryAfter = "60";
                Log.Limited(context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>(), context.HttpContext.Connection.RemoteIpAddress?.ToString());
                return ValueTask.CompletedTask;
            };
            o.AddPolicy(RateLimit, static context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                static _ => new FixedWindowRateLimiterOptions { PermitLimit = AttemptsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });
        return services;
    }

    public static void MapSignIn(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Path, SignInAsync).AllowAnonymous().RequireRateLimiting(RateLimit);
        endpoints.MapPost("/logout", SignOutAsync);
    }

    private static async Task<RedirectHttpResult> SignInAsync(HttpContext context, IOptions<WebOptions> options, ILogger<Program> logger, [FromForm] string? password, [FromForm] string? returnUrl)
    {
        var target = RedirectHttpResult.IsLocalUrl(returnUrl) ? returnUrl! : "/";
        if (!Matches(password ?? "", options.Value.Password))
        {
            Log.Refused(logger, context.Connection.RemoteIpAddress?.ToString());
            return TypedResults.LocalRedirect(string.Create(CultureInfo.InvariantCulture, $"{Path}?wrong=true&returnUrl={Uri.EscapeDataString(target)}"));
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "library")], CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignInAsync(new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
        return TypedResults.LocalRedirect(target);
    }

    // The form parameter is what makes the antiforgery middleware check this request; nothing reads its value.
    private static async Task<RedirectHttpResult> SignOutAsync(HttpContext context, [FromForm] string? reason)
    {
        await context.SignOutAsync();
        return TypedResults.LocalRedirect(Path);
    }

    /// <summary>Hashed first, so that neither the content nor the length of the password shows in the time it takes.</summary>
    private static bool Matches(string given, string expected) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in with a wrong password from {Address}")]
        public static partial void Refused(ILogger logger, string? address);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Too many sign-in attempts from {Address}")]
        public static partial void Limited(ILogger logger, string? address);
    }
}
