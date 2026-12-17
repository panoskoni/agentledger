using AgentLedger.Samples.RefundAgent;
using AgentLedger.Samples.RefundAgent.Extensions;
using AgentLedger.Samples.RefundAgent.Services;

if (args.Contains(HealthProbe.Argument))
{
    return await HealthProbe.RunAsync(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"));
}

var builder = WebApplication.CreateBuilder(args);

var startup = new Startup(builder.Configuration, ApiDescriptionExtensions.IsDocumentGeneration());
startup.ConfigureServices(builder.Services);

var app = builder.Build();
await startup.ConfigureAsync(app);

await app.RunAsync();

return 0;
