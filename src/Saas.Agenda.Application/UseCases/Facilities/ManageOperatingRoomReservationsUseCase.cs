using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.Policies;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Facilities;

public sealed record CreateOperatingRoomReservationCommand(
    AgendaActorContext Actor,
    Guid OperatingRoomId,
    Guid? SpecialistId,
    string? SpecialistName,
    string ReservedStartGmt6,
    int DurationMinutes,
    string? Purpose);

public sealed class ManageOperatingRoomReservationsUseCase(
    IFacilityRepository facilityRepository,
    ITenantAccessStatePort tenantAccessStatePort,
    IAgendaDirectoryPort directoryPort,
    IClockPort clock)
{
    public async Task<Result<IReadOnlyList<OperatingRoomReservationDto>>> ListAsync(
        AgendaActorContext actor,
        Guid? operatingRoomId = null,
        Guid? specialistId = null,
        string? statusFilter = null,
        string? fromDateGmt6 = null,
        string? toDateGmt6 = null,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<IReadOnlyList<OperatingRoomReservationDto>>(tenantCheck.Error);
        }

        OperatingRoomReservationStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            if (int.TryParse(statusFilter.Trim(), out _) ||
                !Enum.TryParse<OperatingRoomReservationStatus>(statusFilter.Trim(), ignoreCase: true, out var s) ||
                !Enum.IsDefined(s))
            {
                return Result.Failure<IReadOnlyList<OperatingRoomReservationDto>>(new DomainError(
                    "INVALID_RESERVATION_STATUS",
                    "Estado de reserva invalido (PENDIENTE_CONFIRMACION, CONFIRMADA, RECHAZADA, CANCELADA, COMPLETADA).",
                    400));
            }

            parsedStatus = s;
        }

        var dateFilter = AgendaUseCaseGuards.ParseDateRangeFilter(fromDateGmt6, toDateGmt6);
        if (dateFilter.IsFailure)
        {
            return Result.Failure<IReadOnlyList<OperatingRoomReservationDto>>(dateFilter.Error);
        }

        var rooms = await facilityRepository.ListOperatingRoomsAsync(
            tenantCheck.Value, includeInactive: true, cancellationToken);
        var roomMap = rooms.ToDictionary(r => r.Id);

        var list = await facilityRepository.ListOperatingRoomReservationsAsync(
            tenantCheck.Value,
            operatingRoomId,
            specialistId,
            parsedStatus,
            dateFilter.Value.FromUtc,
            dateFilter.Value.ToExclusiveUtc,
            cancellationToken);

        return Result.Success<IReadOnlyList<OperatingRoomReservationDto>>(
            list.Select(r => OperatingRoomReservationDto.FromDomain(
                r,
                roomMap.TryGetValue(r.OperatingRoomId, out var rm) ? rm : null)).ToList());
    }

    public async Task<Result<OperatingRoomReservationDto>> RequestAsync(
        CreateOperatingRoomReservationCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            command.Actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(tenantCheck.Error);
        }

        if (command.Actor.Role != OrgRole.ESPECIALISTA && command.Actor.Role != OrgRole.AUXILIAR)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "FORBIDDEN_RESERVATION_ROLE",
                "Solo un especialista o su asistente vinculado puede solicitar reserva de quirofano.",
                403));
        }

        var tenantId = tenantCheck.Value;
        var targetSpecialistId = command.Actor.Role == OrgRole.ESPECIALISTA
            ? command.Actor.AccountId
            : (command.SpecialistId ?? Guid.Empty);

        if (targetSpecialistId == Guid.Empty)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "SPECIALIST_REQUIRED",
                "Selecciona el especialista responsable para la reserva de quirofano.",
                400));
        }

        if (command.Actor.Role == OrgRole.AUXILIAR)
        {
            var linkCheck = await AgendaUseCaseGuards.ValidateAuxiliaryLinkedToSpecialistAsync(
                tenantId, command.Actor, targetSpecialistId, directoryPort, cancellationToken);
            if (linkCheck.IsFailure)
            {
                return Result.Failure<OperatingRoomReservationDto>(linkCheck.Error);
            }
        }

        var specialistLookup = await directoryPort.GetSpecialistAsync(tenantId, targetSpecialistId, cancellationToken);
        if (specialistLookup.DirectoryUnavailable)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "DIRECTORY_UNAVAILABLE",
                "No fue posible validar la vigencia del especialista.",
                503));
        }

        if (specialistLookup.Specialist is null ||
            specialistLookup.Specialist.TenantId != tenantId ||
            !specialistLookup.Specialist.Active)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "INVALID_SPECIALIST",
                "El especialista seleccionado no esta activo en la clinica.",
                400));
        }

        var room = await facilityRepository.GetOperatingRoomByIdAsync(
            tenantId, command.OperatingRoomId, cancellationToken);
        if (room is null || !room.Active)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "OPERATING_ROOM_UNAVAILABLE",
                "El quirofano seleccionado no existe o esta inactivo.",
                400));
        }

        if (!Gmt6Clock.TryParseStrictGmt6(command.ReservedStartGmt6, out var startUtc))
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "INVALID_TIMESTAMP",
                "La fecha/hora de reserva debe tener formato ISO-8601 con sufijo -06:00.",
                400));
        }

        var effectiveSpecName = string.IsNullOrWhiteSpace(specialistLookup.Specialist.FullName)
            ? command.SpecialistName ?? "Especialista"
            : specialistLookup.Specialist.FullName;

        var candidate = OperatingRoomReservation.Request(
            Guid.NewGuid(),
            tenantId,
            room.Id,
            targetSpecialistId,
            effectiveSpecName,
            command.Actor.AccountId,
            command.Actor.FullName,
            command.Actor.Role,
            startUtc,
            command.DurationMinutes,
            command.Purpose,
            clock.UtcNow);

        if (candidate.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(candidate.Error);
        }

        var sameRoom = await facilityRepository.ListOperatingRoomReservationsAsync(
            tenantId, operatingRoomId: room.Id, cancellationToken: cancellationToken);
        var overlapCheck = RoomPolicy.ValidateNoConfirmedOverlap(candidate.Value, sameRoom);
        if (overlapCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(overlapCheck.Error);
        }

        await facilityRepository.AddOperatingRoomReservationAsync(candidate.Value, cancellationToken);
        return Result.Success(OperatingRoomReservationDto.FromDomain(candidate.Value, room));
    }

    public async Task<Result<OperatingRoomReservationDto>> ConfirmAsync(
        AgendaActorContext actor,
        Guid reservationId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(adminCheck.Error);
        }

        var tenantId = adminCheck.Value;
        var reservation = await facilityRepository.GetOperatingRoomReservationByIdAsync(
            tenantId, reservationId, cancellationToken);
        if (reservation is null)
        {
            return NotFoundError();
        }

        var sameRoom = await facilityRepository.ListOperatingRoomReservationsAsync(
            tenantId, operatingRoomId: reservation.OperatingRoomId, cancellationToken: cancellationToken);
        var overlapCheck = RoomPolicy.ValidateNoConfirmedOverlap(reservation, sameRoom);
        if (overlapCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(overlapCheck.Error);
        }

        var confirmed = reservation.Confirm(actor.AccountId, actor.FullName, note, clock.UtcNow);
        if (confirmed.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(confirmed.Error);
        }

        await facilityRepository.UpdateOperatingRoomReservationAsync(reservation, cancellationToken);
        var room = await facilityRepository.GetOperatingRoomByIdAsync(tenantId, reservation.OperatingRoomId, cancellationToken);
        return Result.Success(OperatingRoomReservationDto.FromDomain(reservation, room));
    }

    public async Task<Result<OperatingRoomReservationDto>> RejectAsync(
        AgendaActorContext actor,
        Guid reservationId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(adminCheck.Error);
        }

        var tenantId = adminCheck.Value;
        var reservation = await facilityRepository.GetOperatingRoomReservationByIdAsync(
            tenantId, reservationId, cancellationToken);
        if (reservation is null)
        {
            return NotFoundError();
        }

        var rejected = reservation.Reject(actor.AccountId, actor.FullName, note, clock.UtcNow);
        if (rejected.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(rejected.Error);
        }

        await facilityRepository.UpdateOperatingRoomReservationAsync(reservation, cancellationToken);
        var room = await facilityRepository.GetOperatingRoomByIdAsync(tenantId, reservation.OperatingRoomId, cancellationToken);
        return Result.Success(OperatingRoomReservationDto.FromDomain(reservation, room));
    }

    public async Task<Result<OperatingRoomReservationDto>> CompleteAsync(
        AgendaActorContext actor,
        Guid reservationId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(tenantCheck.Error);
        }

        var tenantId = tenantCheck.Value;
        var reservation = await facilityRepository.GetOperatingRoomReservationByIdAsync(
            tenantId, reservationId, cancellationToken);
        if (reservation is null)
        {
            return NotFoundError();
        }

        var allowed = actor.Role == OrgRole.ADMIN_CLINICA ||
                      (actor.Role == OrgRole.ESPECIALISTA && reservation.SpecialistId == actor.AccountId);
        if (!allowed)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "FORBIDDEN_RESERVATION_ROLE",
                "Solo AdminClinica o el especialista responsable puede marcar el uso de quirofano como completado.",
                403));
        }

        var completed = reservation.Complete(actor.AccountId, actor.FullName, note, clock.UtcNow);
        if (completed.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(completed.Error);
        }

        await facilityRepository.UpdateOperatingRoomReservationAsync(reservation, cancellationToken);
        var room = await facilityRepository.GetOperatingRoomByIdAsync(tenantId, reservation.OperatingRoomId, cancellationToken);
        return Result.Success(OperatingRoomReservationDto.FromDomain(reservation, room));
    }

    public async Task<Result<OperatingRoomReservationDto>> CancelAsync(
        AgendaActorContext actor,
        Guid reservationId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(tenantCheck.Error);
        }

        var tenantId = tenantCheck.Value;
        var reservation = await facilityRepository.GetOperatingRoomReservationByIdAsync(
            tenantId, reservationId, cancellationToken);
        if (reservation is null)
        {
            return NotFoundError();
        }

        var allowed = actor.Role == OrgRole.ADMIN_CLINICA ||
                      reservation.RequestedByAccountId == actor.AccountId ||
                      (actor.Role == OrgRole.ESPECIALISTA && reservation.SpecialistId == actor.AccountId);
        if (!allowed)
        {
            return Result.Failure<OperatingRoomReservationDto>(new DomainError(
                "FORBIDDEN_RESERVATION_SCOPE",
                "No tienes permiso para cancelar esta reserva de quirofano.",
                403));
        }

        var cancelled = reservation.Cancel(actor.AccountId, actor.FullName, note, clock.UtcNow);
        if (cancelled.IsFailure)
        {
            return Result.Failure<OperatingRoomReservationDto>(cancelled.Error);
        }

        await facilityRepository.UpdateOperatingRoomReservationAsync(reservation, cancellationToken);
        var room = await facilityRepository.GetOperatingRoomByIdAsync(tenantId, reservation.OperatingRoomId, cancellationToken);
        return Result.Success(OperatingRoomReservationDto.FromDomain(reservation, room));
    }

    private async Task<Result<Guid>> RequireClinicAdminAsync(
        AgendaActorContext actor,
        CancellationToken cancellationToken)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return tenantCheck;
        }

        if (actor.Role != OrgRole.ADMIN_CLINICA)
        {
            return Result.Failure<Guid>(new DomainError(
                "FORBIDDEN_CLINIC_ADMIN_REQUIRED",
                "Solo AdminClinica puede confirmar o rechazar disponibilidad de quirofano.",
                403));
        }

        return tenantCheck;
    }

    private static Result<OperatingRoomReservationDto> NotFoundError() =>
        Result.Failure<OperatingRoomReservationDto>(new DomainError(
            "OPERATING_ROOM_RESERVATION_NOT_FOUND",
            "La reserva de quirofano solicitada no existe.",
            404));
}
