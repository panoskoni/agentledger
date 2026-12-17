using System.Net.Http.Headers;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.Core.Stores;
using AgentLedger.Samples.RefundAgent.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AgentLedger.Samples.RefundAgent.Tests.Fixtures;

/// <summary>
/// The refund agent in the test process: the in-memory journal and request store, tokens signed by
/// <see cref="TestTokens.SigningKey"/>, a stubbed payment API, a fake clock and no background
/// resumer, so each test executes the runs itself with <see cref="ResumeAsync"/>.
/// </summary>
internal sealed class RefundAgentFactory : WebApplicationFactory<Program>
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    public RefundAgentFactory()
    {
        Journal = new FaultyJournalStore(new InMemoryJournalStore(TimeProvider));
    }

    public FakeTimeProvider TimeProvider { get; } = new(s_startTime);

    public StubPaymentsHandler Payments { get; } = new();

    /// <summary>
    /// The journal in memory, which a test can let fail the way a database does.
    /// </summary>
    public FaultyJournalStore Journal { get; }

    /// <summary>
    /// Creates a client that sends an access token of the caller, or no token at all.
    /// </summary>
    public HttpClient CreateClient(TestCaller? caller, string[]? scopes = null)
    {
        var client = CreateClient();
        if (caller is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(caller, scopes));
        }

        return client;
    }

    /// <summary>
    /// Executes a run until it completes, fails or waits, the way the background resumer would.
    /// </summary>
    public Task<WorkflowRun> ResumeAsync(Guid runId)
    {
        return Services.GetRequiredService<IWorkflowRunner>().ResumeAsync(runId, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Executes a run like <see cref="ResumeAsync"/> while the fake clock moves on, so the waits
    /// between the retries of a check pass.
    /// </summary>
    // The waits and timeouts of the retries run on the fake clock, which stands still unless a
    // test moves it; a second at a time keeps far below the lease of the run.
    public async Task<WorkflowRun> ResumeWhileTheClockRunsAsync(Guid runId)
    {
        var resume = ResumeAsync(runId);
        while (!resume.IsCompleted)
        {
            TimeProvider.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);
        }

        return await resume;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Over the level of appsettings.json, so the output of a test run shows only what went wrong.
        builder.UseSetting("Logging:LogLevel:Default", nameof(LogLevel.Warning));

        // Through the key compose sets, so a renamed key or a broken binding fails the tests. Bob
        // approves; Alice, Carol and the machine caller do not.
        builder.UseSetting("Refunds:Approvers:0", TestTokens.Bob.Id);

        // Next to the client of the users, which appsettings.json allows at index 0.
        builder.UseSetting("Authentication:AllowedClients:1", TestTokens.Machine.ClientId);
        builder.ConfigureTestServices(services =>
        {
            // The issuer and its key come from here instead of the discovery document of the demo
            // server, so the tokens of the tests are accepted and nothing is fetched.
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                options.Configuration.SigningKeys.Add(TestTokens.SigningKey);
            });

            services.AddSingleton<TimeProvider>(TimeProvider);
            services.AddSingleton<IJournalStore>(Journal);
            services.AddHttpClient<PaymentsClient>().ConfigurePrimaryHttpMessageHandler(() => Payments);

            // The resumer is internal to the library, so it is found by name. The tests execute
            // the runs themselves; a resumer claiming the same run would make them flaky.
            var resumer = services.Single(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.Name == "WorkflowResumer");
            services.Remove(resumer);
        });
    }
}
