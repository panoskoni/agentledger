using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;

namespace AgentLedger.Core.Diagnostics;

/// <summary>
/// The spans and metrics of runs and steps.
/// </summary>
/// <remarks>
/// - A run gets an <c>invoke_workflow {workflow}</c> span per execution and a tool call an
///   <c>execute_tool {tool}</c> span, as the OpenTelemetry semantic conventions for generative AI
///   name them; every other step gets a <c>step {name}</c> span. A replayed step did no work and
///   gets no span; the run span counts it instead.
/// - A model call gets no inference span of its own: its step span is the parent of the span that
///   the chat client records when the host composes <c>UseOpenTelemetry()</c>, so token counts are
///   recorded once.
/// - Errors are recorded by their type or error code only, never with their message, because a
///   message can hold personal data.
/// </remarks>
internal sealed class RunTelemetry
{
    public const string KindStep = "step";
    public const string KindModel = "model";
    public const string KindTool = "tool";
    public const string KindApproval = "approval";

    public const string OutcomeCompleted = "Completed";
    public const string OutcomeFailed = "Failed";
    public const string OutcomeUnknown = "OutcomeUnknown";
    public const string OutcomeWaiting = "Waiting";
    public const string OutcomeStopped = "Stopped";
    public const string OutcomeError = "Error";

    public const string TriggerCaller = "caller";
    public const string TriggerResumer = "resumer";

    // The attributes of the generative AI conventions.
    private const string OperationNameTag = "gen_ai.operation.name";
    private const string AgentNameTag = "gen_ai.agent.name";
    private const string ToolNameTag = "gen_ai.tool.name";
    private const string ToolTypeTag = "gen_ai.tool.type";
    private const string ErrorTypeTag = "error.type";

    // The attributes of AgentLedger, in a namespace of their own.
    private const string WorkflowNameTag = "agentledger.workflow.name";
    private const string RunIdTag = "agentledger.run.id";
    private const string RunResumedTag = "agentledger.run.resumed";
    private const string RunOutcomeTag = "agentledger.run.outcome";
    private const string StepsReplayedTag = "agentledger.steps.replayed";
    private const string StepNameTag = "agentledger.step.name";
    private const string StepSequenceTag = "agentledger.step.sequence";
    private const string StepKindTag = "agentledger.step.kind";
    private const string StepOutcomeTag = "agentledger.step.outcome";
    private const string ToolSafetyTag = "agentledger.tool.safety";
    private const string ResumeTriggerTag = "agentledger.resume.trigger";
    private const string AttemptTag = "agentledger.attempt";
    private const string RetryDelayTag = "agentledger.retry.delay";

    private static readonly string s_version = typeof(RunTelemetry).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    // A run waits for models and tools and can take minutes, so its buckets reach an hour; a step
    // is usually one call, so its buckets stop at five minutes.
    private static readonly double[] s_runBuckets = [0.1, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300, 600, 1800, 3600];
    private static readonly double[] s_stepBuckets = [0.005, 0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300];

    // Only for a runner built without a host, such as in a test or a console tool; a host passes
    // its IMeterFactory, which owns the meter.
    private static readonly Lazy<Meter> s_standaloneMeter = new(() => new Meter(AgentLedgerDiagnostics.MeterName, s_version));

    private readonly Histogram<double> _runDuration;
    private readonly Histogram<double> _stepDuration;
    private readonly Counter<long> _runResumes;
    private readonly Counter<long> _leasesLost;
    private readonly Counter<long> _unknownOutcomes;

    /// <param name="meterFactory">The meter factory of the host; <c>null</c> for a meter of the process.</param>
    public RunTelemetry(IMeterFactory? meterFactory)
    {
        var meter = meterFactory?.Create(new MeterOptions(AgentLedgerDiagnostics.MeterName) { Version = s_version }) ?? s_standaloneMeter.Value;

        _runDuration = meter.CreateHistogram(
            "agentledger.run.duration",
            unit: "s",
            description: "How long one execution of a run took, from its start or resume until it completed, failed, waits or stopped.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = s_runBuckets });
        _stepDuration = meter.CreateHistogram(
            "agentledger.step.duration",
            unit: "s",
            description: "How long a step that was executed took, retries included; a replayed step is not measured.",
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = s_stepBuckets });
        _runResumes = meter.CreateCounter<long>("agentledger.run.resumes", unit: "{resume}", description: "The executions of runs that an earlier execution had started: after a crash, a decision, a settlement or for an expiry; the first execution of an enqueued run is not one.");
        _leasesLost = meter.CreateCounter<long>("agentledger.lease.lost", unit: "{lease}", description: "The leases a runner lost while it executed a run.");
        _unknownOutcomes = meter.CreateCounter<long>("agentledger.tool.outcome_unknown", unit: "{call}", description: "The tool calls whose outcome stayed unknown, each waiting for a person to settle it.");
    }

    /// <summary>
    /// The source of the spans; it starts no span while nobody listens.
    /// </summary>
    public static ActivitySource Source { get; } = new(AgentLedgerDiagnostics.ActivitySourceName, s_version);

    /// <summary>
    /// The W3C trace context of the current span, to store on a new run; <c>null</c> without a span
    /// or for a span with another ID format.
    /// </summary>
    public static string? CurrentTraceParent()
    {
        return Activity.Current is { IdFormat: ActivityIdFormat.W3C } current ? current.Id : null;
    }

    /// <summary>
    /// Adds an event for a failed attempt that is tried again to the span of the current step.
    /// </summary>
    /// <remarks>
    /// Every retry runs inside the span of its step, so the current span of this source is that
    /// step. When nobody records the spans of AgentLedger, the current span belongs to the host,
    /// such as the span of a request, and gets no event.
    /// </remarks>
    public static void AddRetryEvent(int attempt, Exception? exception, TimeSpan delay)
    {
        if (Activity.Current is not { IsAllDataRequested: true } current || current.Source != Source)
        {
            return;
        }

        current.AddEvent(new ActivityEvent(
            "agentledger.retry",
            tags: new ActivityTagsCollection
            {
                [AttemptTag] = attempt,
                [ErrorTypeTag] = exception?.GetType().FullName,
                [RetryDelayTag] = delay.TotalSeconds
            }));
    }

    /// <summary>
    /// Starts the span of one execution of a run, as a child of the current span, with a link to
    /// the trace that created the run when that is another one.
    /// </summary>
    public static Activity? StartRun(WorkflowRun run, bool resumed)
    {
        ActivityLink[]? links = null;
        if (run.TraceParent is { } traceParent
            && ActivityContext.TryParse(traceParent, traceState: null, out var created)
            && created.TraceId != Activity.Current?.TraceId)
        {
            links = [new ActivityLink(created)];
        }

        var activity = Source.StartActivity(ActivityKind.Internal, parentContext: default, links: links, name: $"invoke_workflow {run.WorkflowName}");
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(OperationNameTag, "invoke_workflow");
            activity.SetTag(AgentNameTag, run.WorkflowName);
            activity.SetTag(RunIdTag, run.RunId.ToString());
            activity.SetTag(RunResumedTag, resumed);
        }

        return activity;
    }

    /// <summary>
    /// Records how many steps an execution replayed from the journal instead of executing them.
    /// </summary>
    public static void SetReplayedSteps(Activity? activity, int replayedSteps)
    {
        activity?.SetTag(StepsReplayedTag, replayedSteps);
    }

    /// <summary>
    /// Records how an execution of a run ended, on its span and in the metrics.
    /// </summary>
    public void EndRun(Activity? activity, string workflowName, WorkflowRun run, TimeSpan elapsed)
    {
        var outcome = run.Status.ToString();
        if (activity is not null)
        {
            activity.SetTag(RunOutcomeTag, outcome);
            if (run.Status is RunStatus.Failed)
            {
                activity.SetTag(ErrorTypeTag, run.Error?.Type);
                activity.SetStatus(ActivityStatusCode.Error);
            }
        }

        _runDuration.Record(elapsed.TotalSeconds, Tag(WorkflowNameTag, workflowName), Tag(RunOutcomeTag, outcome));
    }

    /// <summary>
    /// Records an execution that ended with an exception: a host that stopped, a lost lease or a
    /// failure of AgentLedger itself.
    /// </summary>
    public void EndRun(Activity? activity, string workflowName, Exception exception, TimeSpan elapsed)
    {
        var outcome = exception is OperationCanceledException ? OutcomeStopped : OutcomeError;
        if (activity is not null)
        {
            activity.SetTag(RunOutcomeTag, outcome);
            if (outcome is OutcomeError)
            {
                activity.SetTag(ErrorTypeTag, ErrorTypeOf(exception));
                activity.SetStatus(ActivityStatusCode.Error);
            }
        }

        _runDuration.Record(elapsed.TotalSeconds, Tag(WorkflowNameTag, workflowName), Tag(RunOutcomeTag, outcome));
    }

    /// <summary>
    /// Takes back the span of an execution that did not take place, because the run existed already
    /// when it was to be created. Without the recorded flag no exporter keeps it.
    /// </summary>
    public static void DiscardRun(Activity? activity)
    {
        if (activity is not null)
        {
            activity.IsAllDataRequested = false;
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }
    }

    public void CountResume(string workflowName, string trigger)
    {
        _runResumes.Add(1, Tag(WorkflowNameTag, workflowName), Tag(ResumeTriggerTag, trigger));
    }

    public void CountLeaseLost()
    {
        _leasesLost.Add(1);
    }

    public void CountUnknownOutcome(string workflowName, string toolName)
    {
        _unknownOutcomes.Add(1, Tag(WorkflowNameTag, workflowName), Tag(ToolNameTag, toolName));
    }

    /// <summary>
    /// Starts the span of a step that is executed; <paramref name="tool"/> names the tool of a tool
    /// call and is <c>null</c> for any other step.
    /// </summary>
    public static Activity? StartStep(string stepName, int sequence, string kind, (string Name, ToolSafety Safety)? tool = null)
    {
        var activity = Source.StartActivity(tool is { } called ? $"execute_tool {called.Name}" : $"step {stepName}", ActivityKind.Internal);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag(StepNameTag, stepName);
            activity.SetTag(StepSequenceTag, sequence);
            activity.SetTag(StepKindTag, kind);
            if (tool is { } toolCall)
            {
                activity.SetTag(OperationNameTag, "execute_tool");
                activity.SetTag(ToolNameTag, toolCall.Name);
                activity.SetTag(ToolTypeTag, "function");
                activity.SetTag(ToolSafetyTag, toolCall.Safety.ToString());
            }
        }

        return activity;
    }

    /// <summary>
    /// Records how a step that was executed ended, on its span and in the metrics, with the
    /// <paramref name="exception"/> of a step that did not complete.
    /// </summary>
    public void EndStep(Activity? activity, string workflowName, string kind, string outcome, TimeSpan elapsed, Exception? exception = null)
    {
        if (activity is not null)
        {
            activity.SetTag(StepOutcomeTag, outcome);
            if (outcome is OutcomeFailed or OutcomeUnknown or OutcomeError)
            {
                activity.SetTag(ErrorTypeTag, exception is null ? outcome : ErrorTypeOf(exception));
                activity.SetStatus(ActivityStatusCode.Error);
            }
        }

        _stepDuration.Record(elapsed.TotalSeconds, Tag(WorkflowNameTag, workflowName), Tag(StepKindTag, kind), Tag(StepOutcomeTag, outcome));
    }

    // A failed step and an unknown outcome are named by the error they recorded, the code of an
    // AgentLedger failure says more than its type, and any other failure is named by its type, the
    // attribute the conventions use for errors.
    private static string ErrorTypeOf(Exception exception)
    {
        return exception switch
        {
            StepFailedException stepFailure => stepFailure.Error.Type,
            ToolOutcomeUnknownException outcomeUnknown => outcomeUnknown.Error.Type,
            AgentLedgerException agentLedgerException => agentLedgerException.ErrorCode,
            _ => exception.GetType().FullName ?? exception.GetType().Name
        };
    }

    private static KeyValuePair<string, object?> Tag(string name, object? value)
    {
        return new KeyValuePair<string, object?>(name, value);
    }
}
