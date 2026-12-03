namespace AgentLedger.Samples.RefundAgent.Options;

/// <summary>
/// The model that reads refund requests.
/// </summary>
public sealed class ModelOptions
{
    public const string SectionName = "Model";

    public const string ScriptedProvider = "Scripted";
    public const string OpenAiProvider = "OpenAi";

    /// <summary>
    /// <c>Scripted</c> for a model that needs no API key, or <c>OpenAi</c> for any endpoint that
    /// speaks the OpenAI API, such as OpenAI itself, Ollama or LM Studio. <c>Scripted</c> by default.
    /// </summary>
    public string Provider { get; init; } = ScriptedProvider;

    /// <summary>
    /// The endpoint of an OpenAI-compatible API, for example <c>http://localhost:11434/v1</c> for Ollama.
    /// </summary>
    public Uri? Endpoint { get; init; }

    /// <summary>
    /// The API key; keep it out of the repository, in user secrets or an environment variable.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// The model to ask, for example <c>gpt-4.1-mini</c> or <c>llama3.2</c>.
    /// </summary>
    public string? Name { get; init; }
}
