using Microsoft.Extensions.AI;

namespace AgentLedger.CommonTests.Fakes;

/// <summary>
/// A chat client that answers from a script and counts the requests, so a test can prove that a
/// resumed run does not ask the model again.
/// </summary>
public sealed class FakeChatClient : IChatClient
{
    private readonly Lock _lock = new();
    private readonly Queue<Func<ChatResponse>> _answers = [];
    private int _requests;

    public int Requests => Volatile.Read(ref _requests);

    /// <summary>
    /// Adds an answer with one assistant message.
    /// </summary>
    public FakeChatClient Answer(string text)
    {
        return Answer(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { ModelId = "fake-model" });
    }

    /// <summary>
    /// Adds an answer with the given response.
    /// </summary>
    public FakeChatClient Answer(ChatResponse response)
    {
        lock (_lock)
        {
            _answers.Enqueue(() => response);
        }

        return this;
    }

    /// <summary>
    /// Adds an answer that fails, the way a provider fails with a rate limit or a 5xx.
    /// </summary>
    public FakeChatClient Fail(Exception exception)
    {
        lock (_lock)
        {
            _answers.Enqueue(() => throw exception);
        }

        return this;
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _requests);

        Func<ChatResponse> answer;
        lock (_lock)
        {
            answer = _answers.Count > 0
                ? _answers.Dequeue()
                : throw new InvalidOperationException("The fake chat client has no answer left.");
        }

        return Task.FromResult(answer());
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException("Model calls are journaled as whole responses, so the fake does not stream.");
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }
}
