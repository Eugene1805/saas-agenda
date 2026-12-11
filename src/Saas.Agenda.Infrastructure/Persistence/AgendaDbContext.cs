using Microsoft.EntityFrameworkCore;
using Saas.Agenda.Domain.Entities;

namespace Saas.Agenda.Infrastructure.Persistence;

public sealed class AgendaDbContext(DbContextOptions<AgendaDbContext> options)
    : DbContext(options)
{
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<AppointmentHistoryEntry> AppointmentHistory => Set<AppointmentHistoryEntry>();
    public DbSet<ClinicSchedule> ClinicSchedules => Set<ClinicSchedule>();
    public DbSet<ClinicScheduleSlot> ClinicScheduleSlots => Set<ClinicScheduleSlot>();
    public DbSet<SpecialistSchedule> SpecialistSchedules => Set<SpecialistSchedule>();
    public DbSet<SpecialistScheduleSlot> SpecialistScheduleSlots => Set<SpecialistScheduleSlot>();
    public DbSet<SpecialistScheduleException> SpecialistScheduleExceptions => Set<SpecialistScheduleException>();
    public DbSet<ClinicScheduleClosure> ClinicScheduleClosures => Set<ClinicScheduleClosure>();
    public DbSet<ConsultationRoom> ConsultationRooms => Set<ConsultationRoom>();
    public DbSet<ConsultationRoomAssignment> ConsultationRoomAssignments => Set<ConsultationRoomAssignment>();
    public DbSet<OperatingRoom> OperatingRooms => Set<OperatingRoom>();
    public DbSet<OperatingRoomReservation> OperatingRoomReservations => Set<OperatingRoomReservation>();
    public DbSet<TenantMetadataRow> TenantMetadata => Set<TenantMetadataRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("agenda");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AgendaDbContext).Assembly);
    }
}
