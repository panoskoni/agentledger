using System.Text.Json.Serialization;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Sets how the endpoints read and write JSON.
/// </summary>
internal static class JsonExtensions
{
    public static IServiceCollection AddSampleJson(this IServiceCollection services)
    {
        return services.ConfigureHttpJsonOptions(options =>
        {
            // By name, so a caller reads "Waiting" instead of a number.
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        });
    }
}
