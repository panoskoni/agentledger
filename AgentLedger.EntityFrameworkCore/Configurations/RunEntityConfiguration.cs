using AgentLedger.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentLedger.EntityFrameworkCore.Configurations;

internal sealed class RunEntityConfiguration : IEntityTypeConfiguration<RunEntity>
{
    public void Configure(EntityTypeBuilder<RunEntity> builder)
    {
        builder.ToTable("runs");
        builder.HasKey(run => run.RunId).HasName("pk_runs");

        builder.Property(run => run.RunId).HasColumnName("run_id");
        builder.Property(run => run.WorkflowName).HasColumnName("workflow_name").IsRequired();

        // JSON is stored as text, not jsonb: jsonb reorders the keys of an object, and
        // System.Text.Json expects the type marker of a polymorphic value, such as the content of a
        // model response, as the first key.
        builder.Property(run => run.InputJson).HasColumnName("input_json").HasColumnType("text").IsRequired();
        builder.Property(run => run.OutputJson).HasColumnName("output_json").HasColumnType("text");

        // The fixed numbers of the states, so a renamed state does not change the stored runs.
        builder.Property(run => run.Status).HasColumnName("status").HasConversion<short>();

        builder.Property(run => run.ErrorType).HasColumnName("error_type");
        builder.Property(run => run.ErrorMessage).HasColumnName("error_message");
        builder.Property(run => run.CreatedAt).HasColumnName("created_at");
        builder.Property(run => run.UpdatedAt).HasColumnName("updated_at");
        builder.Property(run => run.WaitUntil).HasColumnName("wait_until");

        // A W3C traceparent is 55 characters; the limit leaves room for a later version of it.
        builder.Property(run => run.TraceParent).HasColumnName("trace_parent").HasMaxLength(128);
        builder.Property(run => run.LeaseOwner).HasColumnName("lease_owner");
        builder.Property(run => run.LeaseExpiresAt).HasColumnName("lease_expires_at");
        builder.Property(run => run.FencingToken).HasColumnName("fencing_token");

        // The resumer looks only for running runs and waiting runs, least recently updated first; finished runs,
        // which are most rows over time, stay out of the index.
        builder.HasIndex(run => new { run.Status, run.UpdatedAt })
            .HasDatabaseName("ix_runs_open")
            .HasFilter("status IN (0, 4)");
    }
}
