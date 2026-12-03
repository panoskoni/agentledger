using AgentLedger.Samples.Portal.Constants;
using AgentLedger.Samples.Portal.Dtos.Health.Responses;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.Portal.Handlers;

/// <summary>
/// Reports whether the portal host is running.
/// </summary>
internal class HealthHandler : BaseHandler
{
    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RouteNames.Health);

        group.MapGet(string.Empty, GetHealthAsync)
            .WithName(nameof(GetHealthAsync))
            .AllowAnonymous()
            .Produces<HealthResponse>(StatusCodes.Status200OK);
    }

    #endregion

    #region Endpoints

    /// <summary>
    /// Returns the status of the host and the time the check ran.
    /// </summary>
    /// <remarks>
    /// - Not a BFF API endpoint, so container health checks need no anti-forgery header.
    /// - The time comes from <see cref="TimeProvider"/>, so tests can pin it.
    /// </remarks>
    /// <response code="200">The host is running.</response>
    private static Task<IResult> GetHealthAsync(
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        var response = new HealthResponse(Status: "Healthy", CheckedAt: timeProvider.GetUtcNow());

        return Task.FromResult(Results.Ok(response));
    }

    #endregion
}
