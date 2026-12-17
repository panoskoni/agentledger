using System.Collections.Concurrent;
using System.Net;
using AgentLedger.Samples.RefundAgent.Models;

namespace AgentLedger.Samples.RefundAgent.Tests.Fixtures;

/// <summary>
/// Answers the calls of the payment client the way the fake payment API does, inside the test
/// process: it records every charge and finds charges by id or by idempotency key, refuses the
/// charges of <see cref="RefusedOrderId"/>, and fails every call while it is
/// <see cref="Unavailable"/>.
/// </summary>
internal sealed class StubPaymentsHandler : HttpMessageHandler
{
    private const string ChargesPath = "/charges";

    private readonly ConcurrentDictionary<string, PaymentReceipt> _charges = new();

    public IReadOnlyCollection<PaymentReceipt> Charges => [.. _charges.Values];

    /// <summary>
    /// The order whose charges are refused with 400, so its refund fails; none by default.
    /// </summary>
    public string? RefusedOrderId { get; set; }

    /// <summary>
    /// Whether every call is answered with 503. A charge is still recorded before its answer, the
    /// way an API that fails after its write does, so the payment of a refund becomes unknown and a
    /// test can find its charge once the API answers again.
    /// </summary>
    public bool Unavailable { get; set; }

    /// <summary>
    /// Whether an <see cref="Unavailable"/> API fails before it records the charge, so the payment
    /// becomes unknown although no money moved.
    /// </summary>
    public bool LosesCharges { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;

        if (Unavailable && request.Method == HttpMethod.Get)
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        if (request.Method == HttpMethod.Post && path == ChargesPath)
        {
            var payment = await request.Content!.ReadFromJsonAsync<RefundPayment>(cancellationToken);
            if (payment!.OrderId == RefusedOrderId)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            if (Unavailable && LosesCharges)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var idempotencyKey = request.Headers.GetValues("Idempotency-Key").Single();
            var receipt = new PaymentReceipt($"ch_{_charges.Count + 1}", payment.OrderId, payment.Amount, idempotencyKey);
            _charges[receipt.ChargeId] = receipt;

            return Unavailable
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(receipt) };
        }

        if (request.Method == HttpMethod.Get && path == ChargesPath)
        {
            var idempotencyKey = Uri.UnescapeDataString(request.RequestUri!.Query.Split('=', 2)[1]);
            var charges = _charges.Values.Where(charge => charge.IdempotencyKey == idempotencyKey).ToList();

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(charges) };
        }

        if (request.Method == HttpMethod.Get && path.StartsWith(ChargesPath + "/", StringComparison.Ordinal))
        {
            return _charges.TryGetValue(Uri.UnescapeDataString(path[(ChargesPath.Length + 1)..]), out var charge)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(charge) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
