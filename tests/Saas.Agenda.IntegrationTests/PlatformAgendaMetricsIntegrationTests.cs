using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Saas.Agenda.Application.UseCases.Metrics;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Infrastructure.Persistence.Tenancy;

namespace Saas.Agenda.IntegrationTests;

public sealed class PlatformAgendaMetricsIntegrationTests(MultiPostgresFixture fixture)
    : IClassFixture<MultiPostgresFixture>
{
    private sealed class ExtraTenantConnectionResolver(
        ITenantConnectionResolver inner,
        Guid extraTenantId) : ITenantConnectionResolver
    {
        public bool IncludeExtra { get; set; }

        public bool TryResolveConnectionString(Guid tenantId, out string connectionString) =>
            inner.TryResolveConnectionString(tenantId, out connectionString);

        public IReadOnlyCollection<Guid> ListConfiguredTenantIds()
        {
            var baseIds = inner.ListConfiguredTenantIds();
            return IncludeExtra ? [.. baseIds, extraTenantId] : baseIds;
        }
    }

    private static string MintJwt(Guid sub, string role, Guid? tenantId)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(MultiPostgresFixture.JwtPrivateKeyPem);
        var credentials = new SigningCredentials(
            new RsaSecurityKey(rsa.ExportParameters(true)),
            SecurityAlgorithms.RsaSha256);

        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, sub.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("role", role),
        };
        if (tenantId is Guid tid)
        {
            claims.Add(new Claim("tenant_id", tid.ToString()));
        }

        var token = new JwtSecurityToken(
            issuer: "saas-identity",
            audience: "vital-saas",
            claims: claims,
            notBefore: now.AddMinutes(-1),
            expires: now.AddMinutes(10),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<JsonDocument> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string token,
        object? payload = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (payload is not null)
        {
            req.Content = JsonContent.Create(payload);
        }

        var resp = await client.SendAsync(req);
        Assert.True(resp.IsSuccessStatusCode, $"Expected 2xx for {method} {url}, got {resp.StatusCode}");
        return await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
    }

    [Fact]
    public async Task PlatformAndClinicActivityMetrics_AggregateByTenantWithZeroClinicGmt6BoundsAndOpenApi()
    {
        await using var factory = fixture.CreateFactory().WithWebHostBuilder(b =>
            b.UseSetting("OpenApi:Enabled", "true"));
        var client = factory.CreateDefaultClient();

        var superToken = MintJwt(MultiPostgresFixture.SuperAdminId, "SUPER_ADMIN", null);
        var adminAToken = MintJwt(MultiPostgresFixture.AdminAId, "ADMIN_CLINICA", MultiPostgresFixture.ClinicAId);
        var specialistAToken = MintJwt(MultiPostgresFixture.SharedSpecialistId, "ESPECIALISTA", MultiPostgresFixture.ClinicAId);
        var specialistBToken = MintJwt(MultiPostgresFixture.SharedSpecialistId, "ESPECIALISTA", MultiPostgresFixture.ClinicBId);
        var auxAToken = MintJwt(Guid.Parse("20000000-0000-0000-0000-000000000a02"), "AUXILIAR", MultiPostgresFixture.ClinicAId);
        var auxBToken = MintJwt(Guid.Parse("20000000-0000-0000-0000-000000000b02"), "AUXILIAR", MultiPostgresFixture.ClinicBId);

        // Configure schedules for ClinicA and ClinicB on Mondays (and ClinicB uses fallback or same Monday)
        using (await SendJsonAsync(client, HttpMethod.Put, $"/v1/schedules/specialists/{MultiPostgresFixture.SharedSpecialistId}", specialistAToken, new
        {
            useClinicFallback = false,
            slots = new[] { new { dayOfWeek = "MONDAY", startTime = "08:00", endTime = "18:00" } },
        })) { }
        using (await SendJsonAsync(client, HttpMethod.Put, $"/v1/schedules/specialists/{MultiPostgresFixture.SharedSpecialistId}", specialistBToken, new
        {
            useClinicFallback = false,
            slots = new[] { new { dayOfWeek = "MONDAY", startTime = "08:00", endTime = "18:00" } },
        })) { }

        var todayGmt6 = Gmt6Clock.TodayGmt6(DateTimeOffset.UtcNow);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)todayGmt6.DayOfWeek + 7) % 7;
        if (daysUntilMonday == 0)
        {
            daysUntilMonday = 7;
        }

        var monday1 = todayGmt6.AddDays(daysUntilMonday);
        var monday2 = monday1.AddDays(7);
        var monday1Str = Gmt6Clock.FormatDateGmt6(monday1);
        var monday2Str = Gmt6Clock.FormatDateGmt6(monday2);

        // Create 2 appointments in ClinicA on monday1 and confirm one
        string aptA1Id;
        using (var createdA1 = await SendJsonAsync(client, HttpMethod.Post, "/v1/appointments", auxAToken, new
        {
            patientId = MultiPostgresFixture.PatAId,
            specialistId = MultiPostgresFixture.SharedSpecialistId,
            scheduledStartGmt6 = $"{monday1Str}T09:00:00-06:00",
            durationMinutes = 30,
            reason = "Control A1",
        }))
        {
            aptA1Id = createdA1.RootElement.GetProperty("id").GetString()!;
        }

        using (await SendJsonAsync(client, HttpMethod.Patch, $"/v1/appointments/{aptA1Id}/status", auxAToken, new { nextStatus = "CONFIRMADA" })) { }

        using (await SendJsonAsync(client, HttpMethod.Post, "/v1/appointments", auxAToken, new
        {
            patientId = MultiPostgresFixture.PatAId,
            specialistId = MultiPostgresFixture.SharedSpecialistId,
            scheduledStartGmt6 = $"{monday1Str}T10:00:00-06:00",
            durationMinutes = 30,
            reason = "Control A2",
        })) { }

        // Create 1 appointment in ClinicB on monday2
        using (await SendJsonAsync(client, HttpMethod.Post, "/v1/appointments", auxBToken, new
        {
            patientId = MultiPostgresFixture.PatBId,
            specialistId = MultiPostgresFixture.SharedSpecialistId,
            scheduledStartGmt6 = $"{monday2Str}T09:00:00-06:00",
            durationMinutes = 30,
            reason = "Control B1",
        })) { }

        // 1. Platform metric without period -> 3 total (2 in A, 1 in B)
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/v1/metrics/platform/activity"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

            var payload = await resp.Content.ReadFromJsonAsync<PlatformKpiEnvelopeDto>();
            Assert.NotNull(payload);
            Assert.Equal("APPOINTMENT_ACTIVITY", payload.KpiKey);
            Assert.Equal("AVAILABLE", payload.Status);
            Assert.NotNull(payload.Data);
            Assert.Equal(3, payload.Data.Total);
            Assert.Equal(2, payload.Data.ByStatus["PROGRAMADA"]);
            Assert.Equal(1, payload.Data.ByStatus["CONFIRMADA"]);
            Assert.Equal(2, payload.Data.ByTenant.Count);

            var entryA = payload.Data.ByTenant.Single(t => t.TenantId == MultiPostgresFixture.ClinicAId);
            var entryB = payload.Data.ByTenant.Single(t => t.TenantId == MultiPostgresFixture.ClinicBId);
            Assert.Equal(2, entryA.Total);
            Assert.Equal(1, entryA.ByStatus["CONFIRMADA"]);
            Assert.Equal(1, entryA.ByStatus["PROGRAMADA"]);
            Assert.Equal(1, entryB.Total);
            Assert.Equal(1, entryB.ByStatus["PROGRAMADA"]);
            Assert.Equal(payload.Data.Total, payload.Data.ByTenant.Sum(t => t.Total));
            Assert.Equal(2, payload.Coverage.CoveredTenantCount);
            Assert.Empty(payload.Coverage.UnavailableTenantIds);
        }

        // 2. Platform metric filtered to monday1 -> ClinicB appears with 0 real
        using (var req = new HttpRequestMessage(HttpMethod.Get, $"/v1/metrics/platform/activity?fromDateGmt6={monday1Str}&toDateGmt6={monday1Str}"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

            var payload = await resp.Content.ReadFromJsonAsync<PlatformKpiEnvelopeDto>();
            Assert.NotNull(payload?.Data);
            Assert.Equal(2, payload.Data.Total);
            var entryB = payload.Data.ByTenant.Single(t => t.TenantId == MultiPostgresFixture.ClinicBId);
            Assert.Equal(0, entryB.Total);
            Assert.Equal(6, entryB.ByStatus.Count);
        }

        // 3. Clinic endpoint compatibility preserved
        using (var clinicDoc = await SendJsonAsync(client, HttpMethod.Get, "/v1/metrics/clinic/activity", adminAToken))
        {
            Assert.Equal("AGENDA_ACTIVITY", clinicDoc.RootElement.GetProperty("kpiKey").GetString());
            Assert.Equal(2, clinicDoc.RootElement.GetProperty("data").GetProperty("total").GetInt32());
        }

        // 4. Clinical role denied on platform endpoint
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/v1/metrics/platform/activity"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminAToken);
            var resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        // 5. OpenAPI runtime schema verification (status, nullable data, byTenant, coverage, reason)
        var openApi = await client.GetStringAsync("/openapi/v1.json");
        using var openApiDoc = JsonDocument.Parse(openApi);
        var platformOp = openApiDoc.RootElement
            .GetProperty("paths")
            .GetProperty("/v1/metrics/platform/activity")
            .GetProperty("get");
        var schemaRef = platformOp
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("content")
            .GetProperty("application/json")
            .GetProperty("schema")
            .GetProperty("$ref")
            .GetString()!;
        var envelopeSchemaName = schemaRef.Split('/').Last();
        var schemas = openApiDoc.RootElement.GetProperty("components").GetProperty("schemas");
        var envelopeProps = schemas.GetProperty(envelopeSchemaName).GetProperty("properties");

        Assert.True(envelopeProps.TryGetProperty("status", out _));
        Assert.True(envelopeProps.TryGetProperty("reason", out _));
        Assert.True(envelopeProps.TryGetProperty("coverage", out var coverageProp));
        Assert.True(envelopeProps.TryGetProperty("data", out var dataProp));

        var dataAllowsNull =
            (dataProp.TryGetProperty("nullable", out var nul) && nul.GetBoolean()) ||
            (dataProp.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.Array && tp.EnumerateArray().Any(e => e.GetString() == "null")) ||
            (dataProp.TryGetProperty("anyOf", out var anyOf) && anyOf.EnumerateArray().Any(e => e.TryGetProperty("type", out var t) && t.GetString() == "null")) ||
            (dataProp.TryGetProperty("oneOf", out var oneOf) && oneOf.EnumerateArray().Any(e => e.TryGetProperty("type", out var t) && t.GetString() == "null"));
        Assert.True(dataAllowsNull, $"Expected nullable data in OpenAPI schema, got: {dataProp}");

        Assert.Contains("byTenant", openApi, StringComparison.Ordinal);
        Assert.Contains("coveredTenantIds", openApi, StringComparison.Ordinal);
        Assert.Contains("unavailableTenantIds", openApi, StringComparison.Ordinal);
        Assert.Contains("isAuthoritativeGlobal", openApi, StringComparison.Ordinal);
        Assert.True(coverageProp.ValueKind == JsonValueKind.Object);
    }

    [Fact]
    public async Task PlatformActivityMetric_UnavailableTenantDatabase_ReturnsUnavailableWithExplicitCoverage()
    {
        ExtraTenantConnectionResolver? wrapper = null;

        await using var factory = fixture.CreateFactory().WithWebHostBuilder(b =>
            b.ConfigureTestServices(services =>
            {
                var descriptor = services.Single(d => d.ServiceType == typeof(ITenantConnectionResolver));
                services.Remove(descriptor);
                services.AddSingleton<ITenantConnectionResolver>(sp =>
                {
                    var inner = ActivatorUtilities.CreateInstance<TenantConnectionResolver>(sp);
                    wrapper = new ExtraTenantConnectionResolver(inner, MultiPostgresFixture.ClinicUnconfiguredId);
                    return wrapper;
                });
            }));

        var client = factory.CreateDefaultClient();
        Assert.NotNull(wrapper);
        wrapper.IncludeExtra = true;

        var superToken = MintJwt(MultiPostgresFixture.SuperAdminId, "SUPER_ADMIN", null);
        using var req = new HttpRequestMessage(HttpMethod.Get, "/v1/metrics/platform/activity");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var payload = await resp.Content.ReadFromJsonAsync<PlatformKpiEnvelopeDto>();
        Assert.NotNull(payload);
        Assert.Equal("UNAVAILABLE", payload.Status);
        Assert.Null(payload.Data);
        Assert.Equal("ONE_OR_MORE_TENANT_DATABASES_UNAVAILABLE", payload.Reason);
        Assert.Equal(3, payload.Coverage.ConfiguredTenantCount);
        Assert.Equal(2, payload.Coverage.CoveredTenantCount);
        Assert.Contains(MultiPostgresFixture.ClinicUnconfiguredId, payload.Coverage.UnavailableTenantIds);
    }
}
