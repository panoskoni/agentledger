using System.Net;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Forwarder;

namespace AgentLedger.Samples.Portal.Tests.Fixtures;

/// <summary>
/// The portal in the test process: the real Duende BFF and OpenID Connect handler with a stubbed
/// provider and a stubbed refund agent behind them, the sessions in memory and a page of its own in
/// place of the built React app.
/// </summary>
/// <param name="usesHttps">Whether the portal is configured with an HTTPS address.</param>
internal sealed class PortalFactory(bool usesHttps = false) : WebApplicationFactory<Program>
{
    public const string PageTitle = "The page of the tests";

    // The repository holds no built React app, so the tests bring the page the portal serves.
    private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("agentledger-portal-");

    public StubIdentityProvider IdentityProvider { get; } = new();

    public StubRefundAgent RefundAgent { get; } = new();

    /// <summary>
    /// Creates a client with a cookie jar of its own, like a browser that nobody signed in with. It
    /// does not follow redirects, so a test sees where the portal sends the browser.
    /// </summary>
    public HttpClient CreateVisitor()
    {
        return CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri(usesHttps ? "https://localhost" : "http://localhost")
        });
    }

    /// <summary>
    /// Creates a client that went through the whole sign-in: the redirect to the provider, the
    /// callback with a code, the exchange of the code for tokens, and the session cookie.
    /// </summary>
    public async Task<HttpClient> CreateSignedInUserAsync()
    {
        var client = CreateVisitor();
        var callback = await CompleteSignInAsync(client);
        callback.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callback.Headers.Location.ShouldBe(new Uri("/refunds", UriKind.Relative));

        return client;
    }

    /// <summary>
    /// Starts a sign-in and answers it the way the provider does, and returns what the portal says
    /// to the callback.
    /// </summary>
    public async Task<HttpResponseMessage> CompleteSignInAsync(HttpClient client)
    {
        var login = await client.GetAsync("/bff/login?returnUrl=/refunds", TestContext.Current.CancellationToken);
        login.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var authorization = QueryHelpers.ParseQuery(login.Headers.Location.ShouldNotBeNull().Query);
        IdentityProvider.Nonce = authorization["nonce"];

        return await client.GetAsync($"/signin-oidc?code=code&state={Uri.EscapeDataString(authorization["state"].ToString())}", TestContext.Current.CancellationToken);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The environment of the container image; in Development the BFF also answers its diagnostics.
        builder.UseEnvironment(Environments.Production);

        // Over the level of appsettings.json, so the output of a test run shows only what went wrong.
        // The BFF warns about every call it refuses, which the tests ask for, and reports its missing
        // licence key as an error on every start, which is the trial mode the portal runs in.
        builder.UseSetting("Logging:LogLevel:Default", nameof(LogLevel.Warning));
        builder.UseSetting("Logging:LogLevel:Duende", nameof(LogLevel.Error));
        builder.UseSetting("Logging:LogLevel:Duende.Private.Licencing", nameof(LogLevel.None));
        builder.UseSetting("Portal:Authority", StubIdentityProvider.Issuer);
        if (usesHttps)
        {
            builder.UseSetting(WebHostDefaults.ServerUrlsKey, "https://localhost");
        }

        File.WriteAllText(Path.Combine(_webRoot.FullName, "index.html"), $"<!doctype html><title>{PageTitle}</title>");
        builder.UseWebRoot(_webRoot.FullName);

        builder.ConfigureTestServices(services =>
        {
            // For every scheme, because the BFF gives its OpenID Connect scheme a name of its own. The
            // endpoints and the key come from here instead of the discovery document of the provider.
            services.ConfigureAll<OpenIdConnectOptions>(options =>
            {
                options.Configuration = StubIdentityProvider.CreateConfiguration();
                options.BackchannelHttpHandler = IdentityProvider;
            });

            // The client credentials token is fetched through the HTTP client factory, not through the
            // handler of the sign-in.
            services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => IdentityProvider));
            services.Replace(ServiceDescriptor.Singleton<IForwarderHttpClientFactory>(new StubForwarderHttpClientFactory(RefundAgent)));
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        // The host is gone by now, so nothing holds the page open.
        if (_webRoot.Exists)
        {
            _webRoot.Delete(recursive: true);
        }
    }

    // The forwarder of YARP, under the BFF, builds its HTTP client itself; this hands it the stub.
    private sealed class StubForwarderHttpClientFactory(HttpMessageHandler handler) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context)
        {
            return new HttpMessageInvoker(handler, disposeHandler: false);
        }
    }
}
