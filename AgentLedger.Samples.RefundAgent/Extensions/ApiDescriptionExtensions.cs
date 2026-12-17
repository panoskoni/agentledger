using System.Reflection;

namespace AgentLedger.Samples.RefundAgent.Extensions;

/// <summary>
/// Describes the API of the refund agent with OpenAPI. The build writes the document into the React
/// app of the portal, which generates its types from it.
/// </summary>
/// <remarks>
/// The host serves no endpoint for the document, so there is no route to secure.
/// </remarks>
internal static class ApiDescriptionExtensions
{
    // The tool of Microsoft.Extensions.ApiDescription.Server that starts this host during a build.
    private const string DocumentGeneratorName = "GetDocument.Insider";

    /// <summary>
    /// Whether a build started the host only to read its endpoints.
    /// </summary>
    public static bool IsDocumentGeneration()
    {
        return Assembly.GetEntryAssembly()?.GetName().Name == DocumentGeneratorName;
    }

    /// <summary>
    /// Registers the document of the API.
    /// </summary>
    public static IServiceCollection AddApiDescription(this IServiceCollection services)
    {
        // The descriptions are the XML comments, with the line endings of the checkout. The document
        // is committed, so it must be the same on Windows and on Linux.
        services.AddOpenApi(options => options.AddSchemaTransformer((schema, _, _) =>
        {
            schema.Description = schema.Description?.ReplaceLineEndings("\n");

            return Task.CompletedTask;
        }));

        return services;
    }
}
