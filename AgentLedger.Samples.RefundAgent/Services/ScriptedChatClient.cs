using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLedger.Samples.RefundAgent.Models;
using Microsoft.Extensions.AI;

namespace AgentLedger.Samples.RefundAgent.Services;

/// <summary>
/// Reads refund requests like a model would, without one: it finds the order and the amount with
/// patterns, so the sample runs without an API key.
/// </summary>
/// <remarks>
/// - It answers with the same JSON a model gives for the response format of the refund workflow,
///   so the workflow cannot tell it from a real model.
/// - Set <c>Model:Provider</c> to <c>OpenAi</c> to read the requests with a real model instead.
/// </remarks>
public sealed partial class ScriptedChatClient : IChatClient
{
    public const string ModelId = "scripted";

    private static readonly ChatClientMetadata s_metadata = new(providerName: "scripted", defaultModelId: ModelId);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var text = messages.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;
        var orderId = OrderPattern().Match(text) is { Success: true } order ? order.Value.ToLowerInvariant() : "unknown";
        // An amount that does not read as one, such as an endless row of digits, is 0, which the
        // workflow refuses as not fitting the order.
        var amount = AmountPattern().Match(text) is { Success: true } match
            && decimal.TryParse(match.Groups["amount"].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;
        var details = new RefundDetails(orderId, amount, Reason: text.Trim());

        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(details, JsonSerializerOptions.Web)))
        {
            ModelId = ModelId,
            FinishReason = ChatFinishReason.Stop
        };

        return Task.FromResult(response);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException("The scripted model answers only whole responses.");
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        return serviceKey is not null ? null
            : serviceType == typeof(ChatClientMetadata) ? s_metadata
            : serviceType.IsInstanceOfType(this) ? this
            : null;
    }

    public void Dispose()
    {
    }

    [GeneratedRegex(@"\border-\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrderPattern();

    // No digit, dot or comma right before the amount, so a number with a thousands separator, such
    // as 1,234.50, is not read as 234.50; it reads as no amount, which the workflow refuses.
    [GeneratedRegex(@"(?<![\d.,])(?<amount>\d+(?:[.,]\d{1,2})?)\s*(?:EUR|euros?|€)", RegexOptions.IgnoreCase)]
    private static partial Regex AmountPattern();
}
