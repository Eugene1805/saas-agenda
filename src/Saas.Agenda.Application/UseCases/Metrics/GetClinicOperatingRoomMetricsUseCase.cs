using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Metrics;

public sealed record OperatingRoomUsageByRoomDto(
    Guid OperatingRoomId,
    string RoomCode,
    string RoomName,
    bool Active,
    int TotalReservations,
    int ConfirmedCount,
    int CompletedCount,
    int PendingCount,
    int RejectedCount,
    int CancelledCount,
    double ConfirmedHours,
    double UtilizationRatePct);

public sealed record OperatingRoomUsageDataDto(
    int TotalOperatingRooms,
    int ActiveOperatingRooms,
    int TotalReservations,
    IReadOnlyDictionary<string, int> ByStatus,
    double ConfirmedHours,
    double PendingHours,
    IReadOnlyList<OperatingRoomUsageByRoomDto> ByRoom);

public sealed record OperatingRoomUsageKpiEnvelopeDto(
    string KpiKey,
    string Status,
    OperatingRoomUsageDataDto Data,
    string EvaluatedAtGmt6,
    string? PeriodStartGmt6,
    string? PeriodEndGmt6);

public sealed class GetClinicOperatingRoomMetricsUseCase(
    IFacilityRepository facilityRepository,
    ITenantAccessStatePort tenantAccessStatePort,
    IClockPort clock)
{
    private const double OperationalHoursPerDay = 12.0;
    private const int DefaultCapacityDays = 30;

    public async Task<Result<OperatingRoomUsageKpiEnvelopeDto>> ExecuteAsync(
        AgendaActorContext actor,
        string? fromDateGmt6 = null,
        string? toDateGmt6 = null,
        CancellationToken cancellationToken = default)
    {
        if (actor.Role != OrgRole.ADMIN_CLINICA)
        {
            return Result.Failure<OperatingRoomUsageKpiEnvelopeDto>(new DomainError(
                "FORBIDDEN_METRICS_ROLE",
                "Solo AdminClinica puede consultar el reporte de uso de quirofanos.",
                403));
        }

        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor, requireWriteRole: false, tenantAccessStatePort, cancellationToken);
        if (tenantCheck.IsFailure)
        {
            return Result.Failure<OperatingRoomUsageKpiEnvelopeDto>(tenantCheck.Error);
        }

        var dateFilter = AgendaUseCaseGuards.ParseDateRangeFilter(fromDateGmt6, toDateGmt6);
        if (dateFilter.IsFailure)
        {
            return Result.Failure<OperatingRoomUsageKpiEnvelopeDto>(dateFilter.Error);
        }

        var rooms = await facilityRepository.ListOperatingRoomsAsync(
            tenantCheck.Value, includeInactive: true, cancellationToken);

        var reservations = await facilityRepository.ListOperatingRoomReservationsAsync(
            tenantCheck.Value,
            fromUtc: dateFilter.Value.FromUtc,
            toExclusiveUtc: dateFilter.Value.ToExclusiveUtc,
            cancellationToken: cancellationToken);

        var byStatus = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var status in Enum.GetValues<OperatingRoomReservationStatus>())
        {
            byStatus[status.ToString()] = 0;
        }

        foreach (var res in reservations)
        {
            var key = res.Status.ToString();
            byStatus[key] = byStatus.GetValueOrDefault(key) + 1;
        }

        var capacityDays = ComputeCapacityDays(dateFilter.Value);
        var capacityHoursPerRoom = Math.Max(1.0, capacityDays * OperationalHoursPerDay);

        var confirmedHoursTotal = Math.Round(
            reservations
                .Where(r => r.Status is OperatingRoomReservationStatus.CONFIRMADA or OperatingRoomReservationStatus.COMPLETADA)
                .Sum(r => r.DurationMinutes) / 60.0,
            2);

        var pendingHoursTotal = Math.Round(
            reservations
                .Where(r => r.Status == OperatingRoomReservationStatus.PENDIENTE_CONFIRMACION)
                .Sum(r => r.DurationMinutes) / 60.0,
            2);

        var byRoom = new List<OperatingRoomUsageByRoomDto>(rooms.Count);
        foreach (var room in rooms.OrderBy(r => r.Code, StringComparer.OrdinalIgnoreCase))
        {
            var roomRes = reservations.Where(r => r.OperatingRoomId == room.Id).ToList();
            var confirmedCount = roomRes.Count(r => r.Status == OperatingRoomReservationStatus.CONFIRMADA);
            var completedCount = roomRes.Count(r => r.Status == OperatingRoomReservationStatus.COMPLETADA);
            var pendingCount = roomRes.Count(r => r.Status == OperatingRoomReservationStatus.PENDIENTE_CONFIRMACION);
            var rejectedCount = roomRes.Count(r => r.Status == OperatingRoomReservationStatus.RECHAZADA);
            var cancelledCount = roomRes.Count(r => r.Status == OperatingRoomReservationStatus.CANCELADA);

            var roomConfirmedHours = Math.Round(
                roomRes
                    .Where(r => r.Status is OperatingRoomReservationStatus.CONFIRMADA or OperatingRoomReservationStatus.COMPLETADA)
                    .Sum(r => r.DurationMinutes) / 60.0,
                2);

            var utilizationPct = Math.Min(100.0, Math.Round(roomConfirmedHours / capacityHoursPerRoom * 100.0, 1));

            byRoom.Add(new OperatingRoomUsageByRoomDto(
                room.Id,
                room.Code,
                room.Name,
                room.Active,
                roomRes.Count,
                confirmedCount,
                completedCount,
                pendingCount,
                rejectedCount,
                cancelledCount,
                roomConfirmedHours,
                utilizationPct));
        }

        return Result.Success(new OperatingRoomUsageKpiEnvelopeDto(
            "OPERATING_ROOM_USAGE",
            "AVAILABLE",
            new OperatingRoomUsageDataDto(
                rooms.Count,
                rooms.Count(r => r.Active),
                reservations.Count,
                byStatus,
                confirmedHoursTotal,
                pendingHoursTotal,
                byRoom),
            Gmt6Clock.FormatIsoGmt6(clock.UtcNow),
            dateFilter.Value.NormalizedFromDateGmt6,
            dateFilter.Value.NormalizedToDateGmt6));
    }

    private static int ComputeCapacityDays(ParsedGmt6DateFilter filter)
    {
        if (filter.FromUtc is DateTimeOffset fromUtc && filter.ToExclusiveUtc is DateTimeOffset toExclUtc)
        {
            var days = (int)Math.Ceiling((toExclUtc - fromUtc).TotalDays);
            return Math.Max(1, days);
        }

        return DefaultCapacityDays;
    }
}
