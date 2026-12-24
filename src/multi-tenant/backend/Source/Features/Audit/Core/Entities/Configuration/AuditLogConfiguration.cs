using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Features.Audit.Core.Entities.Configuration;

/// <summary>
/// EF Core entity configuration for <see cref="AuditLog"/>, mapping it to the <c>audit.AuditLogs</c>
/// table with the column lengths <see cref="AuditConstants"/> declares. No foreign key is declared, so
/// deleting an account or a record never touches its entries.
/// </summary>
public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    /// <summary>
    /// Configures the table mapping, schema, column types and lengths, and the indexes that serve the
    /// newest-first list and retention.
    /// </summary>
    /// <param name="builder">The builder used to configure the <see cref="AuditLog"/> entity type.</param>
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("AuditLogs", "audit");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Action)
            .HasConversion<string>()
            .HasMaxLength(AuditConstants.ActionMaxLength);
        builder.Property(x => x.EntityType).HasMaxLength(AuditConstants.EntityTypeMaxLength);
        builder.Property(x => x.EntityId).HasMaxLength(AuditConstants.EntityIdMaxLength);
        builder.Property(x => x.EntityName).HasMaxLength(AuditConstants.EntityNameMaxLength);
        builder.Property(x => x.Changes).HasColumnType("jsonb");
        builder.Property(x => x.ActorName).HasMaxLength(AuditConstants.ActorNameMaxLength);
        builder.Property(x => x.IpAddress).HasMaxLength(AuditConstants.IpAddressMaxLength);
        builder.Property(x => x.UserAgent).HasMaxLength(AuditConstants.UserAgentMaxLength);

        // The list: one log, newest first, with Id settling equal times.
        builder.HasIndex(x => new { x.TenantId, x.CreatedAt, x.Id })
            .IsDescending(false, true, true);

        // Retention deletes old entries of every tenant at once.
        builder.HasIndex(x => x.CreatedAt);
    }
}
