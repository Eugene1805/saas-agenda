using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Saas.Agenda.Domain.Common;

namespace Saas.Agenda.IntegrationTests;

public sealed class MultiTenantIsolationIntegrationTests(MultiPostgresFixture fixture)
    : IClassFixture<MultiPostgresFixture>
{
    [Fact]
    public async Task SameSpecialistAndSlotAcrossTwoClinics_UsesSeparatePostgresInstances_AndAggregatesPlatformMetrics()
    {
        await using var factory = fixture.CreateFactory();
        var client = factory.CreateDefaultClient();

        var adminAToken = SignJwt(MultiPostgresFixture.AdminAId, MultiPostgresFixture.ClinicAId, "ADMIN_CLINICA", "Admin Alfa", "admin@alfa.demo");
        var adminBToken = SignJwt(MultiPostgresFixture.AdminBId, MultiPostgresFixture.ClinicBId, "ADMIN_CLINICA", "Admin Beta", "admin@beta.demo");
        var specialistAToken = SignJwt(MultiPostgresFixture.SharedSpecialistId, MultiPostgresFixture.ClinicAId, "ESPECIALISTA", "Dra. Alfa Especialista", "esp@alfa.demo");
        var auxAToken = SignJwt(Guid.Parse("20000000-0000-0000-0000-000000000a02"), MultiPostgresFixture.ClinicAId, "AUXILIAR", "Aux Alfa", "aux@alfa.demo");
        var auxBToken = SignJwt(Guid.Parse("20000000-0000-0000-0000-000000000b02"), MultiPostgresFixture.ClinicBId, "AUXILIAR", "Aux Beta", "aux@beta.demo");
        var superAdminToken = SignJwt(MultiPostgresFixture.SuperAdminId, null, "SUPER_ADMIN", "Operador SaaS", "super@vital.demo");

        // 1. Configurar horario base de lunes en ambas clínicas por separado.
        await SendAsync(
            client,
            HttpMethod.Put,
            "/v1/schedules/clinic",
            adminAToken,
            new { slots = new[] { new { dayOfWeek = "MONDAY", startTime = "08:00", endTime = "18:00" } } });

        await SendAsync(
            client,
            HttpMethod.Put,
            "/v1/schedules/clinic",
            adminBToken,
            new { slots = new[] { new { dayOfWeek = "MONDAY", startTime = "08:00", endTime = "18:00" } } });

        // 2. Definir horario propio en Alfa sin alterar Beta (Beta conserva respaldo de clínica).
        await SendAsync(
            client,
            HttpMethod.Put,
            $"/v1/schedules/specialists/{MultiPostgresFixture.SharedSpecialistId}",
            specialistAToken,
            new
            {
                useClinicFallback = false,
                slots = new[] { new { dayOfWeek = "MONDAY", startTime = "09:00", endTime = "14:00" } },
            });

        using (var specSchedBJson = await SendAndReadJsonAsync(
                   client,
                   HttpMethod.Get,
                   $"/v1/schedules/specialists/{MultiPostgresFixture.SharedSpecialistId}",
                   adminBToken))
        {
            Assert.True(specSchedBJson.RootElement.GetProperty("useClinicFallback").GetBoolean());
        }

        // 3. Próximo lunes futuro en GMT-6.
        var todayGmt6 = Gmt6Clock.TodayGmt6(DateTimeOffset.UtcNow);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)todayGmt6.DayOfWeek + 7) % 7;
        if (daysUntilMonday == 0)
        {
            daysUntilMonday = 7;
        }

        var mondayStr = Gmt6Clock.FormatDateGmt6(todayGmt6.AddDays(daysUntilMonday));
        var startSlot = $"{mondayStr}T10:00:00-06:00";
        var overlapSlot = $"{mondayStr}T10:15:00-06:00";

        // 4. Agendar cita en Clínica Alfa; empalme en Alfa falla con 409, pero mismo horario y especialista en Beta sí pasa (BD separada).
        string aptAId;
        using (var aptAJson = await SendAndReadJsonAsync(
                   client,
                   HttpMethod.Post,
                   "/v1/appointments",
                   auxAToken,
                   new
                   {
                       patientId = MultiPostgresFixture.PatAId,
                       specialistId = MultiPostgresFixture.SharedSpecialistId,
                       scheduledStartGmt6 = startSlot,
                       durationMinutes = 30,
                       reason = "Valoración inicial Alfa",
                   },
                   HttpStatusCode.Created))
        {
            aptAId = aptAJson.RootElement.GetProperty("id").GetString()!;
        }

        using (var overlapReq = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments"))
        {
            overlapReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auxAToken);
            overlapReq.Content = JsonContent.Create(new
            {
                patientId = MultiPostgresFixture.PatAId,
                specialistId = MultiPostgresFixture.SharedSpecialistId,
                scheduledStartGmt6 = overlapSlot,
                durationMinutes = 30,
                reason = "Empalme dentro de Alfa",
            });
            var overlapResp = await client.SendAsync(overlapReq);
            Assert.Equal(HttpStatusCode.Conflict, overlapResp.StatusCode);
        }

        string aptBId;
        using (var aptBJson = await SendAndReadJsonAsync(
                   client,
                   HttpMethod.Post,
                   "/v1/appointments",
                   auxBToken,
                   new
                   {
                       patientId = MultiPostgresFixture.PatBId,
                       specialistId = MultiPostgresFixture.SharedSpecialistId,
                       scheduledStartGmt6 = startSlot,
                       durationMinutes = 30,
                       reason = "Valoración paralela Beta",
                   },
                   HttpStatusCode.Created))
        {
            aptBId = aptBJson.RootElement.GetProperty("id").GetString()!;
        }

        Assert.NotEqual(aptAId, aptBId);

        // 5. Acceso cruzado por UUID recibe 404 porque viven en PostgreSQL físicos distintos.
        using (var crossReq = new HttpRequestMessage(HttpMethod.Get, $"/v1/appointments/{aptAId}"))
        {
            crossReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminBToken);
            var crossResp = await client.SendAsync(crossReq);
            Assert.Equal(HttpStatusCode.NotFound, crossResp.StatusCode);
        }

        // 6. Métrica clínica consulta solo su BD; métrica plataforma agrega todas las BD configuradas (Alfa + Beta = 2).
        using (var clinicMetricA = await SendAndReadJsonAsync(client, HttpMethod.Get, "/v1/metrics/clinic/activity", adminAToken))
        using (var clinicMetricB = await SendAndReadJsonAsync(client, HttpMethod.Get, "/v1/metrics/clinic/activity", adminBToken))
        using (var platformMetric = await SendAndReadJsonAsync(client, HttpMethod.Get, "/v1/metrics/platform/activity", superAdminToken))
        {
            Assert.Equal(1, clinicMetricA.RootElement.GetProperty("data").GetProperty("total").GetInt32());
            Assert.Equal(1, clinicMetricB.RootElement.GetProperty("data").GetProperty("total").GetInt32());
            Assert.Equal("AVAILABLE", platformMetric.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, platformMetric.RootElement.GetProperty("data").GetProperty("total").GetInt32());
        }

        // 7. Conteos SQL directos por instancia PostgreSQL.
        Assert.Equal(1L, await CountSqlAsync(fixture.TenantADbConnectionString, "SELECT COUNT(*) FROM agenda.appointments;"));
        Assert.Equal(1L, await CountSqlAsync(fixture.TenantADbConnectionString, "SELECT COUNT(*) FROM agenda.specialist_schedules;"));
        Assert.Equal(0L, await CountSqlAsync(fixture.TenantADbConnectionString, $"SELECT COUNT(*) FROM agenda.appointments WHERE tenant_id <> '{MultiPostgresFixture.ClinicAId}';"));

        Assert.Equal(1L, await CountSqlAsync(fixture.TenantBDbConnectionString, "SELECT COUNT(*) FROM agenda.appointments;"));
        Assert.Equal(0L, await CountSqlAsync(fixture.TenantBDbConnectionString, "SELECT COUNT(*) FROM agenda.specialist_schedules;"));
        Assert.Equal(0L, await CountSqlAsync(fixture.TenantBDbConnectionString, $"SELECT COUNT(*) FROM agenda.appointments WHERE tenant_id <> '{MultiPostgresFixture.ClinicBId}';"));
    }

    [Fact]
    public async Task UnconfiguredTenantDatabase_FailsClosedWith503()
    {
        await using var factory = fixture.CreateFactory();
        var client = factory.CreateDefaultClient();

        var unconfiguredToken = SignJwt(
            MultiPostgresFixture.AdminUnconfiguredId,
            MultiPostgresFixture.ClinicUnconfiguredId,
            "ADMIN_CLINICA",
            "Admin Sin BD",
            "admin@sinbd.demo");

        using var req = new HttpRequestMessage(HttpMethod.Get, "/v1/appointments");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unconfiguredToken);
        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
        using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("TENANT_DATABASE_NOT_CONFIGURED", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task JwtRs256Validation_EnforcesIdentitySec01Contract()
    {
        await using var factory = fixture.CreateFactory();
        var client = factory.CreateDefaultClient();
        var validToken = SignJwt(
            MultiPostgresFixture.AdminAId,
            MultiPostgresFixture.ClinicAId,
            "ADMIN_CLINICA",
            "Admin Alfa",
            "admin@alfa.demo");

        // 1. HS256 (alg confusion con clave pública) rechazado con 401.
        var algConfusion = SignHs256(MultiPostgresFixture.AdminAId, MultiPostgresFixture.ClinicAId, "ADMIN_CLINICA", MultiPostgresFixture.JwtPublicKeyPem);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatusAsync(client, "/v1/appointments", algConfusion));

        // 2. alg: none rechazado con 401.
        var parts = validToken.Split('.');
        var noneHeader = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatusAsync(client, "/v1/appointments", $"{noneHeader}.{parts[1]}."));

        // 3. Otra clave RSA-2048 rechazada con 401.
        using var otherRsa = System.Security.Cryptography.RSA.Create(2048);
        var otherKeyToken = SignJwt(
            MultiPostgresFixture.AdminAId,
            MultiPostgresFixture.ClinicAId,
            "ADMIN_CLINICA",
            "Admin Alfa",
            "admin@alfa.demo",
            customPrivatePem: otherRsa.ExportPkcs8PrivateKeyPem());
        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatusAsync(client, "/v1/appointments", otherKeyToken));

        // 4. Token RS256 expirado rechazado con 401.
        var expiredToken = SignJwt(
            MultiPostgresFixture.AdminAId,
            MultiPostgresFixture.ClinicAId,
            "ADMIN_CLINICA",
            "Admin Alfa",
            "admin@alfa.demo",
            issuedAtUtc: DateTime.UtcNow.AddMinutes(-20));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatusAsync(client, "/v1/appointments", expiredToken));

        // 5. SUPER_ADMIN con tenant_id rechazado con 401.
        var superWithTenant = SignJwt(
            MultiPostgresFixture.SuperAdminId,
            MultiPostgresFixture.ClinicAId,
            "SUPER_ADMIN",
            "Operador SaaS",
            "super@vital.demo");
        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatusAsync(client, "/v1/metrics/platform/activity", superWithTenant));

        // 6. Rol clínico sin tenant_id rechazado con 401.
        var clinicWithoutTenant = SignJwt(
            MultiPostgresFixture.AdminAId,
            null,
            "ADMIN_CLINICA",
            "Admin Alfa",
            "admin@alfa.demo");
        Assert.Equal(HttpStatusCode.Unauthorized, await GetStatusAsync(client, "/v1/appointments", clinicWithoutTenant));
    }

    private static string SignJwt(
        Guid accountId,
        Guid? tenantId,
        string role,
        string fullName,
        string email,
        string? customPrivatePem = null,
        DateTime? issuedAtUtc = null)
    {
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(customPrivatePem ?? MultiPostgresFixture.JwtPrivateKeyPem);
        var creds = new SigningCredentials(
            new RsaSecurityKey(rsa.ExportParameters(true)),
            SecurityAlgorithms.RsaSha256);
        var now = issuedAtUtc ?? DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new("sub", accountId.ToString()),
            new("role", role),
            new("full_name", fullName),
            new("email", email),
        };
        if (tenantId is Guid tid)
        {
            claims.Add(new Claim("tenant_id", tid.ToString()));
        }

        var token = new JwtSecurityToken(
            issuer: "saas-identity",
            audience: "vital-saas",
            claims: claims,
            notBefore: now.AddSeconds(-5),
            expires: now.AddMinutes(15),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string SignHs256(Guid accountId, Guid? tenantId, string role, string secret)
    {
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var claims = new List<Claim> { new("sub", accountId.ToString()), new("role", role) };
        if (tenantId is Guid tid)
        {
            claims.Add(new Claim("tenant_id", tid.ToString()));
        }

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "saas-identity",
            audience: "vital-saas",
            claims: claims,
            notBefore: now.AddSeconds(-5),
            expires: now.AddMinutes(15),
            signingCredentials: creds));
    }

    private static async Task<HttpStatusCode> GetStatusAsync(HttpClient client, string url, string bearerToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        var resp = await client.SendAsync(req);
        return resp.StatusCode;
    }

    private static async Task SendAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string bearerToken,
        object? payload = null)
    {
        using var doc = await SendAndReadJsonAsync(client, method, url, bearerToken, payload);
    }

    private static async Task<JsonDocument> SendAndReadJsonAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string bearerToken,
        object? payload = null,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        if (payload is not null)
        {
            req.Content = JsonContent.Create(payload);
        }

        var resp = await client.SendAsync(req);
        var raw = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.StatusCode == expectedStatus, $"{method} {url} returned {(int)resp.StatusCode} instead of {(int)expectedStatus}: {raw}");
        return JsonDocument.Parse(raw);
    }

    private static async Task<long> CountSqlAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var scalar = await cmd.ExecuteScalarAsync();
        return Convert.ToInt64(scalar);
    }
}
