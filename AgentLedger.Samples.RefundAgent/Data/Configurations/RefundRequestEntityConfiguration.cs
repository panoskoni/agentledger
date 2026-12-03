using AgentLedger.Samples.RefundAgent.Constants;
using AgentLedger.Samples.RefundAgent.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentLedger.Samples.RefundAgent.Data.Configurations;

internal sealed class RefundRequestEntityConfiguration : IEntityTypeConfiguration<RefundRequestEntity>
{
    public void Configure(EntityTypeBuilder<RefundRequestEntity> builder)
    {
        builder.ToTable("requests");
        builder.HasKey(request => request.RunId).HasName("pk_requests");

        builder.Property(request => request.RunId).HasColumnName("run_id");
        builder.Property(request => request.OwnerId).HasColumnName("owner_id").IsRequired();
        builder.Property(request => request.OwnerName).HasColumnName("owner_name").IsRequired();
        // The endpoint refuses a longer text; the column holds the same limit, so no other writer
        // stores one either.
        builder.Property(request => request.Text).HasColumnName("text").HasMaxLength(FieldLengths.RefundText).IsRequired();
        builder.Property(request => request.CreatedAt).HasColumnName("created_at");

        // A caller lists their own requests newest first; the approvals and the summary read the
        // newest requests of everybody.
        builder.HasIndex(request => new { request.OwnerId, request.CreatedAt }).HasDatabaseName("ix_requests_owner_created_at");
        builder.HasIndex(request => request.CreatedAt).HasDatabaseName("ix_requests_created_at");
    }
}
