namespace AgentLedger.Samples.FakePayments.Handlers;

/// <summary>
/// The base of every endpoint handler. A handler owns one resource and maps all of its
/// endpoints in <see cref="MapEndpoints"/>.
/// </summary>
internal abstract class BaseHandler
{
    public abstract void MapEndpoints(IEndpointRouteBuilder endpoints);
}
