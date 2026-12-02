using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Appointments;

/// <summary>
/// Representación mínima y auténtica de una cita para consulta interna de referencia.
/// </summary>
public sealed record AppointmentReferenceDto(
    Guid TenantId,
    Guid AppointmentId,
    Guid PatientId,
    Guid SpecialistId,
    AppointmentStatus Status);

public enum AppointmentReferenceLookupStatus
{
    Found,
    NotFound,
    InconsistentData,
}

public sealed record AppointmentReferenceLookupResult(
    AppointmentReferenceLookupStatus Status,
    AppointmentReferenceDto? Reference = null)
{
    public static AppointmentReferenceLookupResult Found(AppointmentReferenceDto reference) =>
        new(AppointmentReferenceLookupStatus.Found, reference);

    public static AppointmentReferenceLookupResult NotFound() =>
        new(AppointmentReferenceLookupStatus.NotFound);

    public static AppointmentReferenceLookupResult InconsistentData() =>
        new(AppointmentReferenceLookupStatus.InconsistentData);
}

/// <summary>
/// Consulta factual interna de una cita dentro de un tenant específico sin mutar estado ni cargar historial.
/// </summary>
public sealed class GetAppointmentReferenceUseCase(IAppointmentRepository appointmentRepository)
{
    public async Task<AppointmentReferenceLookupResult> ExecuteAsync(
        Guid tenantId,
        Guid appointmentId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("tenantId must be a non-empty UUID.", nameof(tenantId));
        }

        if (appointmentId == Guid.Empty)
        {
            throw new ArgumentException("appointmentId must be a non-empty UUID.", nameof(appointmentId));
        }

        var appointment = await appointmentRepository.GetByIdAsync(
            tenantId,
            appointmentId,
            includeHistory: false,
            cancellationToken);

        if (appointment is null)
        {
            return AppointmentReferenceLookupResult.NotFound();
        }

        if (appointment.TenantId != tenantId ||
            appointment.Id != appointmentId ||
            appointment.PatientId == Guid.Empty ||
            appointment.SpecialistId == Guid.Empty ||
            !Enum.IsDefined(appointment.Status))
        {
            return AppointmentReferenceLookupResult.InconsistentData();
        }

        return AppointmentReferenceLookupResult.Found(new AppointmentReferenceDto(
            appointment.TenantId,
            appointment.Id,
            appointment.PatientId,
            appointment.SpecialistId,
            appointment.Status));
    }
}
