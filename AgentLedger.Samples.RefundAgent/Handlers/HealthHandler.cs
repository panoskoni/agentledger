using AgentLedger.Samples.RefundAgent.Constants;
using AgentLedger.Samples.RefundAgent.Dtos.Health.Responses;
using Microsoft.AspNetCore.Mvc;

namespace AgentLedger.Samples.RefundAgent.Handlers;

/// <summary>
/// Reports whether the sample host is running.
/// </summary>
internal class HealthHandler : BaseHandler
{
    #region EndpointMapping

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RouteNames.Health);

        group.MapGet(string.Empty, GetHealthAsync)
            .WithName(nameof(GetHealthAsync))
            .Produces<HealthResponse>(StatusCodes.Status200OK);
    }

    #endregion

    #region Endpoints

    /// <summary>
    /// Returns the status of the host and the time the check ran.
    /// </summary>
    /// <remarks>
    /// - The crash demo waits for this endpoint after a restart before it checks the runs.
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
