using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.Ports;

public interface IFacilityRepository
{
    Task<IReadOnlyList<ConsultationRoom>> ListConsultationRoomsAsync(
        Guid tenantId,
        bool includeInactive,
        CancellationToken cancellationToken = default);

    Task<ConsultationRoom?> GetConsultationRoomByIdAsync(
        Guid tenantId,
        Guid roomId,
        CancellationToken cancellationToken = default);

    Task AddConsultationRoomAsync(
        ConsultationRoom room,
        CancellationToken cancellationToken = default);

    Task UpdateConsultationRoomAsync(
        ConsultationRoom room,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConsultationRoomAssignment>> ListConsultationRoomAssignmentsAsync(
        Guid tenantId,
        Guid? roomId = null,
        Guid? specialistId = null,
        bool activeOnly = true,
        CancellationToken cancellationToken = default);

    Task<ConsultationRoomAssignment?> GetConsultationRoomAssignmentByIdAsync(
        Guid tenantId,
        Guid assignmentId,
        CancellationToken cancellationToken = default);

    Task AddConsultationRoomAssignmentAsync(
        ConsultationRoomAssignment assignment,
        CancellationToken cancellationToken = default);

    Task UpdateConsultationRoomAssignmentAsync(
        ConsultationRoomAssignment assignment,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperatingRoom>> ListOperatingRoomsAsync(
        Guid tenantId,
        bool includeInactive,
        CancellationToken cancellationToken = default);

    Task<OperatingRoom?> GetOperatingRoomByIdAsync(
        Guid tenantId,
        Guid operatingRoomId,
        CancellationToken cancellationToken = default);

    Task AddOperatingRoomAsync(
        OperatingRoom operatingRoom,
        CancellationToken cancellationToken = default);

    Task UpdateOperatingRoomAsync(
        OperatingRoom operatingRoom,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperatingRoomReservation>> ListOperatingRoomReservationsAsync(
        Guid tenantId,
        Guid? operatingRoomId = null,
        Guid? specialistId = null,
        OperatingRoomReservationStatus? status = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toExclusiveUtc = null,
        CancellationToken cancellationToken = default);

    Task<OperatingRoomReservation?> GetOperatingRoomReservationByIdAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken = default);

    Task AddOperatingRoomReservationAsync(
        OperatingRoomReservation reservation,
        CancellationToken cancellationToken = default);

    Task UpdateOperatingRoomReservationAsync(
        OperatingRoomReservation reservation,
        CancellationToken cancellationToken = default);
}
