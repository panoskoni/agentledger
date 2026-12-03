using AgentLedger.Samples.Portal.Constants;
using AgentLedger.Samples.Portal.Data;
using AgentLedger.Samples.Portal.Options;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Duende.Bff;
using Duende.Bff.Builder;
using Duende.Bff.EntityFramework;
using Duende.Bff.Yarp;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AgentLedger.Samples.Portal.Extensions;

/// <summary>
/// Registers the backend for frontend: the sign-in at the OpenID Connect provider, the session
/// cookie, the server-side sessions and the forwarding to the refund agent.
/// </summary>
internal static class PortalBffExtensions
{
    // Identity scopes describe the user; a client credentials token has no user, so it asks only for
    // the API scopes of a sign-in.
    private static readonly HashSet<string> s_identityScopes = new(StringComparer.Ordinal) { "openid", "profile", "email", "offline_access" };

    /// <summary>
    /// Registers the backend for frontend of the portal.
    /// </summary>
    /// <remarks>
    /// With a connection string the sessions and the Data Protection keys live in PostgreSQL, so a
    /// restart of the host keeps everybody signed in; without one they live in memory.
    /// </remarks>
    public static IServiceCollection AddPortalBff(this IServiceCollection services, PortalOptions options, string? connectionString, bool usesHttps)
    {
        if (string.IsNullOrWhiteSpace(options.ClientId) || string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            throw new InvalidOperationException("Portal:ClientId and Portal:ClientSecret must be set.");
        }

        var scopes = options.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var bff = services.AddBff(bffOptions =>
            {
                // The pipeline in Startup adds the BFF middleware and maps the management endpoints
                // itself, so the order of the middleware is visible in one place.
                bffOptions.AutomaticallyRegisterBffMiddleware = false;
                bffOptions.AntiForgeryHeaderName = "X-CSRF";
                bffOptions.AntiForgeryHeaderValue = "1";
            })
            .ConfigureOpenIdConnect(oidc => ConfigureOpenIdConnect(oidc, options, scopes, usesHttps))
            .ConfigureCookies(cookies =>
            {
                cookies.Cookie.Name = usesHttps ? CookieNames.Secure : CookieNames.Plain;
                if (usesHttps)
                {
                    // Browsers reject a __Host- cookie without Secure, which a request over HTTP
                    // would get when the host also listens on an HTTP port.
                    cookies.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                }

                cookies.Cookie.SameSite = SameSiteMode.Strict;

                // The demo client allows no refresh token, so a session cannot outlive the
                // one-hour access token.
                cookies.ExpireTimeSpan = TimeSpan.FromHours(1);
                cookies.SlidingExpiration = false;
            })
            .AddRemoteApis();

        services.Configure<UserTokenManagementOptions>(tokens =>
            tokens.ClientCredentialsScope = Scope.ParseOrDefault(string.Join(' ', scopes.Where(scope => !s_identityScopes.Contains(scope)))));

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            bff.AddServerSideSessions();
        }
        else
        {
            bff.AddEntityFrameworkServerSideSessions<PortalDbContext, IBffServicesBuilder>(database => database.UseNpgsql(
                    connectionString,
                    npgsql => npgsql.MigrationsHistoryTable(PortalDbContext.MigrationsHistoryTable, PortalDbContext.Schema)))
                .AddSessionCleanupBackgroundProcess();

            services.AddDataProtection().PersistKeysToDbContext<PortalDbContext>();
        }

        return services;
    }

    /// <summary>
    /// Creates or updates the tables of the portal in the <c>portal</c> schema.
    /// </summary>
    public static async Task MigratePortalDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        await context.Database.MigrateAsync(cancellationToken);
    }

    private static void ConfigureOpenIdConnect(OpenIdConnectOptions oidc, PortalOptions options, string[] scopes, bool usesHttps)
    {
        oidc.Authority = options.Authority.ToString();
        oidc.ClientId = options.ClientId;
        oidc.ClientSecret = options.ClientSecret;
        oidc.ResponseType = OpenIdConnectResponseType.Code;
        oidc.UsePkce = true;
        oidc.SaveTokens = true;
        oidc.GetClaimsFromUserInfoEndpoint = true;
        oidc.MapInboundClaims = false;
        oidc.TokenValidationParameters.NameClaimType = "name";

        oidc.Scope.Clear();
        foreach (var scope in scopes)
        {
            oidc.Scope.Add(scope);
        }

        // The provider is on another site, so the browser returns from it with a cross-site
        // navigation; a Lax cookie still comes along with it, a Strict one would not. form_post
        // would return with a cross-site POST, which leaves Lax cookies behind, so the code comes
        // back in the query of a plain redirect on every scheme.
        oidc.CorrelationCookie.SameSite = SameSiteMode.Lax;
        oidc.NonceCookie.SameSite = SameSiteMode.Lax;
        oidc.ResponseMode = OpenIdConnectResponseMode.Query;

        if (!usesHttps)
        {
            // A Secure cookie is never set over HTTP.
            oidc.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            oidc.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        }

        // A user who cancels at the provider, goes back to the callback or reopens it in an old tab
        // gets a failed callback; without this the handler throws and the browser shows a blank 500.
        // The app on / shows the user as signed out, so a new sign-in is one click away. Only the
        // message is logged: the callback query can carry a code, which stays out of the logs.
        oidc.Events.OnRemoteFailure = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PortalBffExtensions));
            logger.LogWarning("The sign-in at the OpenID Connect provider failed and the user was sent back to the app: {Failure}", context.Failure?.Message);

            context.Response.Redirect("/");
            context.HandleResponse();

            return Task.CompletedTask;
        };
    }
}
