using Saas.Agenda.Application.UseCases.Metrics;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.UnitTests;

public sealed class MetricsUseCasesTests
{
    private readonly InMemoryAppointmentRepository _repo = new();
    private readonly StubTenantAccessStatePort _platform = new();
    private readonly FakeClock _clock = new(DateTimeOffset.Parse("2026-11-21T12:00:00-06:00"));

    [Fact]
    public async Task GetClinicAgendaMetrics_ReturnsAllSixStatusesAndFiltersGmt6Dates()
    {
        var (apt1, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            DateTimeOffset.Parse("2026-11-20T10:00:00-06:00").ToUniversalTime(),
            30,
            "Consulta 1",
            TestFixtures.AdminNorteId,
            "Admin",
            _clock.UtcNow);
        apt1.TransitionStatus(AppointmentStatus.CONFIRMADA, TestFixtures.AdminNorteId, "Admin", null, _clock.UtcNow);

        var (apt2, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0102Id,
            TestFixtures.SalazarNorteId,
            DateTimeOffset.Parse("2026-11-21T10:00:00-06:00").ToUniversalTime(),
            30,
            "Consulta 2",
            TestFixtures.AdminNorteId,
            "Admin",
            _clock.UtcNow);

        var (aptValle, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.ValleTenantId,
            TestFixtures.Pat0201ValleId,
            TestFixtures.MendozaValleId,
            DateTimeOffset.Parse("2026-11-20T11:00:00-06:00").ToUniversalTime(),
            30,
            "Valle",
            TestFixtures.AdminValleId,
            "Admin Valle",
            _clock.UtcNow);

        _repo.Items.AddRange([apt1, apt2, aptValle]);

        var sut = new GetClinicAgendaMetricsUseCase(_repo, _platform, _clock);

        var allNorte = await sut.ExecuteAsync(TestFixtures.AdminNorteActor);
        Assert.True(allNorte.IsSuccess);
        Assert.Equal("AGENDA_ACTIVITY", allNorte.Value.KpiKey);
        Assert.Equal("AVAILABLE", allNorte.Value.Status);
        Assert.Equal(2, allNorte.Value.Data.Total);
        Assert.Equal(6, allNorte.Value.Data.ByStatus.Count);
        Assert.Equal(1, allNorte.Value.Data.ByStatus["PROGRAMADA"]);
        Assert.Equal(1, allNorte.Value.Data.ByStatus["CONFIRMADA"]);
        Assert.Equal(0, allNorte.Value.Data.ByStatus["CANCELADA"]);

        var day20Only = await sut.ExecuteAsync(TestFixtures.AdminNorteActor, "2026-11-20", "2026-11-20");
        Assert.True(day20Only.IsSuccess);
        Assert.Equal(1, day20Only.Value.Data.Total);
        Assert.Equal(1, day20Only.Value.Data.ByStatus["CONFIRMADA"]);

        var forbiddenAux = await sut.ExecuteAsync(TestFixtures.AuxNorteActor);
        Assert.Equal(403, forbiddenAux.Error.HttpStatus);
        Assert.Equal("FORBIDDEN_METRICS_ROLE", forbiddenAux.Error.Code);
    }

    [Fact]
    public async Task GetPlatformAgendaMetrics_AggregatesAcrossTenantsOnlyForSuperAdmin()
    {
        var (aptNorte, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            DateTimeOffset.Parse("2026-11-20T10:00:00-06:00").ToUniversalTime(),
            30,
            "Norte",
            TestFixtures.AdminNorteId,
            "Admin",
            _clock.UtcNow);

        var (aptValle, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.ValleTenantId,
            TestFixtures.Pat0201ValleId,
            TestFixtures.MendozaValleId,
            DateTimeOffset.Parse("2026-11-20T11:00:00-06:00").ToUniversalTime(),
            30,
            "Valle",
            TestFixtures.AdminValleId,
            "Admin Valle",
            _clock.UtcNow);

        _repo.Items.AddRange([aptNorte, aptValle]);

        var sut = new GetPlatformAgendaMetricsUseCase(_repo, _clock);

        var result = await sut.ExecuteAsync(TestFixtures.SuperAdminActor);
        Assert.True(result.IsSuccess);
        Assert.Equal("APPOINTMENT_ACTIVITY", result.Value.KpiKey);
        Assert.NotNull(result.Value.Data);
        Assert.Equal(2, result.Value.Data.Total);
        Assert.Equal(2, result.Value.Data.ByStatus["PROGRAMADA"]);

        var deniedAdmin = await sut.ExecuteAsync(TestFixtures.AdminNorteActor);
        Assert.Equal(403, deniedAdmin.Error.HttpStatus);
        Assert.Equal("FORBIDDEN_METRICS_ROLE", deniedAdmin.Error.Code);
    }

    [Fact]
    public async Task GetPlatformAgendaMetrics_ReturnsByTenantBreakdownZeroClinicGmt6BoundsAndCoherence()
    {
        var zeroTenantId = Guid.Parse("10000000-0000-0000-0000-000000000099");
        _repo.ConfiguredTenantIds.AddRange([TestFixtures.ValleTenantId, zeroTenantId, TestFixtures.NorteTenantId]);

        var (aptNorte1, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            DateTimeOffset.Parse("2026-11-20T00:00:00-06:00").ToUniversalTime(), // exactly 06:00:00Z (included)
            30,
            "Inicio dia",
            TestFixtures.AdminNorteId,
            "Admin",
            _clock.UtcNow);
        aptNorte1.TransitionStatus(AppointmentStatus.COMPLETADA, TestFixtures.AdminNorteId, "Admin", null, _clock.UtcNow);

        var (aptNorteExcluded, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0102Id,
            TestFixtures.SalazarNorteId,
            DateTimeOffset.Parse("2026-11-21T00:00:00-06:00").ToUniversalTime(), // exact end exclusive bound (excluded)
            30,
            "Dia siguiente",
            TestFixtures.AdminNorteId,
            "Admin",
            _clock.UtcNow);

        var (aptValle, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.ValleTenantId,
            TestFixtures.Pat0201ValleId,
            TestFixtures.MendozaValleId,
            DateTimeOffset.Parse("2026-11-20T23:59:59-06:00").ToUniversalTime(),
            30,
            "Fin dia",
            TestFixtures.AdminValleId,
            "Admin Valle",
            _clock.UtcNow);
        aptValle.TransitionStatus(AppointmentStatus.CANCELADA, TestFixtures.AdminValleId, "Admin Valle", "Cancelada", _clock.UtcNow);

        _repo.Items.AddRange([aptNorte1, aptNorteExcluded, aptValle]);

        var sut = new GetPlatformAgendaMetricsUseCase(_repo, _clock);
        var result = await sut.ExecuteAsync(TestFixtures.SuperAdminActor, "2026-11-20", "2026-11-20");

        Assert.True(result.IsSuccess);
        Assert.Equal("AVAILABLE", result.Value.Status);
        Assert.Null(result.Value.Reason);
        Assert.NotNull(result.Value.Data);
        Assert.Equal(2, result.Value.Data.Total);
        Assert.Equal(1, result.Value.Data.ByStatus["COMPLETADA"]);
        Assert.Equal(1, result.Value.Data.ByStatus["CANCELADA"]);
        Assert.Equal(0, result.Value.Data.ByStatus["PROGRAMADA"]);

        Assert.Equal(3, result.Value.Data.ByTenant.Count);
        var norte = result.Value.Data.ByTenant.Single(t => t.TenantId == TestFixtures.NorteTenantId);
        var valle = result.Value.Data.ByTenant.Single(t => t.TenantId == TestFixtures.ValleTenantId);
        var zero = result.Value.Data.ByTenant.Single(t => t.TenantId == zeroTenantId);
        Assert.Equal(1, norte.Total);
        Assert.Equal(1, norte.ByStatus["COMPLETADA"]);
        Assert.Equal(1, valle.Total);
        Assert.Equal(1, valle.ByStatus["CANCELADA"]);
        Assert.Equal(0, zero.Total);
        Assert.Equal(6, zero.ByStatus.Count);
        Assert.Equal(result.Value.Data.Total, result.Value.Data.ByTenant.Sum(t => t.Total));

        Assert.Equal("CONFIGURED_TENANT_DATABASES", result.Value.Coverage.Source);
        Assert.False(result.Value.Coverage.IsAuthoritativeGlobal);
        Assert.Equal(3, result.Value.Coverage.ConfiguredTenantCount);
        Assert.Equal(3, result.Value.Coverage.CoveredTenantCount);
        Assert.Empty(result.Value.Coverage.UnavailableTenantIds);
    }

    [Fact]
    public async Task GetPlatformAgendaMetrics_UnavailableTenantDatabase_ReturnsUnavailableWithExplicitCoverage()
    {
        _repo.ConfiguredTenantIds.AddRange([TestFixtures.NorteTenantId, TestFixtures.ValleTenantId]);
        _repo.UnavailableTenantIds.Add(TestFixtures.ValleTenantId);

        var sut = new GetPlatformAgendaMetricsUseCase(_repo, _clock);
        var result = await sut.ExecuteAsync(TestFixtures.SuperAdminActor);

        Assert.True(result.IsSuccess);
        Assert.Equal("UNAVAILABLE", result.Value.Status);
        Assert.Null(result.Value.Data);
        Assert.Equal("ONE_OR_MORE_TENANT_DATABASES_UNAVAILABLE", result.Value.Reason);
        Assert.Equal(2, result.Value.Coverage.ConfiguredTenantCount);
        Assert.Equal(1, result.Value.Coverage.CoveredTenantCount);
        Assert.Equal([TestFixtures.NorteTenantId], result.Value.Coverage.CoveredTenantIds);
        Assert.Equal([TestFixtures.ValleTenantId], result.Value.Coverage.UnavailableTenantIds);
    }

    [Fact]
    public async Task GetPlatformAgendaMetrics_NoConfiguredTenants_ReturnsUnavailable()
    {
        var sut = new GetPlatformAgendaMetricsUseCase(_repo, _clock);
        var result = await sut.ExecuteAsync(TestFixtures.SuperAdminActor);

        Assert.True(result.IsSuccess);
        Assert.Equal("UNAVAILABLE", result.Value.Status);
        Assert.Null(result.Value.Data);
        Assert.Equal("NO_CONFIGURED_TENANT_DATABASES", result.Value.Reason);
        Assert.Equal(0, result.Value.Coverage.ConfiguredTenantCount);
    }
}
