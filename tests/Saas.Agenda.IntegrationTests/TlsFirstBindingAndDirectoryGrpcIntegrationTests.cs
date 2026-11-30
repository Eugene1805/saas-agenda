using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Infrastructure;
using Saas.Agenda.Infrastructure.Persistence;
using Saas.Agenda.Infrastructure.Persistence.Tenancy;
using Saas.Agenda.Infrastructure.Security;
using Saas.Contracts.IdentityDirectory.V1;
using Testcontainers.PostgreSql;
using SysDirectory = System.IO.Directory;

namespace Saas.Agenda.IntegrationTests;

public sealed class TlsFirstBindingAndDirectoryGrpcIntegrationTests
{
    private const string ServiceKey = "AgendaDirectoryServiceKey_32Bytes!";

    private sealed class StaticOptionsMonitor(TenantDatabasesOptions currentValue)
        : IOptionsMonitor<TenantDatabasesOptions>
    {
        public TenantDatabasesOptions CurrentValue => currentValue;
        public TenantDatabasesOptions Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<TenantDatabasesOptions, string?> listener) => null;
    }

    private sealed class StubIdentityDirectoryService(
        string expectedServiceKey,
        Func<GetSpecialistRequest, Task<GetSpecialistResponse>> handler)
        : IdentityDirectoryService.IdentityDirectoryServiceBase
    {
        public override Task<GetSpecialistResponse> GetSpecialist(
            GetSpecialistRequest request,
            ServerCallContext context)
        {
            var values = context.RequestHeaders
                .Where(h => string.Equals(h.Key, "x-internal-service-key", StringComparison.OrdinalIgnoreCase))
                .Select(h => h.Value)
                .ToArray();

            if (values.Length != 1 || !string.Equals(values[0], expectedServiceKey, StringComparison.Ordinal))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Credencial de servicio inválida."));
            }

            return handler(request);
        }
    }

    [Fact]
    public async Task PostgreSqlTlsVerifyFullAndAtomicTenantMetadataBinding_EnforcesTrustIsolationAndPartialState()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vital-ag-pg-tls-{Guid.NewGuid():N}");
        SysDirectory.CreateDirectory(tempDir);

        try
        {
            var (caCert, caKey) = TlsTestPkiHelper.CreateCertificateAuthority("CN=Vital Agenda Test PG CA");
            var (wrongCaCert, _) = TlsTestPkiHelper.CreateCertificateAuthority("CN=Vital Agenda Wrong PG CA");
            using var _1 = caCert;
            using var _2 = caKey;
            using var _3 = wrongCaCert;

            var (pgCertPem, pgKeyPem) = TlsTestPkiHelper.CreateSignedServerCertificate(
                "localhost",
                caCert,
                caKey,
                ["localhost", "host.docker.internal"],
                [IPAddress.Loopback]);

            var goodCaPath = Path.Combine(tempDir, "ca.crt");
            var wrongCaPath = Path.Combine(tempDir, "wrong-ca.crt");
            TlsTestPkiHelper.WriteAsciiFile(goodCaPath, caCert.ExportCertificatePem());
            TlsTestPkiHelper.WriteAsciiFile(wrongCaPath, wrongCaCert.ExportCertificatePem());

            const string dbName = "agenda";
            const string dbUser = "agenda_owner";
            const string dbPass = "AgendaTlsPass!1";

            await using var pgContainer = TlsTestPkiHelper.BuildTlsPostgresContainer(
                dbName,
                dbUser,
                dbPass,
                pgCertPem,
                pgKeyPem);
            await pgContainer.StartAsync();

            var host = pgContainer.Hostname;
            var port = pgContainer.GetMappedPublicPort(5432);
            var tenantA = Guid.Parse("10000000-0000-0000-0000-000000000101");
            var tenantB = Guid.Parse("10000000-0000-0000-0000-000000000202");

            var baseConnStr = $"Host={host};Port={port};Database={dbName};Username={dbUser};Password={dbPass};SslMode=Require;Timeout=5;Command Timeout=15";

            // 1. Wrong CA fails VerifyFull TLS handshake.
            var wrongMonitor = new StaticOptionsMonitor(new TenantDatabasesOptions
            {
                RequireVerifyFull = true,
                TrustDirectory = tempDir,
                CommonCaFileName = "wrong-ca.crt",
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = baseConnStr,
                },
            });
            var wrongResolver = new TenantConnectionResolver(wrongMonitor, new PostgreSqlTlsTrustResolver(wrongMonitor));
            Assert.True(wrongResolver.TryResolveConnectionString(tenantA, out var wrongVerifiedCs));
            await using (var wrongConn = new NpgsqlConnection(wrongVerifiedCs))
            {
                await Assert.ThrowsAsync<NpgsqlException>(() => wrongConn.OpenAsync());
            }

            // 2. Trusted CA passes VerifyFull + migrates atomically (including btree_gist + agenda.tenant_metadata).
            var goodOptions = new TenantDatabasesOptions
            {
                RequireVerifyFull = true,
                TrustDirectory = tempDir,
                CommonCaFileName = "ca.crt",
                PreparationLockTimeoutSeconds = 10,
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = baseConnStr,
                    [tenantB.ToString("D")] = baseConnStr,
                },
            };
            var goodMonitor = new StaticOptionsMonitor(goodOptions);
            var goodResolver = new TenantConnectionResolver(goodMonitor, new PostgreSqlTlsTrustResolver(goodMonitor));
            await using var pool = new TenantDataSourcePool(goodResolver);
            var factory = new NpgsqlTenantAgendaDbContextFactory(pool);
            var migrator = new EfTenantDatabaseMigrator(
                pool,
                factory,
                Options.Create(goodOptions),
                new SystemClockAdapter());

            await migrator.EnsureMigratedAsync(tenantA);
            await migrator.VerifyBoundTenantAsync(tenantA);

            await using (var verifyDb = factory.CreateDbContext(tenantA))
            {
                Assert.False(verifyDb.Database.HasPendingModelChanges());
                var metadata = await verifyDb.TenantMetadata.SingleAsync();
                Assert.Equal(tenantA, metadata.TenantId);
            }

            // 3. Cross-tenant verification against Tenant A's DB rejects with TENANT_IDENTITY_MISMATCH.
            var mismatchEx = await Assert.ThrowsAsync<TenantDatabaseUnavailableException>(
                () => migrator.VerifyBoundTenantAsync(tenantB));
            Assert.Equal("TENANT_IDENTITY_MISMATCH", mismatchEx.ErrorCode);

            var ensureMismatchEx = await Assert.ThrowsAsync<TenantDatabaseUnavailableException>(
                () => migrator.EnsureMigratedAsync(tenantB));
            Assert.Equal("TENANT_IDENTITY_MISMATCH", ensureMismatchEx.ErrorCode);

            // 4. Foreign table / schema in separate DB is rejected cleanly.
            await using var foreignPg = new PostgreSqlBuilder("postgres:17-alpine")
                .WithDatabase(dbName)
                .WithUsername(dbUser)
                .WithPassword(dbPass)
                .Build();
            await foreignPg.StartAsync();

            await using (var foreignConn = new NpgsqlConnection(foreignPg.GetConnectionString()))
            {
                await foreignConn.OpenAsync();
                await using var cmd = new NpgsqlCommand("CREATE TABLE public.stray_table (id int primary key);", foreignConn);
                await cmd.ExecuteNonQueryAsync();
            }

            var foreignOpts = new TenantDatabasesOptions
            {
                RequireVerifyFull = false,
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = foreignPg.GetConnectionString(),
                },
            };
            var foreignMon = new StaticOptionsMonitor(foreignOpts);
            await using var foreignPool = new TenantDataSourcePool(new TenantConnectionResolver(foreignMon));
            var foreignMigrator = new EfTenantDatabaseMigrator(
                foreignPool,
                new NpgsqlTenantAgendaDbContextFactory(foreignPool),
                Options.Create(foreignOpts),
                new SystemClockAdapter());

            var foreignEx = await Assert.ThrowsAsync<TenantDatabaseUnavailableException>(
                () => foreignMigrator.EnsureMigratedAsync(tenantA));
            Assert.Equal("AGENDA_UNKNOWN_DATABASE_SCHEMA", foreignEx.ErrorCode);

            // 5. Partial schema (agenda table without agenda.tenant_metadata) is rejected cleanly.
            await using var partialPg = new PostgreSqlBuilder("postgres:17-alpine")
                .WithDatabase(dbName)
                .WithUsername(dbUser)
                .WithPassword(dbPass)
                .Build();
            await partialPg.StartAsync();

            await using (var partialConn = new NpgsqlConnection(partialPg.GetConnectionString()))
            {
                await partialConn.OpenAsync();
                await using var cmd = new NpgsqlCommand(
                    "CREATE SCHEMA agenda; CREATE TABLE agenda.appointments (id uuid primary key);",
                    partialConn);
                await cmd.ExecuteNonQueryAsync();
            }

            var partialOpts = new TenantDatabasesOptions
            {
                RequireVerifyFull = false,
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = partialPg.GetConnectionString(),
                },
            };
            var partialMon = new StaticOptionsMonitor(partialOpts);
            await using var partialPool = new TenantDataSourcePool(new TenantConnectionResolver(partialMon));
            var partialMigrator = new EfTenantDatabaseMigrator(
                partialPool,
                new NpgsqlTenantAgendaDbContextFactory(partialPool),
                Options.Create(partialOpts),
                new SystemClockAdapter());

            var partialEx = await Assert.ThrowsAsync<TenantDatabaseUnavailableException>(
                () => partialMigrator.VerifyBoundTenantAsync(tenantA));
            Assert.Equal("AGENDA_PARTIAL_PREPARATION_STATE", partialEx.ErrorCode);
        }
        finally
        {
            SysDirectory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AgendaDirectoryGrpcClient_OverKestrelTls_ResolvesActiveAndInactiveSpecialists_AndFailsClosedOnErrors()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vital-ag-dir-tls-{Guid.NewGuid():N}");
        SysDirectory.CreateDirectory(tempDir);

        try
        {
            var (caCert, caKey) = TlsTestPkiHelper.CreateCertificateAuthority("CN=Vital Identity Directory CA");
            var (wrongCaCert, wrongCaKey) = TlsTestPkiHelper.CreateCertificateAuthority("CN=Vital Wrong CA");
            using var _1 = caCert;
            using var _2 = caKey;
            using var _3 = wrongCaCert;
            using var _4 = wrongCaKey;

            var (srvCertPem, srvKeyPem) = TlsTestPkiHelper.CreateSignedServerCertificate(
                "localhost",
                caCert,
                caKey,
                ["localhost"],
                [IPAddress.Loopback]);

            var caPath = Path.Combine(tempDir, "ca.crt");
            var wrongCaPath = Path.Combine(tempDir, "wrong-ca.crt");
            TlsTestPkiHelper.WriteAsciiFile(caPath, caCert.ExportCertificatePem());
            TlsTestPkiHelper.WriteAsciiFile(wrongCaPath, wrongCaCert.ExportCertificatePem());

            using var serverCert = X509Certificate2.CreateFromPem(srvCertPem, srvKeyPem);
            using var serverPfx = X509CertificateLoader.LoadPkcs12(serverCert.Export(X509ContentType.Pkcs12), null);

            var tenantA = Guid.Parse("10000000-0000-0000-0000-000000000001");
            var specActive = Guid.Parse("20000000-0000-0000-0000-000000000003");
            var specInactive = Guid.Parse("20000000-0000-0000-0000-000000000006");
            var nonSpecialist = Guid.Parse("20000000-0000-0000-0000-000000000002");
            var mismatchedRespId = Guid.Parse("20000000-0000-0000-0000-000000000099");

            var port = TlsTestPkiHelper.AllocateFreeLoopbackPort();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.Listen(IPAddress.Loopback, port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http2;
                    listen.UseHttps(serverPfx);
                });
            });
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(new StubIdentityDirectoryService(
                ServiceKey,
                req =>
                {
                    if (req.TenantId == tenantA.ToString("D") && req.SpecialistId == specActive.ToString("D"))
                    {
                        return Task.FromResult(new GetSpecialistResponse
                        {
                            SpecialistId = specActive.ToString("D"),
                            TenantId = tenantA.ToString("D"),
                            Active = true,
                            FullName = "Dra. Sofía Mendoza",
                            Specialty = "Cardiología",
                            CanPrescribe = true,
                        });
                    }

                    if (req.TenantId == tenantA.ToString("D") && req.SpecialistId == specInactive.ToString("D"))
                    {
                        return Task.FromResult(new GetSpecialistResponse
                        {
                            SpecialistId = specInactive.ToString("D"),
                            TenantId = tenantA.ToString("D"),
                            Active = false,
                            FullName = "Dr. Nicolás Vega",
                            Specialty = "",
                            CanPrescribe = false,
                        });
                    }

                    if (req.TenantId == tenantA.ToString("D") && req.SpecialistId == nonSpecialist.ToString("D"))
                    {
                        throw new RpcException(new Status(StatusCode.FailedPrecondition, "Rol incompatible."));
                    }

                    if (req.TenantId == tenantA.ToString("D") && req.SpecialistId == mismatchedRespId.ToString("D"))
                    {
                        return Task.FromResult(new GetSpecialistResponse
                        {
                            SpecialistId = mismatchedRespId.ToString("D"),
                            TenantId = Guid.NewGuid().ToString("D"),
                            Active = true,
                            FullName = "Mismatch",
                        });
                    }

                    throw new RpcException(new Status(StatusCode.NotFound, "No encontrado."));
                }));

            await using var serverApp = builder.Build();
            serverApp.MapGrpcService<StubIdentityDirectoryService>();
            await serverApp.StartAsync();

            try
            {
                using var rsa = RSA.Create(2048);
                var jwtPem = rsa.ExportSubjectPublicKeyInfoPem();

                ServiceProvider BuildClientProvider(string caFile, string key)
                {
                    var cfg = new ConfigurationBuilder()
                        .AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["Jwt:Issuer"] = "saas-identity",
                            ["Jwt:Audience"] = "vital-saas",
                            ["Jwt:PublicKeyPem"] = jwtPem,
                            ["Platform:Mode"] = "Local",
                            ["AccessControl:Mode"] = "Local",
                            ["Directory:Mode"] = "Grpc",
                            ["Directory:GrpcAddress"] = $"https://localhost:{port}",
                            ["Directory:ServerCaCertificatePath"] = caFile,
                            ["Directory:InternalServiceKey"] = key,
                            ["Directory:TimeoutSeconds"] = "3",
                        })
                        .Build();
                    return new ServiceCollection().AddLogging().AddAgendaInfrastructure(cfg).BuildServiceProvider();
                }

                await using (var goodProvider = BuildClientProvider(caPath, ServiceKey))
                await using (var scope = goodProvider.CreateAsyncScope())
                {
                    var portClient = scope.ServiceProvider.GetRequiredService<IAgendaDirectoryPort>();

                    var foundActive = await portClient.GetSpecialistAsync(tenantA, specActive);
                    Assert.False(foundActive.DirectoryUnavailable);
                    Assert.NotNull(foundActive.Specialist);
                    Assert.True(foundActive.Specialist!.Active);
                    Assert.Equal("Dra. Sofía Mendoza", foundActive.Specialist.FullName);
                    Assert.Equal("Cardiología", foundActive.Specialist.Specialty);

                    var foundInactive = await portClient.GetSpecialistAsync(tenantA, specInactive);
                    Assert.False(foundInactive.DirectoryUnavailable);
                    Assert.NotNull(foundInactive.Specialist);
                    Assert.False(foundInactive.Specialist!.Active);
                    Assert.Null(foundInactive.Specialist.Specialty);

                    var missing = await portClient.GetSpecialistAsync(tenantA, Guid.NewGuid());
                    Assert.False(missing.DirectoryUnavailable);
                    Assert.Null(missing.Specialist);

                    var incompatible = await portClient.GetSpecialistAsync(tenantA, nonSpecialist);
                    Assert.False(incompatible.DirectoryUnavailable);
                    Assert.Null(incompatible.Specialist);

                    var mismatchedTenant = await portClient.GetSpecialistAsync(tenantA, mismatchedRespId);
                    Assert.True(mismatchedTenant.DirectoryUnavailable);
                    Assert.Null(mismatchedTenant.Specialist);
                }

                await using (var wrongKeyProvider = BuildClientProvider(caPath, "WrongKey_WithMoreThanThirtyTwoBytes!!"))
                await using (var scope = wrongKeyProvider.CreateAsyncScope())
                {
                    var portClient = scope.ServiceProvider.GetRequiredService<IAgendaDirectoryPort>();
                    var res = await portClient.GetSpecialistAsync(tenantA, specActive);
                    Assert.True(res.DirectoryUnavailable);
                    Assert.Null(res.Specialist);
                }

                await using (var wrongCaProvider = BuildClientProvider(wrongCaPath, ServiceKey))
                await using (var scope = wrongCaProvider.CreateAsyncScope())
                {
                    var portClient = scope.ServiceProvider.GetRequiredService<IAgendaDirectoryPort>();
                    var res = await portClient.GetSpecialistAsync(tenantA, specActive);
                    Assert.True(res.DirectoryUnavailable);
                    Assert.Null(res.Specialist);
                }

                await serverApp.StopAsync();

                await using (var downProvider = BuildClientProvider(caPath, ServiceKey))
                await using (var scope = downProvider.CreateAsyncScope())
                {
                    var portClient = scope.ServiceProvider.GetRequiredService<IAgendaDirectoryPort>();
                    var res = await portClient.GetSpecialistAsync(tenantA, specActive);
                    Assert.True(res.DirectoryUnavailable);
                    Assert.Null(res.Specialist);
                }
            }
            finally
            {
                await serverApp.DisposeAsync();
            }
        }
        finally
        {
            SysDirectory.Delete(tempDir, recursive: true);
        }
    }
}
