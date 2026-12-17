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

            // By default a bool that the body leaves out reads as false, so an unfinished decision
            // rejected a refund, and an unfinished settlement said that no payment was made. The
            // OpenAPI document calls both required; a body without one is a 400.
            options.SerializerOptions.RespectRequiredConstructorParameters = true;
        });
    }
}
