using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saas.Agenda.Domain.Entities;

namespace Saas.Agenda.Infrastructure.Persistence.Configurations;

internal sealed class ClinicScheduleClosureConfiguration : IEntityTypeConfiguration<ClinicScheduleClosure>
{
    public void Configure(EntityTypeBuilder<ClinicScheduleClosure> builder)
    {
        builder.ToTable("clinic_schedule_closures");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(c => c.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(c => c.DateGmt6).HasColumnName("date_gmt6").HasColumnType("date").IsRequired();
        builder.Property(c => c.Reason).HasColumnName("reason").HasMaxLength(300).IsRequired();
        builder.Property(c => c.UpdatedByAccountId).HasColumnName("updated_by_account_id").IsRequired();
        builder.Property(c => c.UpdatedByName).HasColumnName("updated_by_name").HasMaxLength(160).IsRequired();
        builder.Property(c => c.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasIndex(c => new { c.TenantId, c.DateGmt6 })
            .IsUnique()
            .HasDatabaseName("ux_clinic_schedule_closures_tenant_date");
    }
}
