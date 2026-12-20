using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ServicoPalavra.Infrastructure.Email;

namespace ServicoPalavra.Infrastructure.Persistence.Configurations;

public sealed class PasswordResetEmailWorkConfiguration : IEntityTypeConfiguration<PasswordResetEmailWork>
{
    public void Configure(EntityTypeBuilder<PasswordResetEmailWork> builder)
    {
        builder.ToTable("PasswordResetEmailWork", table =>
        {
            table.HasCheckConstraint("CK_PasswordResetEmailWork_State", "\"State\" IN (0, 1, 2, 3, 4, 5)");
            table.HasCheckConstraint("CK_PasswordResetEmailWork_Attempts", "\"Attempts\" BETWEEN 0 AND 3");
            table.HasCheckConstraint("CK_PasswordResetEmailWork_Lease",
                "(\"State\" = 1 AND \"LeaseId\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL) OR " +
                "(\"State\" <> 1 AND \"LeaseId\" IS NULL AND \"LeaseUntil\" IS NULL AND NOT \"DispatchStarted\")");
            table.HasCheckConstraint("CK_PasswordResetEmailWork_Account",
                "(\"UserId\" IS NULL AND \"StampFingerprint\" IS NULL) OR (\"UserId\" IS NOT NULL AND \"StampFingerprint\" IS NOT NULL)");
            table.HasCheckConstraint("CK_PasswordResetEmailWork_Expiry", "\"ExpiresAt\" > \"RequestedAt\"");
        });
        builder.HasKey(work => work.IdentityKey);
        builder.Property(work => work.IdentityKey).HasMaxLength(64);
        builder.Property(work => work.StampFingerprint).HasMaxLength(64);
        builder.HasIndex(work => new { work.State, work.NextAttemptAt });
        builder.HasIndex(work => new { work.State, work.LeaseUntil });
        builder.HasIndex(work => work.RequestedAt);
    }
}

public sealed class PasswordResetEmailReservationConfiguration : IEntityTypeConfiguration<PasswordResetEmailReservation>
{
    public void Configure(EntityTypeBuilder<PasswordResetEmailReservation> builder)
    {
        builder.ToTable("PasswordResetEmailReservations");
        builder.HasKey(reservation => reservation.Id);
        builder.HasIndex(reservation => reservation.ReservedAt);
    }
}
