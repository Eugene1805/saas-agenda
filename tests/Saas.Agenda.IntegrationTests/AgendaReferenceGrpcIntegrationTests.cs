using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Saas.Agenda.Api.Endpoints;
using Saas.Agenda.Api.Grpc;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Infrastructure;
using Saas.Agenda.Infrastructure.Persistence;
using Saas.Agenda.Infrastructure.Persistence.Tenancy;
using Saas.Agenda.Infrastructure.Security;
using Saas.Contracts.AgendaReference.V1;
using Saas.Contracts.TenantPreparation.V1;
using DomainAppointmentStatus = Saas.Agenda.Domain.ValueObjects.AppointmentStatus;
using ProtoAppointmentStatus = Saas.Contracts.AgendaReference.V1.AppointmentStatus;
using SysDirectory = System.IO.Directory;

namespace Saas.Agenda.IntegrationTests;

public sealed class AgendaReferenceGrpcIntegrationTests : IClassFixture<MultiPostgresFixture>
{
    private readonly MultiPostgresFixture _fixture;

    public AgendaReferenceGrpcIntegrationTests(MultiPostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AgendaReferenceGrpc_OverKestrelTlsWithPostgres17_EnforcesSecurityIsolationMappingAndPreservesHttp()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vital-ag-ref-tls-{Guid.NewGuid():N}");
        SysDirectory.CreateDirectory(tempDir);

        try
        {
            var (caCert, caKey) = TlsTestPkiHelper.CreateCertificateAuthority("CN=Vital Agenda Reference CA");
            using var _1 = caCert;
            using var _2 = caKey;

            var (srvCertPem, srvKeyPem) = TlsTestPkiHelper.CreateSignedServerCertificate(
                "localhost",
                caCert,
                caKey,
                ["localhost"],
                [IPAddress.Loopback]);

            var certPath = Path.Combine(tempDir, "agenda-grpc.crt");
            var privKeyPath = Path.Combine(tempDir, "agenda-grpc.key");
            var clinicalKeyPath = Path.Combine(tempDir, "clinical-consumer.key");
            TlsTestPkiHelper.WriteAsciiFile(certPath, srvCertPem);
            TlsTestPkiHelper.WriteAsciiFile(privKeyPath, srvKeyPem);

            var clinicalServiceKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            TlsTestPkiHelper.WriteAsciiFile(clinicalKeyPath, clinicalServiceKey);

            var platformKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var platformKeyPath = Path.Combine(tempDir, "platform-preparation-consumer.key");
            TlsTestPkiHelper.WriteAsciiFile(platformKeyPath, platformKey);

            var httpPort = TlsTestPkiHelper.AllocateFreeLoopbackPort();
            var grpcPort = TlsTestPkiHelper.AllocateFreeLoopbackPort();
            var unreachablePgPort = TlsTestPkiHelper.AllocateFreeLoopbackPort();
            var unreachableTenantId = Guid.Parse("10000000-0000-0000-0000-0000000000d4");

            var configValues = new Dictionary<string, string?>
            {
                ["Ports:Http"] = httpPort.ToString(),
                ["InternalGrpc:Enabled"] = "true",
                ["InternalGrpc:Port"] = grpcPort.ToString(),
                ["InternalGrpc:BindAddress"] = IPAddress.Loopback.ToString(),
                ["InternalGrpc:ServerCertificatePath"] = certPath,
                ["InternalGrpc:ServerPrivateKeyPath"] = privKeyPath,
                ["InternalGrpc:Consumers:Clinical:ServiceKeyFilePath"] = clinicalKeyPath,
                ["InternalGrpc:Consumers:Platform:ServiceKeyFilePath"] = platformKeyPath,
                [$"TenantDatabases:Connections:{MultiPostgresFixture.ClinicAId}"] = _fixture.TenantADbConnectionString,
                [$"TenantDatabases:Connections:{MultiPostgresFixture.ClinicBId}"] = _fixture.TenantBDbConnectionString,
                [$"TenantDatabases:Connections:{unreachableTenantId}"] =
                    $"Host=127.0.0.1;Port={unreachablePgPort};Database=agenda;Username=agenda_owner;Password=unused;Timeout=1;Command Timeout=1",
                ["Jwt:Issuer"] = "saas-identity",
                ["Jwt:Audience"] = "vital-saas",
                ["Jwt:PublicKeyPem"] = MultiPostgresFixture.JwtPublicKeyPem,
                ["Platform:Mode"] = "Local",
                ["Platform:Tenants:0:TenantId"] = MultiPostgresFixture.ClinicAId.ToString(),
                ["Platform:Tenants:0:Slug"] = "clinica-alfa",
                ["Platform:Tenants:0:Name"] = "Clínica Alfa",
                ["Platform:Tenants:0:State"] = "ACTIVA",
                ["Platform:Tenants:1:TenantId"] = MultiPostgresFixture.ClinicBId.ToString(),
                ["Platform:Tenants:1:Slug"] = "clinica-beta",
                ["Platform:Tenants:1:Name"] = "Clínica Beta",
                ["Platform:Tenants:1:State"] = "ACTIVA",
                ["Directory:Mode"] = "Local",
                ["AccessControl:Mode"] = "Local",
                ["SeedDemoData"] = "false",
                ["OpenApi:Enabled"] = "false",
            };

            await using var hostApp = await StartAgendaHostAsync(configValues);
            await VerifyPreparationAsync(caCert, grpcPort, platformKey, clinicalServiceKey);
            await SeedAndVerifyAsync(
                hostApp,
                caCert,
                clinicalServiceKey,
                httpPort,
                grpcPort,
                unreachableTenantId);
        }
        finally
        {
            SysDirectory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AgendaHost_WithInternalGrpcDisabled_StartsCleanlyAndServesHttp()
    {
        var httpPort = TlsTestPkiHelper.AllocateFreeLoopbackPort();
        var configValues = new Dictionary<string, string?>
        {
            ["Ports:Http"] = httpPort.ToString(),
            ["InternalGrpc:Enabled"] = "false",
            [$"TenantDatabases:Connections:{MultiPostgresFixture.ClinicAId}"] = _fixture.TenantADbConnectionString,
            ["Jwt:Issuer"] = "saas-identity",
            ["Jwt:Audience"] = "vital-saas",
            ["Jwt:PublicKeyPem"] = MultiPostgresFixture.JwtPublicKeyPem,
            ["Platform:Mode"] = "Local",
            ["Directory:Mode"] = "Local",
            ["AccessControl:Mode"] = "Local",
        };

        await using var hostApp = await StartAgendaHostAsync(configValues);
        using var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        var liveResponse = await httpClient.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResponse.StatusCode);
    }

    private static async Task VerifyPreparationAsync(
        X509Certificate2 caCert, int grpcPort, string platformKey, string clinicalKey)
    {
        using var channel = CreateTrustedTlsChannel($"https://localhost:{grpcPort}", caCert);
        var client = new TenantPreparationService.TenantPreparationServiceClient(channel);
        var operation = Guid.NewGuid().ToString("D");
        var headers = new Metadata { { InternalGrpcOptions.HeaderName, platformKey } };
        var request = new EnsureTenantReadyRequest
        {
            TenantId = MultiPostgresFixture.ClinicAId.ToString("D"), OperationId = operation
        };

        var wrongConsumer = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.EnsureTenantReadyAsync(request, new Metadata { { InternalGrpcOptions.HeaderName, clinicalKey } }));
        Assert.Equal(StatusCode.PermissionDenied, wrongConsumer.StatusCode);

        var duplicates = new Metadata
        {
            { InternalGrpcOptions.HeaderName, platformKey },
            { InternalGrpcOptions.HeaderName, platformKey }
        };
        var duplicate = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.EnsureTenantReadyAsync(request, duplicates));
        Assert.Equal(StatusCode.Unauthenticated, duplicate.StatusCode);

        var results = await Task.WhenAll(
            client.EnsureTenantReadyAsync(request, headers).ResponseAsync,
            client.EnsureTenantReadyAsync(request, headers).ResponseAsync);
        Assert.Equal(results[0], results[1]);
        Assert.Equal(request.TenantId, results[0].TenantId);
        Assert.Equal(operation, results[0].OperationId);
        Assert.Equal("agenda", results[0].Service);
        Assert.True(results[0].TenantBound);
        Assert.False(string.IsNullOrWhiteSpace(results[0].MigrationVersion));

        var otherTenant = new EnsureTenantReadyRequest
        {
            TenantId = MultiPostgresFixture.ClinicBId.ToString("D"), OperationId = Guid.NewGuid().ToString("D")
        };
        var readyB = await client.EnsureTenantReadyAsync(otherTenant, headers);
        Assert.Equal(otherTenant.TenantId, readyB.TenantId);
        Assert.Equal(results[0].MigrationVersion, readyB.MigrationVersion);

        request.OperationId = Guid.NewGuid().ToString("D");
        var conflict = await Assert.ThrowsAsync<RpcException>(async () => await client.EnsureTenantReadyAsync(request, headers));
        Assert.Equal(StatusCode.FailedPrecondition, conflict.StatusCode);
    }

    private async Task SeedAndVerifyAsync(
        WebApplication hostApp,
        X509Certificate2 caCert,
        string clinicalServiceKey,
        int httpPort,
        int grpcPort,
        Guid unreachableTenantId)
    {
        var seededClinicA = new Dictionary<DomainAppointmentStatus, (Guid AppointmentId, Guid PatientId, Guid SpecialistId, DateTimeOffset UpdatedAtUtc)>();
        Guid clinicBAppointmentId;

        await using (var scope = hostApp.Services.CreateAsyncScope())
        {
            var migrator = scope.ServiceProvider.GetRequiredService<ITenantDatabaseMigratorPort>();
            await migrator.EnsureMigratedAsync(MultiPostgresFixture.ClinicAId);
            await migrator.EnsureMigratedAsync(MultiPostgresFixture.ClinicBId);

            var factory = scope.ServiceProvider.GetRequiredService<ITenantAgendaDbContextFactory>();
            var rawNow = DateTimeOffset.UtcNow;
            var now = new DateTimeOffset(rawNow.Ticks - (rawNow.Ticks % 10), TimeSpan.Zero);
            var offsetHours = 1;

            await using (var dbA = factory.CreateDbContext(MultiPostgresFixture.ClinicAId))
            {
                foreach (var status in Enum.GetValues<DomainAppointmentStatus>())
                {
                    var apptId = Guid.NewGuid();
                    var patId = MultiPostgresFixture.PatAId;
                    var specId = MultiPostgresFixture.SharedSpecialistId;
                    var (appt, initialHistory) = Appointment.Create(
                        apptId,
                        MultiPostgresFixture.ClinicAId,
                        patId,
                        specId,
                        now.AddDays(2).AddHours(offsetHours++),
                        30,
                        $"Motivo {status}",
                        MultiPostgresFixture.AdminAId,
                        "Admin Alfa",
                        now);

                    dbA.Appointments.Add(appt);
                    dbA.AppointmentHistory.Add(initialHistory);

                    if (status != DomainAppointmentStatus.PROGRAMADA)
                    {
                        var transitionHistory = appt.TransitionStatus(
                            status,
                            MultiPostgresFixture.AdminAId,
                            "Admin Alfa",
                            "Cambio prueba",
                            now.AddMinutes(1));
                        dbA.AppointmentHistory.Add(transitionHistory);
                    }

                    seededClinicA[status] = (apptId, patId, specId, appt.UpdatedAtUtc);
                }

                await dbA.SaveChangesAsync();
            }

            await using (var dbB = factory.CreateDbContext(MultiPostgresFixture.ClinicBId))
            {
                clinicBAppointmentId = Guid.NewGuid();
                var (apptB, histB) = Appointment.Create(
                    clinicBAppointmentId,
                    MultiPostgresFixture.ClinicBId,
                    MultiPostgresFixture.PatBId,
                    MultiPostgresFixture.SharedSpecialistId,
                    now.AddDays(3),
                    30,
                    "Motivo Beta",
                    MultiPostgresFixture.AdminBId,
                    "Admin Beta",
                    now);
                dbB.Appointments.Add(apptB);
                dbB.AppointmentHistory.Add(histB);
                await dbB.SaveChangesAsync();
            }
        }

        using var tlsChannel = CreateTrustedTlsChannel($"https://localhost:{grpcPort}", caCert);
        var client = new AgendaReferenceService.AgendaReferenceServiceClient(tlsChannel);
        var validHeaders = new Metadata
        {
            { InternalGrpcOptions.HeaderName, clinicalServiceKey },
            { InternalGrpcOptions.CorrelationIdHeaderName, "corr-int-01" },
        };

        // 1-3. Valid query over real TLS + identifier correspondence + all 6 statuses.
        var expectedProtoStatuses = new Dictionary<DomainAppointmentStatus, ProtoAppointmentStatus>
        {
            [DomainAppointmentStatus.PROGRAMADA] = ProtoAppointmentStatus.Programada,
            [DomainAppointmentStatus.CONFIRMADA] = ProtoAppointmentStatus.Confirmada,
            [DomainAppointmentStatus.EN_CURSO] = ProtoAppointmentStatus.EnCurso,
            [DomainAppointmentStatus.COMPLETADA] = ProtoAppointmentStatus.Completada,
            [DomainAppointmentStatus.CANCELADA] = ProtoAppointmentStatus.Cancelada,
            [DomainAppointmentStatus.NO_ASISTIO] = ProtoAppointmentStatus.NoAsistio,
        };

        foreach (var (domainStatus, seeded) in seededClinicA)
        {
            var resp = await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = MultiPostgresFixture.ClinicAId.ToString("D"),
                    AppointmentId = seeded.AppointmentId.ToString("D"),
                },
                validHeaders);

            Assert.Equal(MultiPostgresFixture.ClinicAId.ToString("D"), resp.TenantId);
            Assert.Equal(seeded.AppointmentId.ToString("D"), resp.AppointmentId);
            Assert.Equal(seeded.PatientId.ToString("D"), resp.PatientId);
            Assert.Equal(seeded.SpecialistId.ToString("D"), resp.SpecialistId);
            Assert.Equal(expectedProtoStatuses[domainStatus], resp.Status);
        }

        // 13. Verify no mutations occurred in PostgreSQL during lookups.
        await using (var scope = hostApp.Services.CreateAsyncScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<ITenantAgendaDbContextFactory>();
            await using var dbA = factory.CreateDbContext(MultiPostgresFixture.ClinicAId);
            foreach (var (domainStatus, seeded) in seededClinicA)
            {
                var row = await dbA.Appointments.AsNoTracking()
                    .Include(a => a.History)
                    .SingleAsync(a => a.Id == seeded.AppointmentId);
                Assert.Equal(domainStatus, row.Status);
                Assert.Equal(seeded.UpdatedAtUtc, row.UpdatedAtUtc);
                var expectedHistoryCount = domainStatus == DomainAppointmentStatus.PROGRAMADA ? 1 : 2;
                Assert.Equal(expectedHistoryCount, row.History.Count);
            }
        }

        // 4. Missing appointment -> NotFound.
        var notFoundEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = MultiPostgresFixture.ClinicAId.ToString("D"),
                    AppointmentId = Guid.NewGuid().ToString("D"),
                },
                validHeaders));
        Assert.Equal(StatusCode.NotFound, notFoundEx.StatusCode);

        // 5. Cross-tenant query -> NotFound.
        var crossTenantEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = MultiPostgresFixture.ClinicBId.ToString("D"),
                    AppointmentId = seededClinicA[DomainAppointmentStatus.PROGRAMADA].AppointmentId.ToString("D"),
                },
                validHeaders));
        Assert.Equal(StatusCode.NotFound, crossTenantEx.StatusCode);

        // 6. Invalid identifiers -> InvalidArgument.
        var invalidEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = "invalid-uuid",
                    AppointmentId = clinicBAppointmentId.ToString("D"),
                },
                validHeaders));
        Assert.Equal(StatusCode.InvalidArgument, invalidEx.StatusCode);

        // 7-8. Missing, wrong, and duplicate credentials rejected BEFORE persistence access (using unreachableTenantId).
        var missingKeyEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = unreachableTenantId.ToString("D"),
                    AppointmentId = Guid.NewGuid().ToString("D"),
                }));
        Assert.Equal(StatusCode.Unauthenticated, missingKeyEx.StatusCode);

        var wrongKeyEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = unreachableTenantId.ToString("D"),
                    AppointmentId = Guid.NewGuid().ToString("D"),
                },
                new Metadata { { InternalGrpcOptions.HeaderName, "wrong-service-key-value-32-bytes-min" } }));
        Assert.Equal(StatusCode.Unauthenticated, wrongKeyEx.StatusCode);

        var dupKeyEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = unreachableTenantId.ToString("D"),
                    AppointmentId = Guid.NewGuid().ToString("D"),
                },
                new Metadata
                {
                    { InternalGrpcOptions.HeaderName, clinicalServiceKey },
                    { InternalGrpcOptions.HeaderName, clinicalServiceKey },
                }));
        Assert.Equal(StatusCode.Unauthenticated, dupKeyEx.StatusCode);

        // 9. Plaintext h2c rejected on gRPC port and HTTP port.
        using (var plaintextGrpcChannel = GrpcChannel.ForAddress($"http://localhost:{grpcPort}"))
        {
            var plaintextClient = new AgendaReferenceService.AgendaReferenceServiceClient(plaintextGrpcChannel);
            await Assert.ThrowsAsync<RpcException>(async () =>
                await plaintextClient.GetAppointmentReferenceAsync(
                    new GetAppointmentReferenceRequest
                    {
                        TenantId = MultiPostgresFixture.ClinicAId.ToString("D"),
                        AppointmentId = clinicBAppointmentId.ToString("D"),
                    },
                    validHeaders));
        }

        using (var httpPortChannel = GrpcChannel.ForAddress($"http://localhost:{httpPort}"))
        {
            var httpPortClient = new AgendaReferenceService.AgendaReferenceServiceClient(httpPortChannel);
            await Assert.ThrowsAsync<RpcException>(async () =>
                await httpPortClient.GetAppointmentReferenceAsync(
                    new GetAppointmentReferenceRequest
                    {
                        TenantId = MultiPostgresFixture.ClinicAId.ToString("D"),
                        AppointmentId = clinicBAppointmentId.ToString("D"),
                    },
                    validHeaders));
        }

        // 10. PostgreSQL unavailable -> Unavailable.
        var unavailableEx = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetAppointmentReferenceAsync(
                new GetAppointmentReferenceRequest
                {
                    TenantId = unreachableTenantId.ToString("D"),
                    AppointmentId = Guid.NewGuid().ToString("D"),
                },
                validHeaders));
        Assert.Equal(StatusCode.Unavailable, unavailableEx.StatusCode);

        // 11. Cancellation -> Cancelled.
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var cancelledEx = await Assert.ThrowsAsync<RpcException>(async () =>
                await client.GetAppointmentReferenceAsync(
                    new GetAppointmentReferenceRequest
                    {
                        TenantId = MultiPostgresFixture.ClinicAId.ToString("D"),
                        AppointmentId = seededClinicA[DomainAppointmentStatus.PROGRAMADA].AppointmentId.ToString("D"),
                    },
                    validHeaders,
                    cancellationToken: cts.Token));
            Assert.Equal(StatusCode.Cancelled, cancelledEx.StatusCode);
        }

        // 14. Existing HTTP endpoints remain operational alongside internal gRPC listener.
        using var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        var liveResp = await httpClient.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);

        var jwtToken = MintClinicJwt(MultiPostgresFixture.AdminAId, MultiPostgresFixture.ClinicAId, "ADMIN_CLINICA");
        using var authReq = new HttpRequestMessage(HttpMethod.Get, "/v1/appointments");
        authReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwtToken);
        var appointmentsResp = await httpClient.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, appointmentsResp.StatusCode);
    }

    private static async Task<WebApplication> StartAgendaHostAsync(IDictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(settings);

        var httpPort = builder.Configuration.GetValue("Ports:Http", 8080);
        var internalGrpcOptions = InternalGrpcOptions.FromConfiguration(builder.Configuration);
        var grpcMaterial = internalGrpcOptions.ValidateAndLoadMaterial(httpPort, TimeProvider.System);

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, httpPort, listen => listen.Protocols = HttpProtocols.Http1);
            if (grpcMaterial is not null)
            {
                kestrel.Listen(IPAddress.Loopback, grpcMaterial.Port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http2;
                    listen.UseHttps(grpcMaterial.ServerCertificate);
                });
            }
        });

        if (grpcMaterial is not null)
        {
            builder.Services.AddSingleton(internalGrpcOptions);
            builder.Services.AddSingleton(grpcMaterial);
            builder.Services.AddSingleton(new InternalGrpcConsumerAuthenticator(grpcMaterial.ConsumerFingerprints));
            builder.Services.AddGrpc();
        }

        builder.Services.AddAgendaInfrastructure(builder.Configuration);
        JwtSecurityTokenHandler.DefaultMapInboundClaims = false;
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<JwtPublicKeyMaterial>((options, publicKeyMaterial) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = publicKeyMaterial.CreateTokenValidationParameters();
            });
        builder.Services.AddAuthorization();
        builder.Services.AddExceptionHandler<TenantDatabaseExceptionHandler>();
        builder.Services.AddProblemDetails();

        var app = builder.Build();
        if (grpcMaterial is not null)
        {
            app.Lifetime.ApplicationStopped.Register(grpcMaterial.Dispose);
        }

        app.UseExceptionHandler();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthEndpoints();
        app.MapAppointmentEndpoints();

        if (grpcMaterial is not null)
        {
            app.MapGrpcService<TenantPreparationGrpcService>().AllowAnonymous().RequireHost($"*:{grpcMaterial.Port}");
            app.MapGrpcService<AgendaReferenceGrpcService>()
                .AllowAnonymous()
                .RequireHost($"*:{grpcMaterial.Port}");
        }

        await app.StartAsync();
        return app;
    }

    private static GrpcChannel CreateTrustedTlsChannel(string address, X509Certificate2 caCert)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, chain, _) =>
                {
                    if (certificate is null)
                    {
                        return false;
                    }

                    using var customChain = new X509Chain();
                    customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    customChain.ChainPolicy.CustomTrustStore.Add(caCert);
                    customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    if (chain is not null)
                    {
                        foreach (var element in chain.ChainElements)
                        {
                            customChain.ChainPolicy.ExtraStore.Add(element.Certificate);
                        }
                    }

                    using var cert2 = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                    return customChain.Build(cert2);
                },
            },
        };

        return GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true,
        });
    }

    private static string MintClinicJwt(Guid accountId, Guid tenantId, string role)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(MultiPostgresFixture.JwtPrivateKeyPem);
        var creds = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256);

        var token = new JwtSecurityToken(
            issuer: "saas-identity",
            audience: "vital-saas",
            claims:
            [
                new Claim("sub", accountId.ToString("D")),
                new Claim("tenant_id", tenantId.ToString("D")),
                new Claim("role", role),
            ],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
