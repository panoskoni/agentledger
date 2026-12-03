using AgentLedger.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentLedger.EntityFrameworkCore.Configurations;

internal sealed class StepEntityConfiguration : IEntityTypeConfiguration<StepEntity>
{
    public void Configure(EntityTypeBuilder<StepEntity> builder)
    {
        builder.ToTable("steps");

        // The position is part of the key, so the database itself refuses a second step at one
        // position of a run.
        builder.HasKey(step => new { step.RunId, step.Sequence }).HasName("pk_steps");

        builder.Property(step => step.RunId).HasColumnName("run_id");
        builder.Property(step => step.Sequence).HasColumnName("sequence");
        builder.Property(step => step.Name).HasColumnName("name").IsRequired();
        builder.Property(step => step.Status).HasColumnName("status").HasConversion<short>();

        // Text, not jsonb, for the same reason as the JSON of a run.
        builder.Property(step => step.ResultJson).HasColumnName("result_json").HasColumnType("text");

        builder.Property(step => step.ErrorType).HasColumnName("error_type");
        builder.Property(step => step.ErrorMessage).HasColumnName("error_message");
        builder.Property(step => step.StartedAt).HasColumnName("started_at");
        builder.Property(step => step.CompletedAt).HasColumnName("completed_at");
        builder.Property(step => step.WaitUntil).HasColumnName("wait_until");
        builder.Property(step => step.Request).HasColumnName("request").HasColumnType("text");
        builder.Property(step => step.OutputType).HasColumnName("output_type");

        builder.HasOne<RunEntity>()
            .WithMany()
            .HasForeignKey(step => step.RunId)
            .HasConstraintName("fk_steps_runs")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
