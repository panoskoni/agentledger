using AgentLedger.Samples.FakePayments.Constants;

namespace AgentLedger.Samples.FakePayments.Services;

/// <summary>
/// Asks the running host for its health, for the health check of its container.
/// </summary>
/// <remarks>
/// The image is chiseled, so it holds neither a shell nor a tool that could call the host. The
/// container starts the host a second time instead, with <see cref="Argument"/>: that process asks
/// the first one, says the result with its exit code and ends without starting a host of its own.
/// </remarks>
internal static class HealthProbe
{
    public const string Argument = "--check-health";

    // The port the ASP.NET Core images listen on.
    private const string DefaultPort = "8080";

    // The health endpoint answers from memory, so a host that needs 3 seconds is stuck. The compose
    // file gives a check 5 seconds, which leaves 2 for the start of this process.
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Returns 0 when the host on this machine answers its health endpoint, otherwise 1.
    /// </summary>
    /// <param name="httpPorts">The value of <c>ASPNETCORE_HTTP_PORTS</c>, which the host listens on; the first port is asked.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    public static async Task<int> RunAsync(string? httpPorts, CancellationToken cancellationToken = default)
    {
        var port = httpPorts?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? DefaultPort;

        // Docker can hand every container the proxy of the machine, which cannot reach this address.
        using var handler = new HttpClientHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = s_timeout };
        try
        {
            using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{port}{RouteNames.Health}"), cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return 0;
            }

            await Console.Error.WriteLineAsync($"The host answered its health check with {(int)response.StatusCode}.");
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            // Docker keeps the output of the last checks, so docker inspect shows why a check failed.
            await Console.Error.WriteLineAsync($"The host did not answer its health check: {exception.Message}");
        }

        return 1;
    }
}
