using System.Collections.Concurrent;
using AgentLedger.Samples.FakePayments.Dtos.Charges.Responses;

namespace AgentLedger.Samples.FakePayments.Services;

/// <summary>
/// Keeps every charge in memory, for as long as the fake payment API runs.
/// </summary>
/// <remarks>
/// - Every call is a new charge, also with an idempotency key that charged before: like many real
///   payment APIs this one does not deduplicate, so a refund paid twice shows as two charges.
/// - The fake payment API runs in a container of its own, so its charges survive a crash of the
///   refund agent, which is what the crash demo counts.
/// </remarks>
internal sealed class ChargeLedger(TimeProvider timeProvider)
{
    private readonly ConcurrentQueue<ChargeResponse> _charges = new();

    public ChargeResponse Charge(string orderId, decimal amount, string idempotencyKey)
    {
        var charge = new ChargeResponse(
            ChargeId: $"ch_{Guid.CreateVersion7(timeProvider.GetUtcNow()):N}",
            OrderId: orderId,
            Amount: amount,
            IdempotencyKey: idempotencyKey,
            ChargedAt: timeProvider.GetUtcNow());
        _charges.Enqueue(charge);

        return charge;
    }

    public IReadOnlyList<ChargeResponse> Find(string? idempotencyKey)
    {
        return [.. _charges.Where(charge => idempotencyKey is null || string.Equals(charge.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))];
    }

    public ChargeResponse? FindById(string chargeId)
    {
        return _charges.FirstOrDefault(charge => string.Equals(charge.ChargeId, chargeId, StringComparison.Ordinal));
    }
}
