using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Facilities;

public sealed record ConsultationRoomDto(
    Guid Id,
    Guid TenantId,
    string Code,
    string Name,
    string? Location,
    bool Active,
    string CreatedAtGmt6,
    string UpdatedAtGmt6)
{
    public static ConsultationRoomDto FromDomain(ConsultationRoom entity) =>
        new(
            entity.Id,
            entity.TenantId,
            entity.Code,
            entity.Name,
            entity.Location,
            entity.Active,
            Gmt6Clock.FormatIsoGmt6(entity.CreatedAtUtc),
            Gmt6Clock.FormatIsoGmt6(entity.UpdatedAtUtc));
}

public sealed record ConsultationRoomAssignmentDto(
    Guid Id,
    Guid TenantId,
    Guid ConsultationRoomId,
    string RoomCode,
    string RoomName,
    Guid SpecialistId,
    string SpecialistName,
    string StartDateGmt6,
    string EndDateGmt6,
    string DailyStartTime,
    string DailyEndTime,
    IReadOnlyList<string> DaysOfWeek,
    string? Notes,
    bool Active,
    string UpdatedAtGmt6)
{
    public static ConsultationRoomAssignmentDto FromDomain(
        ConsultationRoomAssignment entity,
        ConsultationRoom? room) =>
        new(
            entity.Id,
            entity.TenantId,
            entity.ConsultationRoomId,
            room?.Code ?? string.Empty,
            room?.Name ?? "Consultorio",
            entity.SpecialistId,
            entity.SpecialistName,
            Gmt6Clock.FormatDateGmt6(entity.StartDate),
            Gmt6Clock.FormatDateGmt6(entity.EndDate),
            Gmt6Clock.FormatTime(entity.DailyStartTime),
            Gmt6Clock.FormatTime(entity.DailyEndTime),
            entity.GetDaysOfWeek().Select(d => d.ToString()).ToList(),
            entity.Notes,
            entity.Active,
            Gmt6Clock.FormatIsoGmt6(entity.UpdatedAtUtc));
}

public sealed record OperatingRoomDto(
    Guid Id,
    Guid TenantId,
    string Code,
    string Name,
    string? Location,
    string? EquipmentNotes,
    bool Active,
    string CreatedAtGmt6,
    string UpdatedAtGmt6)
{
    public static OperatingRoomDto FromDomain(OperatingRoom entity) =>
        new(
            entity.Id,
            entity.TenantId,
            entity.Code,
            entity.Name,
            entity.Location,
            entity.EquipmentNotes,
            entity.Active,
            Gmt6Clock.FormatIsoGmt6(entity.CreatedAtUtc),
            Gmt6Clock.FormatIsoGmt6(entity.UpdatedAtUtc));
}

public sealed record OperatingRoomReservationDto(
    Guid Id,
    Guid TenantId,
    Guid OperatingRoomId,
    string OperatingRoomCode,
    string OperatingRoomName,
    Guid SpecialistId,
    string SpecialistName,
    Guid RequestedByAccountId,
    string RequestedByName,
    string RequestedByRole,
    string ReservedStartGmt6,
    string ReservedEndGmt6,
    int DurationMinutes,
    string Purpose,
    string Status,
    string? DecidedByName,
    string? DecisionNote,
    string? DecidedAtGmt6,
    string UpdatedAtGmt6)
{
    public static OperatingRoomReservationDto FromDomain(
        OperatingRoomReservation entity,
        OperatingRoom? room) =>
        new(
            entity.Id,
            entity.TenantId,
            entity.OperatingRoomId,
            room?.Code ?? string.Empty,
            room?.Name ?? "Quirofano",
            entity.SpecialistId,
            entity.SpecialistName,
            entity.RequestedByAccountId,
            entity.RequestedByName,
            entity.RequestedByRole.ToString(),
            Gmt6Clock.FormatIsoGmt6(entity.ReservedStartUtc),
            Gmt6Clock.FormatIsoGmt6(entity.ReservedEndUtc),
            entity.DurationMinutes,
            entity.Purpose,
            entity.Status.ToString(),
            entity.DecidedByName,
            entity.DecisionNote,
            entity.DecidedAtUtc is DateTimeOffset decided ? Gmt6Clock.FormatIsoGmt6(decided) : null,
            Gmt6Clock.FormatIsoGmt6(entity.UpdatedAtUtc));
}
