using System.Collections.Concurrent;
using System.Net;

namespace AgentLedger.Samples.Portal.Tests.Fixtures;

/// <summary>
/// The refund agent behind the portal: it records every call that was forwarded to it, and answers
/// with headers that would weaken the page if the portal passed them on.
/// </summary>
internal sealed class StubRefundAgent : HttpMessageHandler
{
    private readonly ConcurrentQueue<ForwardedCall> _calls = new();

    /// <summary>
    /// The calls that reached the refund agent, oldest first.
    /// </summary>
    public IReadOnlyCollection<ForwardedCall> Calls => [.. _calls];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new ForwardedCall(
            request.Method.Method,
            request.RequestUri!.PathAndQuery,
            request.Headers.Authorization?.ToString(),
            HasCookie: request.Headers.Contains("Cookie")));

        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { Answered = true }) };
        response.Headers.Add("Content-Security-Policy", "default-src *");
        response.Headers.Add("X-Frame-Options", "ALLOWALL");
        response.Headers.Add("Referrer-Policy", "unsafe-url");

        return Task.FromResult(response);
    }
}

/// <summary>
/// A call that the portal forwarded to the refund agent.
/// </summary>
internal sealed record ForwardedCall(string Method, string PathAndQuery, string? Authorization, bool HasCookie);
