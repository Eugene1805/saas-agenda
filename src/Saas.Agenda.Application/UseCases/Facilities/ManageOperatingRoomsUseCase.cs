using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Facilities;

public sealed record CreateOperatingRoomCommand(
    AgendaActorContext Actor,
    string? Code,
    string? Name,
    string? Location,
    string? EquipmentNotes);

public sealed record UpdateOperatingRoomCommand(
    AgendaActorContext Actor,
    Guid OperatingRoomId,
    string? Code,
    string? Name,
    string? Location,
    string? EquipmentNotes);

public sealed class ManageOperatingRoomsUseCase(
    IFacilityRepository facilityRepository,
    ITenantAccessStatePort tenantAccessStatePort,
    IClockPort clock)
{
    public async Task<Result<IReadOnlyList<OperatingRoomDto>>> ListAsync(
        AgendaActorContext actor,
        bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<IReadOnlyList<OperatingRoomDto>>(tenantCheck.Error);
        }

        var rooms = await facilityRepository.ListOperatingRoomsAsync(
            tenantCheck.Value, includeInactive, cancellationToken);

        return Result.Success<IReadOnlyList<OperatingRoomDto>>(
            rooms.Select(OperatingRoomDto.FromDomain).ToList());
    }

    public async Task<Result<OperatingRoomDto>> CreateAsync(
        CreateOperatingRoomCommand command,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(command.Actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomDto>(adminCheck.Error);
        }

        var created = OperatingRoom.Create(
            Guid.NewGuid(),
            adminCheck.Value,
            command.Code,
            command.Name,
            command.Location,
            command.EquipmentNotes,
            command.Actor.AccountId,
            command.Actor.FullName,
            clock.UtcNow);

        if (created.IsFailure)
        {
            return Result.Failure<OperatingRoomDto>(created.Error);
        }

        var existing = await facilityRepository.ListOperatingRoomsAsync(
            adminCheck.Value, includeInactive: true, cancellationToken);
        if (existing.Any(r => string.Equals(r.Code, created.Value.Code, StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure<OperatingRoomDto>(new DomainError(
                "ROOM_CODE_ALREADY_EXISTS",
                $"Ya existe un quirofano con la clave '{created.Value.Code}' en esta clinica.",
                409));
        }

        await facilityRepository.AddOperatingRoomAsync(created.Value, cancellationToken);
        return Result.Success(OperatingRoomDto.FromDomain(created.Value));
    }

    public async Task<Result<OperatingRoomDto>> UpdateAsync(
        UpdateOperatingRoomCommand command,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(command.Actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomDto>(adminCheck.Error);
        }

        var room = await facilityRepository.GetOperatingRoomByIdAsync(
            adminCheck.Value, command.OperatingRoomId, cancellationToken);
        if (room is null)
        {
            return Result.Failure<OperatingRoomDto>(new DomainError(
                "OPERATING_ROOM_NOT_FOUND",
                "El quirofano solicitado no existe en esta clinica.",
                404));
        }

        var updated = room.Update(
            command.Code,
            command.Name,
            command.Location,
            command.EquipmentNotes,
            clock.UtcNow);

        if (updated.IsFailure)
        {
            return Result.Failure<OperatingRoomDto>(updated.Error);
        }

        var existing = await facilityRepository.ListOperatingRoomsAsync(
            adminCheck.Value, includeInactive: true, cancellationToken);
        if (existing.Any(r => r.Id != room.Id && string.Equals(r.Code, room.Code, StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure<OperatingRoomDto>(new DomainError(
                "ROOM_CODE_ALREADY_EXISTS",
                $"Ya existe otro quirofano con la clave '{room.Code}' en esta clinica.",
                409));
        }

        await facilityRepository.UpdateOperatingRoomAsync(room, cancellationToken);
        return Result.Success(OperatingRoomDto.FromDomain(room));
    }

    public async Task<Result<OperatingRoomDto>> SetStatusAsync(
        AgendaActorContext actor,
        Guid operatingRoomId,
        bool active,
        CancellationToken cancellationToken = default)
    {
        var adminCheck = await RequireClinicAdminAsync(actor, cancellationToken);
        if (adminCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomDto>(adminCheck.Error);
        }

        var room = await facilityRepository.GetOperatingRoomByIdAsync(
            adminCheck.Value, operatingRoomId, cancellationToken);
        if (room is null)
        {
            return Result.Failure<OperatingRoomDto>(new DomainError(
                "OPERATING_ROOM_NOT_FOUND",
                "El quirofano solicitado no existe en esta clinica.",
                404));
        }

        room.SetActive(active, clock.UtcNow);
        await facilityRepository.UpdateOperatingRoomAsync(room, cancellationToken);
        return Result.Success(OperatingRoomDto.FromDomain(room));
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
                "Solo AdminClinica puede registrar o modificar quirofanos.",
                403));
        }

        return tenantCheck;
    }
}
