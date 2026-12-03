using System.ClientModel;
using AgentLedger.Samples.RefundAgent.Options;
using AgentLedger.Samples.RefundAgent.Services;
using AgentLedger.Samples.RefundAgent.Tools;
using Microsoft.Extensions.AI;
using OpenAI;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Registers what the refund workflow needs: its options, its model, its tools and the payment
/// client.
/// </summary>
internal static class RefundWorkflowExtensions
{
    public static IServiceCollection AddRefundWorkflow(this IServiceCollection services, IConfiguration configuration)
    {
        var modelOptions = configuration.GetSection(ModelOptions.SectionName).Get<ModelOptions>() ?? new ModelOptions();
        var paymentsOptions = configuration.GetSection(PaymentsOptions.SectionName).Get<PaymentsOptions>() ?? new PaymentsOptions();

        services.AddSingleton(configuration.GetSection(RefundOptions.SectionName).Get<RefundOptions>() ?? new RefundOptions());
        services.AddSingleton(configuration.GetSection(DemoOptions.SectionName).Get<DemoOptions>() ?? new DemoOptions());
        services.AddSingleton<OrderCatalog>();
        services.AddSingleton<CrashDemo>();
        services.AddHttpClient<PaymentsClient>(client => client.BaseAddress = paymentsOptions.BaseUrl);
        services.AddTransient<LookUpOrderTool>();
        services.AddTransient<PayRefundTool>();

        // The telemetry client records the inference span under the step span of the model call.
        // No function invocation: the workflow calls every tool itself, as a journaled step.
        services.AddChatClient(_ => CreateModel(modelOptions)).UseOpenTelemetry();

        return services;
    }

    private static IChatClient CreateModel(ModelOptions options)
    {
        if (string.Equals(options.Provider, ModelOptions.ScriptedProvider, StringComparison.OrdinalIgnoreCase))
        {
            return new ScriptedChatClient();
        }

        if (!string.Equals(options.Provider, ModelOptions.OpenAiProvider, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(options.Name))
        {
            throw new InvalidOperationException($"Model:Provider must be '{ModelOptions.ScriptedProvider}', or '{ModelOptions.OpenAiProvider}' with a Model:Name.");
        }

        // A local server such as Ollama needs no key, but the client needs one to send.
        var client = new OpenAIClient(
            new ApiKeyCredential(options.ApiKey ?? "no-key"),
            new OpenAIClientOptions { Endpoint = options.Endpoint });

        return client.GetChatClient(options.Name).AsIChatClient();
    }
}
