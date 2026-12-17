using AgentLedger.Common.Abstractions;
using AgentLedger.Common.Constants;
using AgentLedger.Common.Exceptions;
using AgentLedger.Common.Models;
using AgentLedger.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace AgentLedger.EntityFrameworkCore.Stores;

/// <summary>
/// Keeps the journal in PostgreSQL, so a run survives its host and any host that shares the
/// database can resume it.
/// </summary>
/// <remarks>
/// - Every operation opens its own short context from the pooled factory, so the store is a
///   singleton that holds no connection between calls.
/// - A write locks the row of its run first (<c>FOR UPDATE</c>), so the checks of the fencing token
///   and of the position and the write are one atomic operation per run.
/// - A new run is one <c>INSERT ... ON CONFLICT DO NOTHING</c>, so an id that exists already is an
///   answer instead of an error, also when two hosts create the run at the same moment.
/// - A claim is one <c>UPDATE ... RETURNING</c>, and the claim of a resumer skips the rows another
///   transaction is claiming (<c>FOR UPDATE SKIP LOCKED</c>), so two hosts never get the same run.
/// - The clock of the database judges the leases, so the clocks of the hosts do not matter for them.
///   It is read with <c>clock_timestamp()</c>: <c>now()</c> is the time at which the transaction
///   began, which can lie before a wait for a lock.
/// </remarks>
public sealed class PostgreSqlJournalStore(IDbContextFactory<AgentLedgerDbContext> contextFactory) : IJournalStore
{
    public async Task<RunCreation> CreateRunAsync(WorkflowRun run, LeaseRequest? lease = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        ValidateRequest(lease);

        // Raw SQL, because EF Core has no insert that skips an existing row: it would fail on the
        // primary key and log two errors for a normal outcome. A column added to the table has to be
        // added here too. The times are in UTC, because raw SQL parameters skip the conversion of
        // the model.
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var created = await context.Database
            .SqlQuery<GrantedLease>($"""
                INSERT INTO agentledger.runs (
                    run_id, workflow_name, input_json, status, output_json, error_type, error_message,
                    created_at, updated_at, wait_until, trace_parent, lease_owner, lease_expires_at, fencing_token)
                VALUES (
                    {run.RunId}, {run.WorkflowName}, {run.InputJson}, {(short)run.Status}, {run.OutputJson}, {run.Error?.Type}, {run.Error?.Message},
                    {run.CreatedAt.ToUniversalTime()}, {run.UpdatedAt.ToUniversalTime()}, {run.WaitUntil?.ToUniversalTime()}, {run.TraceParent},
                    {lease?.Owner}, clock_timestamp() + {lease?.Duration}::interval, {(lease is null ? 0L : 1L)})
                ON CONFLICT (run_id) DO NOTHING
                RETURNING run_id AS "RunId", fencing_token AS "FencingToken", lease_expires_at AS "ExpiresAt"
                """)
            .ToListAsync(cancellationToken);

        return created.Count == 0
            ? new RunCreation.AlreadyExists()
            : new RunCreation.Created(lease is null ? null : ToLease(created[0], lease.Owner));
    }

    public async Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await context.Runs.AsNoTracking().SingleOrDefaultAsync(run => run.RunId == runId, cancellationToken);

        return entity is null ? null : ToRun(entity);
    }

    public async Task UpdateRunAsync(WorkflowRun run, long fencingToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var updated = await context.Runs
            .Where(entity => entity.RunId == run.RunId && entity.FencingToken == fencingToken)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(entity => entity.Status, run.Status)
                    .SetProperty(entity => entity.OutputJson, run.OutputJson)
                    .SetProperty(entity => entity.ErrorType, run.Error == null ? null : run.Error.Type)
                    .SetProperty(entity => entity.ErrorMessage, run.Error == null ? null : run.Error.Message)
                    .SetProperty(entity => entity.UpdatedAt, run.UpdatedAt)
                    .SetProperty(entity => entity.WaitUntil, run.WaitUntil),
                cancellationToken);

        if (updated == 0)
        {
            var exists = await context.Runs.AnyAsync(entity => entity.RunId == run.RunId, cancellationToken);
            throw exists ? LeaseLost(run.RunId, fencingToken) : RunNotFound(run.RunId);
        }
    }

    public async Task<IReadOnlyList<StepRecord>> GetStepsAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await context.Steps
            .AsNoTracking()
            .Where(step => step.RunId == runId)
            .OrderBy(step => step.Sequence)
            .ToListAsync(cancellationToken);

        return [.. entities.Select(ToStep)];
    }

    public async Task AppendStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockRunAsync(context, step.RunId, fencingToken, cancellationToken);

        var count = await context.Steps.CountAsync(entity => entity.RunId == step.RunId, cancellationToken);
        if (step.Sequence < count)
        {
            var taken = await context.Steps.AsNoTracking().SingleAsync(entity => entity.RunId == step.RunId && entity.Sequence == step.Sequence, cancellationToken);
            throw new AgentLedgerException(
                ErrorCodes.StepPositionTaken,
                $"Run {step.RunId} already has step '{taken.Name}' at position {step.Sequence}; another writer recorded it first.");
        }

        if (step.Sequence > count)
        {
            throw new AgentLedgerException(
                ErrorCodes.StepOutOfOrder,
                $"Run {step.RunId} has {count} steps, so the next step goes to position {count}, not {step.Sequence}.");
        }

        context.Steps.Add(ToEntity(step));
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task CompleteStepAsync(StepRecord step, long fencingToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockRunAsync(context, step.RunId, fencingToken, cancellationToken);

        var open = await context.Steps.SingleOrDefaultAsync(entity => entity.RunId == step.RunId && entity.Sequence == step.Sequence, cancellationToken);
        if (open is null
            || open.Status is not (StepStatus.Started or StepStatus.Waiting or StepStatus.OutcomeUnknown)
            || !string.Equals(open.Name, step.Name, StringComparison.Ordinal))
        {
            throw new AgentLedgerException(
                ErrorCodes.StepNotStarted,
                $"Run {step.RunId} has no started, waiting or unknown step '{step.Name}' at position {step.Sequence}; another writer recorded its outcome first.");
        }

        open.Status = step.Status;
        open.ResultJson = step.ResultJson;
        open.ErrorType = step.Error?.Type;
        open.ErrorMessage = step.Error?.Message;
        open.CompletedAt = step.CompletedAt;
        open.WaitUntil = step.WaitUntil;
        open.Request = step.Request;
        open.OutputType = step.OutputType;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<RunLease?> TryClaimRunAsync(Guid runId, LeaseRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        // A claim that waits for a lock on the row can only get a shorter lease from it, never a longer
        // one, and a lease that expired before the wait is renewed by nobody during it.
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var claimed = await context.Database
            .SqlQuery<GrantedLease>($"""
                UPDATE agentledger.runs
                SET lease_owner = {request.Owner}, lease_expires_at = clock_timestamp() + {request.Duration}::interval, fencing_token = fencing_token + 1
                WHERE run_id = {runId} AND (lease_owner IS NULL OR lease_expires_at <= clock_timestamp())
                RETURNING run_id AS "RunId", fencing_token AS "FencingToken", lease_expires_at AS "ExpiresAt"
                """)
            .ToListAsync(cancellationToken);

        return claimed.Count == 0 ? null : ToLease(claimed[0], request.Owner);
    }

    public async Task<IReadOnlyList<RunLease>> ClaimRunsAsync(LeaseRequest request, DateTimeOffset now, int maxCount, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        // In UTC, because raw SQL parameters skip the conversion of the model.
        var utcNow = now.ToUniversalTime();
        var running = (short)RunStatus.Running;
        var waiting = (short)RunStatus.Waiting;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // FOR UPDATE locks the candidates, and SKIP LOCKED leaves the rows another resumer is claiming
        // in the same moment to that resumer, so two hosts never claim one run, and neither waits
        // for the other. The claim sets updated_at, so a run that fails on every resume goes to the
        // back of the queue instead of taking every claim.
        var claimed = await context.Database
            .SqlQuery<GrantedLease>($"""
                WITH candidates AS (
                    SELECT run_id
                    FROM agentledger.runs
                    WHERE (status = {running} OR (status = {waiting} AND wait_until <= {utcNow}))
                      AND (lease_owner IS NULL OR lease_expires_at <= clock_timestamp())
                    ORDER BY updated_at
                    LIMIT {maxCount}
                    FOR UPDATE SKIP LOCKED)
                UPDATE agentledger.runs AS runs
                SET lease_owner = {request.Owner}, lease_expires_at = clock_timestamp() + {request.Duration}::interval, fencing_token = runs.fencing_token + 1, updated_at = {utcNow}
                FROM candidates
                WHERE runs.run_id = candidates.run_id
                RETURNING runs.run_id AS "RunId", runs.fencing_token AS "FencingToken", runs.lease_expires_at AS "ExpiresAt"
                """)
            .ToListAsync(cancellationToken);

        return [.. claimed.Select(run => ToLease(run, request.Owner))];
    }

    public async Task<RunLease?> RenewLeaseAsync(RunLease lease, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The row is locked first and the clock read after it. A write to the journal of the run
        // holds the same lock, so a plain UPDATE would compare the expiry with the time before its
        // wait and bring a lease back to life that expired during it.
        var renewed = await context.Database
            .SqlQuery<GrantedLease>($"""
                WITH held AS MATERIALIZED (
                    SELECT run_id, lease_expires_at
                    FROM agentledger.runs
                    WHERE run_id = {lease.RunId} AND fencing_token = {lease.FencingToken} AND lease_owner = {lease.Owner}
                    FOR UPDATE)
                UPDATE agentledger.runs AS runs
                SET lease_expires_at = clock_timestamp() + {duration}::interval
                FROM held
                WHERE runs.run_id = held.run_id AND held.lease_expires_at > clock_timestamp()
                RETURNING runs.run_id AS "RunId", runs.fencing_token AS "FencingToken", runs.lease_expires_at AS "ExpiresAt"
                """)
            .ToListAsync(cancellationToken);

        return renewed.Count == 0 ? null : ToLease(renewed[0], lease.Owner);
    }

    public async Task ReleaseLeaseAsync(RunLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await context.Runs
            .Where(run => run.RunId == lease.RunId && run.FencingToken == lease.FencingToken && run.LeaseOwner == lease.Owner)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(run => run.LeaseOwner, (string?)null)
                    .SetProperty(run => run.LeaseExpiresAt, (DateTimeOffset?)null),
                cancellationToken);
    }

    // Locks the row of the run until the transaction ends, and checks the fencing token under the
    // lock, so no other writer can change the run between the checks and the write.
    private static async Task LockRunAsync(AgentLedgerDbContext context, Guid runId, long fencingToken, CancellationToken cancellationToken)
    {
        var tokens = await context.Database
            .SqlQuery<long>($"""SELECT fencing_token AS "Value" FROM agentledger.runs WHERE run_id = {runId} FOR UPDATE""")
            .ToListAsync(cancellationToken);

        if (tokens.Count == 0)
        {
            throw RunNotFound(runId);
        }

        if (tokens[0] != fencingToken)
        {
            throw LeaseLost(runId, fencingToken);
        }
    }

    private static AgentLedgerException RunNotFound(Guid runId)
    {
        return new AgentLedgerException(ErrorCodes.RunNotFound, $"No run exists with the id {runId}.");
    }

    private static AgentLedgerException LeaseLost(Guid runId, long fencingToken)
    {
        return new AgentLedgerException(
            ErrorCodes.LeaseLost,
            $"Run {runId} is no longer held under fencing token {fencingToken}; another host took over its lease.");
    }

    private static void ValidateRequest(LeaseRequest? request)
    {
        if (request is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Owner);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.Duration, TimeSpan.Zero);
        }
    }

    private static RunLease ToLease(GrantedLease granted, string owner)
    {
        return new RunLease { RunId = granted.RunId, Owner = owner, FencingToken = granted.FencingToken, ExpiresAt = granted.ExpiresAt!.Value };
    }

    private static WorkflowRun ToRun(RunEntity entity)
    {
        return new WorkflowRun
        {
            RunId = entity.RunId,
            WorkflowName = entity.WorkflowName,
            InputJson = entity.InputJson,
            Status = entity.Status,
            OutputJson = entity.OutputJson,
            Error = ToError(entity.ErrorType, entity.ErrorMessage),
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            WaitUntil = entity.WaitUntil,
            TraceParent = entity.TraceParent
        };
    }

    private static StepEntity ToEntity(StepRecord step)
    {
        return new StepEntity
        {
            RunId = step.RunId,
            Sequence = step.Sequence,
            Name = step.Name,
            Status = step.Status,
            ResultJson = step.ResultJson,
            ErrorType = step.Error?.Type,
            ErrorMessage = step.Error?.Message,
            StartedAt = step.StartedAt,
            CompletedAt = step.CompletedAt,
            WaitUntil = step.WaitUntil,
            Request = step.Request,
            OutputType = step.OutputType
        };
    }

    private static StepRecord ToStep(StepEntity entity)
    {
        return new StepRecord
        {
            RunId = entity.RunId,
            Sequence = entity.Sequence,
            Name = entity.Name,
            Status = entity.Status,
            ResultJson = entity.ResultJson,
            Error = ToError(entity.ErrorType, entity.ErrorMessage),
            StartedAt = entity.StartedAt,
            CompletedAt = entity.CompletedAt,
            WaitUntil = entity.WaitUntil,
            Request = entity.Request,
            OutputType = entity.OutputType
        };
    }

    private static RecordedError? ToError(string? type, string? message)
    {
        return type is null ? null : new RecordedError(type, message ?? string.Empty);
    }

    // The columns that a new run, a claim and a renewal give back. Only a run that was created without
    // a lease has no expiry.
    private sealed record GrantedLease(Guid RunId, long FencingToken, DateTimeOffset? ExpiresAt);
}
