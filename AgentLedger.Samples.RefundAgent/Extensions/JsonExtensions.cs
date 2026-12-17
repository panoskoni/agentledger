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

            // The web defaults also read a number from a string, so the OpenAPI document would call
            // every number an integer or a string. No request of the API holds a number.
            options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });
    }
}
