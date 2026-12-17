using AgentLedger.Samples.FakePayments;

var builder = WebApplication.CreateBuilder(args);

var startup = new Startup(builder.Configuration);
startup.ConfigureServices(builder.Services);

var app = builder.Build();
await startup.ConfigureAsync(app);

await app.RunAsync();
