using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Metrics;

public sealed record AppointmentActivityDataDto(
    int Total,
    IReadOnlyDictionary<string, int> ByStatus);

public sealed record KpiEnvelopeDto(
    string KpiKey,
    string Status,
    AppointmentActivityDataDto Data,
    string EvaluatedAtGmt6,
    string? PeriodStartGmt6,
    string? PeriodEndGmt6);

public sealed record TenantAppointmentActivityDto(
    Guid TenantId,
    int Total,
    IReadOnlyDictionary<string, int> ByStatus);

public sealed record PlatformAppointmentActivityDataDto(
    int Total,
    IReadOnlyDictionary<string, int> ByStatus,
    IReadOnlyList<TenantAppointmentActivityDto> ByTenant);

public sealed record TenantCoverageDto(
    string Source,
    bool IsAuthoritativeGlobal,
    int ConfiguredTenantCount,
    int CoveredTenantCount,
    IReadOnlyList<Guid> CoveredTenantIds,
    IReadOnlyList<Guid> UnavailableTenantIds);

public sealed record PlatformKpiEnvelopeDto(
    string KpiKey,
    string Status,
    PlatformAppointmentActivityDataDto? Data,
    TenantCoverageDto Coverage,
    string EvaluatedAtGmt6,
    string? PeriodStartGmt6,
    string? PeriodEndGmt6,
    string? Reason);

internal static class MetricsBuilder
{
    public static KpiEnvelopeDto BuildEnvelope(
        string kpiKey,
        IReadOnlyDictionary<AppointmentStatus, int> counts,
        DateTimeOffset utcNow,
        string? periodStartGmt6,
        string? periodEndGmt6)
    {
        var (total, byStatus) = NormalizeCounts(counts);

        return new KpiEnvelopeDto(
            kpiKey,
            "AVAILABLE",
            new AppointmentActivityDataDto(total, byStatus),
            Gmt6Clock.FormatIsoGmt6(utcNow),
            periodStartGmt6,
            periodEndGmt6);
    }

    public static PlatformKpiEnvelopeDto BuildPlatformEnvelope(
        string kpiKey,
        PlatformAppointmentStatusCountsResult snapshot,
        DateTimeOffset utcNow,
        string? periodStartGmt6,
        string? periodEndGmt6)
    {
        var evaluatedAtGmt6 = Gmt6Clock.FormatIsoGmt6(utcNow);
        var coveredOrdered = snapshot.CoveredTenants
            .OrderBy(t => t.TenantId)
            .ToList();
        var unavailableIds = snapshot.UnavailableTenantIds
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        var coveredIds = coveredOrdered.Select(t => t.TenantId).ToList();
        var configuredCount = coveredIds.Count + unavailableIds.Count;

        var coverage = new TenantCoverageDto(
            "CONFIGURED_TENANT_DATABASES",
            IsAuthoritativeGlobal: false,
            ConfiguredTenantCount: configuredCount,
            CoveredTenantCount: coveredIds.Count,
            CoveredTenantIds: coveredIds,
            UnavailableTenantIds: unavailableIds);

        if (configuredCount == 0)
        {
            return new PlatformKpiEnvelopeDto(
                kpiKey,
                "UNAVAILABLE",
                Data: null,
                coverage,
                evaluatedAtGmt6,
                periodStartGmt6,
                periodEndGmt6,
                Reason: "NO_CONFIGURED_TENANT_DATABASES");
        }

        if (unavailableIds.Count > 0)
        {
            return new PlatformKpiEnvelopeDto(
                kpiKey,
                "UNAVAILABLE",
                Data: null,
                coverage,
                evaluatedAtGmt6,
                periodStartGmt6,
                periodEndGmt6,
                Reason: "ONE_OR_MORE_TENANT_DATABASES_UNAVAILABLE");
        }

        var globalCounts = new Dictionary<AppointmentStatus, int>();
        var byTenant = new List<TenantAppointmentActivityDto>(coveredOrdered.Count);

        foreach (var tenant in coveredOrdered)
        {
            var (tenantTotal, tenantByStatus) = NormalizeCounts(tenant.Counts);
            byTenant.Add(new TenantAppointmentActivityDto(tenant.TenantId, tenantTotal, tenantByStatus));

            foreach (var status in Enum.GetValues<AppointmentStatus>())
            {
                var count = tenant.Counts.TryGetValue(status, out var value) ? value : 0;
                globalCounts[status] = checked(globalCounts.GetValueOrDefault(status) + count);
            }
        }

        var (globalTotal, globalByStatus) = NormalizeCounts(globalCounts);

        return new PlatformKpiEnvelopeDto(
            kpiKey,
            "AVAILABLE",
            new PlatformAppointmentActivityDataDto(globalTotal, globalByStatus, byTenant),
            coverage,
            evaluatedAtGmt6,
            periodStartGmt6,
            periodEndGmt6,
            Reason: null);
    }

    private static (int Total, IReadOnlyDictionary<string, int> ByStatus) NormalizeCounts(
        IReadOnlyDictionary<AppointmentStatus, int> counts)
    {
        var byStatus = new Dictionary<string, int>(StringComparer.Ordinal);
        var total = 0;

        foreach (var status in Enum.GetValues<AppointmentStatus>())
        {
            var count = counts.TryGetValue(status, out var value) ? value : 0;
            byStatus[status.ToString()] = count;
            total = checked(total + count);
        }

        return (total, byStatus);
    }
}
