using System.Net;
using AgentLedger.Common.Exceptions;
using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// Calls the fake payment API.
/// </summary>
public sealed class PaymentsClient(HttpClient httpClient)
{
    /// <summary>
    /// Charges an order. The API charges every call, so a call is never repeated.
    /// </summary>
    /// <exception cref="ToolRejectedException">The API refused the charge with a status that says it did nothing, such as 400.</exception>
    public async Task<PaymentReceipt> ChargeAsync(RefundPayment payment, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "charges") { Content = JsonContent.Create(payment) };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await httpClient.SendAsync(request, cancellationToken);

        // A refusal is the same on every attempt and says the charge did not happen; a timeout
        // (408), a conflict (409) and a rate limit (429) do not say that, and neither does any other
        // failure, so those stay an exception the check settles.
        if ((int)response.StatusCode is >= 400 and < 500 and not 408 and not 409 and not 429)
        {
            throw new ToolRejectedException($"The payment API refused the charge of {payment.OrderId} with {(int)response.StatusCode}.");
        }

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<PaymentReceipt>(cancellationToken)
            ?? throw new InvalidOperationException("The payment API answered a charge without its receipt.");
    }

    /// <summary>
    /// Lists the charges made with an idempotency key, oldest first.
    /// </summary>
    public async Task<IReadOnlyList<PaymentReceipt>> FindChargesAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        return await httpClient.GetFromJsonAsync<List<PaymentReceipt>>($"charges?idempotencyKey={Uri.EscapeDataString(idempotencyKey)}", cancellationToken) ?? [];
    }

    /// <summary>
    /// Returns one charge, or <c>null</c> when no charge has the id.
    /// </summary>
    public async Task<PaymentReceipt?> FindChargeAsync(string chargeId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"charges/{Uri.EscapeDataString(chargeId)}", cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<PaymentReceipt>(cancellationToken);
    }
}
