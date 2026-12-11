using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.Policies;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Facilities;

public sealed record CreateConsultationRoomCommand(
    AgendaActorContext Actor,
    string? Code,
    string? Name,
    string? Location);

public sealed record UpdateConsultationRoomCommand(
    AgendaActorContext Actor,
    Guid RoomId,
    string? Code,
    string? Name,
    string? Location);

public sealed record AssignConsultationRoomCommand(
    AgendaActorContext Actor,
    Guid ConsultationRoomId,
    Guid SpecialistId,
    string? SpecialistName,
    string StartDateGmt6,
    string EndDateGmt6,
    string DailyStartTime,
    string DailyEndTime,
    IReadOnlyCollection<string>? DaysOfWeek,
    string? Notes);

public sealed class ManageConsultationRoomsUseCase(
    IFacilityRepository facilityRepository,
    ITenantAccessStatePort tenantAccessStatePort,
    IAgendaDirectoryPort directoryPort,
    IClockPort clock)
{
    public async Task<Result<IReadOnlyList<ConsultationRoomDto>>> ListRoomsAsync(
        AgendaActorContext actor,
        bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<IReadOnlyList<ConsultationRoomDto>>(tenantCheck.Error);
        }

        var rooms = await facilityRepository.ListConsultationRoomsAsync(
            tenantCheck.Value, includeInactive, cancellationToken);

        return Result.Success<IReadOnlyList<ConsultationRoomDto>>(
            rooms.Select(ConsultationRoomDto.FromDomain).ToList());
    }

    public async Task<Result<ConsultationRoomDto>> CreateRoomAsync(
        CreateConsultationRoomCommand command,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(command.Actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<ConsultationRoomDto>(adminCheck.Error);
        }

        var created = ConsultationRoom.Create(
            Guid.NewGuid(),
            adminCheck.Value,
            command.Code,
            command.Name,
            command.Location,
            command.Actor.AccountId,
            command.Actor.FullName,
            clock.UtcNow);

        if (created.IsFailure)
        {
            return Result.Failure<ConsultationRoomDto>(created.Error);
        }

        var existing = await facilityRepository.ListConsultationRoomsAsync(
            adminCheck.Value, includeInactive: true, cancellationToken);
        if (existing.Any(r => string.Equals(r.Code, created.Value.Code, StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure<ConsultationRoomDto>(new DomainError(
                "ROOM_CODE_ALREADY_EXISTS",
                $"Ya existe un consultorio con la clave '{created.Value.Code}' en esta clinica.",
                409));
        }

        await facilityRepository.AddConsultationRoomAsync(created.Value, cancellationToken);
        return Result.Success(ConsultationRoomDto.FromDomain(created.Value));
    }

    public async Task<Result<ConsultationRoomDto>> UpdateRoomAsync(
        UpdateConsultationRoomCommand command,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(command.Actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<ConsultationRoomDto>(adminCheck.Error);
        }

        var room = await facilityRepository.GetConsultationRoomByIdAsync(
            adminCheck.Value, command.RoomId, cancellationToken);
        if (room is null)
        {
            return Result.Failure<ConsultationRoomDto>(new DomainError(
                "CONSULTATION_ROOM_NOT_FOUND",
                "El consultorio solicitado no existe en esta clinica.",
                404));
        }

        var updated = room.Update(command.Code, command.Name, command.Location, clock.UtcNow);
        if (updated.IsFailure)
        {
            return Result.Failure<ConsultationRoomDto>(updated.Error);
        }

        var existing = await facilityRepository.ListConsultationRoomsAsync(
            adminCheck.Value, includeInactive: true, cancellationToken);
        if (existing.Any(r => r.Id != room.Id && string.Equals(r.Code, room.Code, StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure<ConsultationRoomDto>(new DomainError(
                "ROOM_CODE_ALREADY_EXISTS",
                $"Ya existe otro consultorio con la clave '{room.Code}' en esta clinica.",
                409));
        }

        await facilityRepository.UpdateConsultationRoomAsync(room, cancellationToken);
        return Result.Success(ConsultationRoomDto.FromDomain(room));
    }

    public async Task<Result<ConsultationRoomDto>> SetRoomStatusAsync(
        AgendaActorContext actor,
        Guid roomId,
        bool active,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<ConsultationRoomDto>(adminCheck.Error);
        }

        var room = await facilityRepository.GetConsultationRoomByIdAsync(
            adminCheck.Value, roomId, cancellationToken);
        if (room is null)
        {
            return Result.Failure<ConsultationRoomDto>(new DomainError(
                "CONSULTATION_ROOM_NOT_FOUND",
                "El consultorio solicitado no existe en esta clinica.",
                404));
        }

        room.SetActive(active, clock.UtcNow);
        await facilityRepository.UpdateConsultationRoomAsync(room, cancellationToken);
        return Result.Success(ConsultationRoomDto.FromDomain(room));
    }

    public async Task<Result<IReadOnlyList<ConsultationRoomAssignmentDto>>> ListAssignmentsAsync(
        AgendaActorContext actor,
        Guid? roomId = null,
        Guid? specialistId = null,
        bool activeOnly = true,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<IReadOnlyList<ConsultationRoomAssignmentDto>>(tenantCheck.Error);
        }

        var rooms = await facilityRepository.ListConsultationRoomsAsync(
            tenantCheck.Value, includeInactive: true, cancellationToken);
        var roomMap = rooms.ToDictionary(r => r.Id);

        var assignments = await facilityRepository.ListConsultationRoomAssignmentsAsync(
            tenantCheck.Value, roomId, specialistId, activeOnly, cancellationToken);

        return Result.Success<IReadOnlyList<ConsultationRoomAssignmentDto>>(
            assignments.Select(a => ConsultationRoomAssignmentDto.FromDomain(
                a,
                roomMap.TryGetValue(a.ConsultationRoomId, out var r) ? r : null)).ToList());
    }

    public async Task<Result<ConsultationRoomAssignmentDto>> CreateAssignmentAsync(
        AssignConsultationRoomCommand command,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(command.Actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(adminCheck.Error);
        }

        var tenantId = adminCheck.Value;
        var room = await facilityRepository.GetConsultationRoomByIdAsync(
            tenantId, command.ConsultationRoomId, cancellationToken);
        if (room is null || !room.Active)
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(new DomainError(
                "CONSULTATION_ROOM_UNAVAILABLE",
                "El consultorio seleccionado no existe o se encuentra inactivo.",
                400));
        }

        var specialistLookup = await directoryPort.GetSpecialistAsync(tenantId, command.SpecialistId, cancellationToken);
        if (specialistLookup.DirectoryUnavailable)
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(new DomainError(
                "DIRECTORY_UNAVAILABLE",
                "No fue posible validar la vigencia del especialista en el directorio.",
                503));
        }

        if (specialistLookup.Specialist is null ||
            specialistLookup.Specialist.TenantId != tenantId ||
            !specialistLookup.Specialist.Active)
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(new DomainError(
                "INVALID_SPECIALIST",
                "Selecciona un especialista activo dentro de esta clinica.",
                400));
        }

        if (!Gmt6Clock.TryParseGmt6Date(command.StartDateGmt6, out var startDate) ||
            !Gmt6Clock.TryParseGmt6Date(command.EndDateGmt6, out var endDate))
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(new DomainError(
                "INVALID_DATE_RANGE",
                "Las fechas de asignacion deben tener formato yyyy-MM-dd.",
                400));
        }

        if (!Gmt6Clock.TryParseTimeOnly(command.DailyStartTime, out var dailyStart) ||
            !Gmt6Clock.TryParseTimeOnly(command.DailyEndTime, out var dailyEnd))
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(new DomainError(
                "INVALID_DAILY_TIME_RANGE",
                "Las horas de inicio y fin diario deben tener formato HH:mm (ej. 07:00 y 14:00).",
                400));
        }

        var parsedDays = new List<ScheduleDayOfWeek>();
        foreach (var rawDay in command.DaysOfWeek ?? [])
        {
            if (Enum.TryParse<ScheduleDayOfWeek>(rawDay?.Trim(), ignoreCase: true, out var day) &&
                Enum.IsDefined(day))
            {
                parsedDays.Add(day);
            }
            else
            {
                return Result.Failure<ConsultationRoomAssignmentDto>(new DomainError(
                    "INVALID_DAYS_OF_WEEK",
                    $"Dia de semana invalido: '{rawDay}'. Usa MONDAY..SUNDAY.",
                    400));
            }
        }

        var effectiveSpecialistName = string.IsNullOrWhiteSpace(specialistLookup.Specialist.FullName)
            ? command.SpecialistName ?? "Especialista"
            : specialistLookup.Specialist.FullName;

        var candidate = ConsultationRoomAssignment.Create(
            Guid.NewGuid(),
            tenantId,
            room.Id,
            command.SpecialistId,
            effectiveSpecialistName,
            startDate,
            endDate,
            dailyStart,
            dailyEnd,
            parsedDays,
            command.Notes,
            command.Actor.AccountId,
            command.Actor.FullName,
            clock.UtcNow);

        if (candidate.IsFailure)
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(candidate.Error);
        }

        var existingAssignments = await facilityRepository.ListConsultationRoomAssignmentsAsync(
            tenantId, activeOnly: true, cancellationToken: cancellationToken);

        var conflictCheck = RoomPolicy.ValidateNoAssignmentConflicts(candidate.Value, existingAssignments);
        if (conflictCheck.IsFailure)
        {
            return Result.Failure<ConsultationRoomAssignmentDto>(conflictCheck.Error);
        }

        await facilityRepository.AddConsultationRoomAssignmentAsync(candidate.Value, cancellationToken);
        return Result.Success(ConsultationRoomAssignmentDto.FromDomain(candidate.Value, room));
    }

    public async Task<Result> RemoveAssignmentAsync(
        AgendaActorContext actor,
        Guid assignmentId,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure(adminCheck.Error);
        }

        var assignment = await facilityRepository.GetConsultationRoomAssignmentByIdAsync(
            adminCheck.Value, assignmentId, cancellationToken);
        if (assignment is null)
        {
            return Result.Failure(new DomainError(
                "CONSULTATION_ROOM_ASSIGNMENT_NOT_FOUND",
                "La asignacion de consultorio solicitada no existe.",
                404));
        }

        assignment.Deactivate(clock.UtcNow);
        await facilityRepository.UpdateConsultationRoomAssignmentAsync(assignment, cancellationToken);
        return Result.Success();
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
                "Solo AdminClinica puede administrar consultorios y asignaciones de horario.",
                403));
        }

        return tenantCheck;
    }
}
