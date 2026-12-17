using System.Text.Json;
using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.CommonTests.Fakes;
using AgentLedger.CommonTests.Workflows;
using AgentLedger.Core.IntegrationTests.Fixtures;
using AgentLedger.Core.Options;
using AgentLedger.Core.Services;
using AgentLedger.EntityFrameworkCore.Extensions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AgentLedger.Core.IntegrationTests.Services;

// The runner on the PostgreSQL store, with a fake clock, so deadlines pass without waiting.
public sealed class WorkflowRunnerTests(PostgreSqlFixture fixture) : IAsyncDisposable
{
    private static readonly DateTimeOffset s_startTime = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _timeProvider = new(s_startTime);
    private readonly StepCounter _counter = new();
    private readonly DictionaryWorkflowCatalog _catalog = new();
    private ServiceProvider? _provider;

    // Every call passes the test's token, so a cancelled test run stops quickly.
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    #region ResumeAsync

    // The case of issue #4 on the real store: an approval without a decision before its deadline
    // ends the run with a clear status, and the refund is never paid.
    [Fact]
    public async Task ResumeAsync_GivenAnApprovalPastItsDeadline_ShouldEndTheRunAsExpired()
    {
        // Arrange
        var (journal, sut) = await CreateRunnerAsync();
        var workflow = new RefundApprovalWorkflow(_counter);
        _catalog.Add(workflow);
        var runId = await sut.StartAsync(workflow, 25m, TestToken);
        _timeProvider.Advance(RefundApprovalWorkflow.ExpiresAfter);

        // Act
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Expired);
        (await journal.GetRunAsync(runId, TestToken)).ShouldNotBeNull().Status.ShouldBe(RunStatus.Expired);
        (await journal.GetStepsAsync(runId, TestToken)).Last().Status.ShouldBe(StepStatus.Expired);
        _counter.CountOf(1).ShouldBe(0);
    }

    // Two hosts with different clocks must still agree on who holds a run. A host whose clock runs
    // ahead would otherwise see an expired lease and execute the run next to its owner.
    [Fact]
    public async Task ResumeAsync_OnAHostWhoseClockIsAhead_ShouldNotTakeALiveLease()
    {
        // Arrange
        var (journal, sut) = await CreateRunnerAsync();
        var stepEntered = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executions = 0;
        var workflow = new DelegateWorkflow<int, int>("long-step", (context, _, token) => context.StepAsync("wait-for-the-model", _ =>
        {
            Interlocked.Increment(ref executions);
            stepEntered.TrySetResult(context.RunId);
            return release.Task;
        }, token));
        _catalog.Add(workflow);
        var start = sut.StartAsync(workflow, 1, TestToken);
        var runId = await stepEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);
        var hostAhead = new WorkflowRunner(journal, _catalog, new FakeTimeProvider(s_startTime.AddMinutes(1)), options: new WorkflowRunnerOptions { Owner = "host-ahead" });

        // Act
        var exception = await Should.ThrowAsync<AgentLedgerException>(() => hostAhead.ResumeAsync(runId, TestToken).WaitAsync(TimeSpan.FromSeconds(10), TestToken));
        release.SetResult(1);
        await start;

        // Assert
        exception.ErrorCode.ShouldBe(ErrorCodes.RunAlreadyActive);
        executions.ShouldBe(1);
    }

    // A model response with a tool request must come back from the text column exactly, or the
    // polymorphic content of the response could not be read on resume.
    [Fact]
    public async Task ResumeAsync_GivenAModelResponseWithAToolRequest_ShouldReadItBackFromTheDatabase()
    {
        // Arrange
        var (_, sut) = await CreateRunnerAsync();
        using var crashPlan = new CrashPlan(crashBeforeStep: 0);
        var runId = Guid.Empty;
        var chatClient = new FakeChatClient().Answer(new ChatResponse(new ChatMessage(ChatRole.Assistant,
        [
            new TextContent("The order qualifies for a refund."),
            new FunctionCallContent("call-1", "refund", new Dictionary<string, object?> { ["orderId"] = "order-1", ["amount"] = 25 })
        ])));
        var workflow = new DelegateWorkflow<string, string>("reading-request", async (context, input, token) =>
        {
            runId = context.RunId;
            var response = await context.CallModelAsync("read-request", chatClient, [new ChatMessage(ChatRole.User, input)], cancellationToken: token);
            await context.StepAsync("after-the-model", stepToken =>
            {
                crashPlan.CrashIfDue(0, stepToken);
                return Task.FromResult(true);
            }, token);

            var toolRequest = response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Single();
            return $"{response.Text}|{toolRequest.Name}|{toolRequest.Arguments?["orderId"]}|{toolRequest.Arguments?["amount"]}";
        });
        _catalog.Add(workflow);
        await Should.ThrowAsync<OperationCanceledException>(() => sut.StartAsync(workflow, "Please refund order-1.", crashPlan.HostStopping));

        // Act
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("The order qualifies for a refund.|refund|order-1|25"));
        chatClient.Requests.ShouldBe(1);
    }

    #endregion

    #region DecideAsync

    // A decision stored in PostgreSQL must come back as the same case, so the resumed run pays the
    // refund it was allowed to pay.
    [Fact]
    public async Task DecideAsync_GivenAnApproval_ShouldLetTheRunFinishFromTheDatabase()
    {
        // Arrange
        var (journal, sut) = await CreateRunnerAsync();
        var workflow = new RefundApprovalWorkflow(_counter);
        _catalog.Add(workflow);
        var runId = await sut.StartAsync(workflow, 25m, TestToken);

        // Act
        await sut.DecideAsync(runId, RefundApprovalWorkflow.ApprovalName, new ApprovalDecision.Approved { DecidedBy = "alice@example.com" }, TestToken);
        var run = await sut.ResumeAsync(runId, TestToken);

        // Assert
        run.Status.ShouldBe(RunStatus.Completed);
        run.OutputJson.ShouldBe(JsonSerializer.Serialize("refunded, approved by alice@example.com"));
        _counter.CountOf(1).ShouldBe(1);
        var approval = (await journal.GetStepsAsync(runId, TestToken)).Single(step => step.Name == RefundApprovalWorkflow.ApprovalName);
        approval.Request.ShouldBe("Refund 25 EUR for order-1.");
    }

    #endregion

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private async Task<(IJournalStore Journal, WorkflowRunner Runner)> CreateRunnerAsync()
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        _provider = new ServiceCollection().AddAgentLedgerPostgreSql(connectionString).BuildServiceProvider();
        await _provider.MigrateAgentLedgerDatabaseAsync(TestToken);
        var journal = _provider.GetRequiredService<IJournalStore>();

        return (journal, new WorkflowRunner(journal, _catalog, _timeProvider, options: new WorkflowRunnerOptions { Owner = "this-host" }));
    }
}
