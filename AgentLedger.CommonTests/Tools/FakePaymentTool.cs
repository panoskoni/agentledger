using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;

namespace AgentLedger.CommonTests.Tools;

/// <summary>
/// A payment API in miniature that does not deduplicate: every call that gets through charges the
/// card again, so a test can prove that a payment happened exactly once.
/// </summary>
/// <remarks>
/// - <see cref="Failure"/> chooses how the call fails, and <see cref="StopHostAfterCharging"/> stops
///   the host right after a charge, the way a deployment stops a run in the middle of a call.
/// - The check looks a charge up by its idempotency key, as a real payment API does.
/// </remarks>
public sealed class FakePaymentTool(ToolPolicy policy) : ICheckableTool<PaymentRequest, PaymentReceipt>
{
    public const string ToolName = "charge-card";

    private readonly Lock _lock = new();
    private readonly List<PaymentReceipt> _charges = [];
    private readonly List<ToolCall> _calls = [];
    private readonly List<ToolCall> _checks = [];
    private readonly TaskCompletionSource _called = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Name => ToolName;

    public ToolPolicy Policy { get; } = policy;

    public PaymentFailure Failure { get; set; }

    /// <summary>
    /// Cancelled right after a charge, before the call fails or answers.
    /// </summary>
    public CancellationTokenSource? StopHostAfterCharging { get; set; }

    /// <summary>
    /// The check answers <see cref="ToolCheck{TOutput}.Unknown"/> instead of looking the charge up.
    /// </summary>
    public bool CheckCannotTell { get; set; }

    /// <summary>
    /// Every attempt of the check fails, as when the payment API is unreachable.
    /// </summary>
    public bool CheckFails { get; set; }

    /// <summary>
    /// The check answers <c>null</c>, as a tool with a bug in its check would.
    /// </summary>
    public bool CheckAnswersNull { get; set; }

    /// <summary>
    /// A call that hangs ignores its cancellation token, so only a timeout from outside ends it.
    /// </summary>
    public bool IgnoresToken { get; set; }

    /// <summary>
    /// Completes when the first call arrives, so a test can move the clock while the call hangs.
    /// </summary>
    public Task Called => _called.Task;

    public IReadOnlyList<PaymentReceipt> Charges
    {
        get
        {
            lock (_lock)
            {
                return [.. _charges];
            }
        }
    }

    public IReadOnlyList<ToolCall> Calls
    {
        get
        {
            lock (_lock)
            {
                return [.. _calls];
            }
        }
    }

    public IReadOnlyList<ToolCall> Checks
    {
        get
        {
            lock (_lock)
            {
                return [.. _checks];
            }
        }
    }

    public async Task<PaymentReceipt> InvokeAsync(PaymentRequest input, ToolCall call, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _calls.Add(call);
        }

        _called.TrySetResult();

        switch (Failure)
        {
            case PaymentFailure.Reject:
                throw new ToolRejectedException("The card was declined.");
            case PaymentFailure.TimeOutBeforeCharging:
                throw new TimeoutException("The payment API did not answer in time.");
            case PaymentFailure.Hang:
                await HangAsync(cancellationToken);
                break;
        }

        PaymentReceipt receipt;
        lock (_lock)
        {
            receipt = new PaymentReceipt($"payment-{_charges.Count + 1}", input.OrderId, input.Amount, call.IdempotencyKey);
            _charges.Add(receipt);
        }

        StopHostAfterCharging?.Cancel();

        if (Failure is PaymentFailure.HangAfterCharging)
        {
            await HangAsync(cancellationToken);
        }

        return Failure is PaymentFailure.TimeOutAfterCharging
            ? throw new TimeoutException("The payment API did not answer in time.")
            : receipt;
    }

    public Task<ToolCheck<PaymentReceipt>> CheckAsync(PaymentRequest input, ToolCall call, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _checks.Add(call);
        }

        if (CheckFails)
        {
            throw new IOException("The payment API is unreachable.");
        }

        if (CheckAnswersNull)
        {
            return Task.FromResult<ToolCheck<PaymentReceipt>>(null!);
        }

        if (CheckCannotTell)
        {
            return Task.FromResult<ToolCheck<PaymentReceipt>>(new ToolCheck<PaymentReceipt>.Unknown());
        }

        var receipt = Charges.FirstOrDefault(charge => charge.IdempotencyKey == call.IdempotencyKey);

        return Task.FromResult<ToolCheck<PaymentReceipt>>(receipt is null
            ? new ToolCheck<PaymentReceipt>.NotDone()
            : new ToolCheck<PaymentReceipt>.Done(receipt));
    }

    private Task HangAsync(CancellationToken cancellationToken)
    {
        return Task.Delay(Timeout.InfiniteTimeSpan, IgnoresToken ? CancellationToken.None : cancellationToken);
    }
}
