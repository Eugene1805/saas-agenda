using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saas.Agenda.Domain.Entities;

namespace Saas.Agenda.Infrastructure.Persistence.Configurations;

internal sealed class ConsultationRoomAssignmentConfiguration : IEntityTypeConfiguration<ConsultationRoomAssignment>
{
    public void Configure(EntityTypeBuilder<ConsultationRoomAssignment> builder)
    {
        builder.ToTable("consultation_room_assignments", t =>
        {
            t.HasCheckConstraint("ck_room_assign_valid_dates", "end_date >= start_date");
            t.HasCheckConstraint("ck_room_assign_valid_times", "daily_end_time > daily_start_time");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.ConsultationRoomId).HasColumnName("consultation_room_id").IsRequired();
        builder.Property(x => x.SpecialistId).HasColumnName("specialist_id").IsRequired();
        builder.Property(x => x.SpecialistName).HasColumnName("specialist_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.StartDate).HasColumnName("start_date").IsRequired();
        builder.Property(x => x.EndDate).HasColumnName("end_date").IsRequired();
        builder.Property(x => x.DailyStartTime).HasColumnName("daily_start_time").IsRequired();
        builder.Property(x => x.DailyEndTime).HasColumnName("daily_end_time").IsRequired();
        builder.Property(x => x.DaysOfWeekCsv).HasColumnName("days_of_week_csv").HasMaxLength(32).IsRequired();
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(300);
        builder.Property(x => x.Active).HasColumnName("active").IsRequired();
        builder.Property(x => x.CreatedByAccountId).HasColumnName("created_by_account_id").IsRequired();
        builder.Property(x => x.CreatedByName).HasColumnName("created_by_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasOne<ConsultationRoom>()
            .WithMany()
            .HasForeignKey(x => x.ConsultationRoomId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.TenantId, x.ConsultationRoomId, x.StartDate })
            .HasDatabaseName("ix_room_assign_tenant_room_dates");

        builder.HasIndex(x => new { x.TenantId, x.SpecialistId, x.StartDate })
            .HasDatabaseName("ix_room_assign_tenant_spec_dates");
    }
}
