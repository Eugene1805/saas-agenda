using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Saas.Agenda.Domain.Entities;

namespace Saas.Agenda.Infrastructure.Persistence.Configurations;

internal sealed class OperatingRoomConfiguration : IEntityTypeConfiguration<OperatingRoom>
{
    public void Configure(EntityTypeBuilder<OperatingRoom> builder)
    {
        builder.ToTable("operating_rooms");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(120).IsRequired();
        builder.Property(x => x.Location).HasColumnName("location").HasMaxLength(160);
        builder.Property(x => x.EquipmentNotes).HasColumnName("equipment_notes").HasMaxLength(300);
        builder.Property(x => x.Active).HasColumnName("active").IsRequired();
        builder.Property(x => x.CreatedByAccountId).HasColumnName("created_by_account_id").IsRequired();
        builder.Property(x => x.CreatedByName).HasColumnName("created_by_name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.Code })
            .IsUnique()
            .HasDatabaseName("uq_operating_rooms_tenant_code");
    }
}
