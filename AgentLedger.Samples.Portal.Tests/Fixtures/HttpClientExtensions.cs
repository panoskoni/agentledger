namespace AgentLedger.Samples.Portal.Tests.Fixtures;

/// <summary>
/// Calls the portal the way the React app does.
/// </summary>
internal static class HttpClientExtensions
{
    /// <summary>
    /// Sends a request with <c>X-CSRF: 1</c>, or without it, as a form or a link of another site would.
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(this HttpClient client, HttpMethod method, string path, bool withAntiForgeryHeader = true)
    {
        using var request = new HttpRequestMessage(method, path);
        if (withAntiForgeryHeader)
        {
            request.Headers.Add("X-CSRF", "1");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
