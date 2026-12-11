using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saas.Agenda.Domain.Entities;

namespace Saas.Agenda.Infrastructure.Persistence.Configurations;

internal sealed class OperatingRoomReservationConfiguration : IEntityTypeConfiguration<OperatingRoomReservation>
{
    public void Configure(EntityTypeBuilder<OperatingRoomReservation> builder)
    {
        builder.ToTable("operating_room_reservations", t =>
        {
            t.HasCheckConstraint(
                "ck_or_res_valid_duration",
                "duration_minutes >= 15 AND duration_minutes <= 720 AND reserved_end_utc > reserved_start_utc");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.OperatingRoomId).HasColumnName("operating_room_id").IsRequired();
        builder.Property(x => x.SpecialistId).HasColumnName("specialist_id").IsRequired();
        builder.Property(x => x.SpecialistName).HasColumnName("specialist_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.RequestedByAccountId).HasColumnName("requested_by_account_id").IsRequired();
        builder.Property(x => x.RequestedByName).HasColumnName("requested_by_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.RequestedByRole).HasColumnName("requested_by_role").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ReservedStartUtc).HasColumnName("reserved_start_utc").IsRequired();
        builder.Property(x => x.ReservedEndUtc).HasColumnName("reserved_end_utc").IsRequired();
        builder.Property(x => x.DurationMinutes).HasColumnName("duration_minutes").IsRequired();
        builder.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(400).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.DecidedByAccountId).HasColumnName("decided_by_account_id");
        builder.Property(x => x.DecidedByName).HasColumnName("decided_by_name").HasMaxLength(160);
        builder.Property(x => x.DecisionNote).HasColumnName("decision_note").HasMaxLength(400);
        builder.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasOne<OperatingRoom>()
            .WithMany()
            .HasForeignKey(x => x.OperatingRoomId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.TenantId, x.OperatingRoomId, x.ReservedStartUtc })
            .HasDatabaseName("ix_or_reservations_tenant_room_start");

        builder.HasIndex(x => new { x.TenantId, x.SpecialistId, x.ReservedStartUtc })
            .HasDatabaseName("ix_or_reservations_tenant_spec_start");
    }
}
