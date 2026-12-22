using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Backend.Features.Identity.Core.Entities.Configuration;

/// <summary>
/// EF Core entity configuration for <see cref="User"/>, mapping it to the <c>identity.Users</c> table
/// and defining indexes on the username, email, and name fields (unique on the username and email, raw and normalized alike).
/// </summary>
public class UserConfiguration : IEntityTypeConfiguration<User>
{
    /// <summary>
    /// Configures the table mapping, schema, and indexes for the user entity's identifying fields.
    /// </summary>
    /// <param name="builder">The builder used to configure the <see cref="User"/> entity type.</param>
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users", "identity");

        // Each index is named after its column: ExceptionProcessor reports a unique violation against
        // the last underscore-separated segment with a "Normalized" suffix dropped, so either index of
        // a pair names the same request field.
        builder.HasIndex(u => u.UsernameNormalized)
            .IsUnique()
            .HasDatabaseName("IX_Users_UsernameNormalized");
        builder.HasIndex(u => u.Username)
            .IsUnique()
            .HasDatabaseName("IX_Users_Username");
        builder.HasIndex(u => u.EmailNormalized)
            .IsUnique()
            .HasDatabaseName("IX_Users_EmailNormalized");
        builder.HasIndex(u => u.Email)
            .IsUnique()
            .HasDatabaseName("IX_Users_Email");
        builder.HasIndex(u => u.FirstName)
            .IsUnique(false);
        builder.HasIndex(u => u.LastName)
            .IsUnique(false);

        // PendingEmail and PendingEmailNormalized carry no index: a pending address reserves nothing
        // (two accounts may ask for the same one, or one could squat it), the "address taken" check
        // reads EmailNormalized, and a confirmation finds its account through the token.

        // The lockout columns are read by the user's key alone, so they carry no index; their database
        // defaults give existing rows an unlocked account with no failures counted.
        builder.Property(u => u.AccessFailedCount)
            .HasDefaultValue(0);
        builder.Property(u => u.ConsecutiveLockouts)
            .HasDefaultValue(0);

        builder.Property(u => u.IsPlatform)
            .HasDefaultValue(false);
    }
}