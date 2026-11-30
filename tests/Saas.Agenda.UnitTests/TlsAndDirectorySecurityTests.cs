using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Infrastructure;
using Saas.Agenda.Infrastructure.Directory;
using Saas.Agenda.Infrastructure.Persistence;
using Saas.Agenda.Infrastructure.Persistence.Tenancy;
using SysDirectory = System.IO.Directory;

namespace Saas.Agenda.UnitTests;

public sealed class TlsAndDirectorySecurityTests
{
    private sealed class StaticOptionsMonitor(TenantDatabasesOptions currentValue)
        : IOptionsMonitor<TenantDatabasesOptions>
    {
        public TenantDatabasesOptions CurrentValue => currentValue;
        public TenantDatabasesOptions Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<TenantDatabasesOptions, string?> listener) => null;
    }

    [Fact]
    public void AgendaDbContext_HasNoPendingModelChanges()
    {
        var options = new DbContextOptionsBuilder<AgendaDbContext>()
            .UseNpgsql("Host=localhost;Port=5432;Database=agenda;Username=agenda_owner;Password=dummy")
            .Options;

        using var dbContext = new AgendaDbContext(options);
        Assert.False(dbContext.Database.HasPendingModelChanges());
    }

    [Fact]
    public void RequireVerifyFull_EnforcesCommonCaAndRejectsDowngradesAndPathTraversal()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"vital-ag-trust-{Guid.NewGuid():N}");
        SysDirectory.CreateDirectory(tempRoot);

        try
        {
            var caPath = Path.Combine(tempRoot, "ca.crt");
            var legacyCaPath = Path.Combine(tempRoot, "legacy-lab-ca.crt");
            CreateDummyCaFile(caPath, "CN=Vital Test PG CA");
            CreateDummyCaFile(legacyCaPath, "CN=Vital Legacy PG CA");

            var tenantA = Guid.Parse("10000000-0000-0000-0000-000000000011");
            var tenantB = Guid.Parse("10000000-0000-0000-0000-000000000022");

            var validResolver = CreateResolver(new TenantDatabasesOptions
            {
                RequireVerifyFull = true,
                TrustDirectory = tempRoot,
                CommonCaFileName = "ca.crt",
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = $"Host=pg-{tenantA:N}-rw.saas-tenant-databases.svc;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Require",
                    [tenantB.ToString("D")] = $"Host=pg-{tenantB:N}-rw.saas-tenant-databases.svc;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Disable",
                },
            });

            Assert.True(validResolver.TryResolveConnectionString(tenantA, out var resolvedA));
            Assert.Contains("SSL Mode=VerifyFull", resolvedA, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(caPath, resolvedA, StringComparison.Ordinal);

            // SslMode=Disable debe ser rechazado.
            Assert.False(validResolver.TryResolveConnectionString(tenantB, out _));

            // RootCertificate embebido en DSN o TrustServerCertificate=true deben rechazarse.
            var embeddedRootResolver = CreateResolver(new TenantDatabasesOptions
            {
                RequireVerifyFull = true,
                TrustDirectory = tempRoot,
                CommonCaFileName = "ca.crt",
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = $"Host=pg-{tenantA:N}-rw.saas-tenant-databases.svc;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Require;Root Certificate={caPath}",
                    [tenantB.ToString("D")] = $"Host=pg-{tenantB:N}-rw.saas-tenant-databases.svc;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Require;Trust Server Certificate=true",
                },
            });

            Assert.False(embeddedRootResolver.TryResolveConnectionString(tenantA, out _));
            Assert.False(embeddedRootResolver.TryResolveConnectionString(tenantB, out _));

            // Path traversal en CA o TrustDirectory debe rechazarse.
            var traversalResolver = CreateResolver(new TenantDatabasesOptions
            {
                RequireVerifyFull = true,
                TrustDirectory = tempRoot,
                CommonCaFileName = "../ca.crt",
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = $"Host=pg-{tenantA:N}-rw.saas-tenant-databases.svc;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Require",
                },
            });
            Assert.False(traversalResolver.TryResolveConnectionString(tenantA, out _));

            // LegacyLabException aplica únicamente al tenant y host exactos con CA distinto.
            var legacyResolver = CreateResolver(new TenantDatabasesOptions
            {
                RequireVerifyFull = true,
                EnforceDestinationPolicy = true,
                TrustDirectory = tempRoot,
                CommonCaFileName = "ca.crt",
                ExpectedDatabaseName = "agenda",
                ExpectedUsername = "agenda_owner",
                LegacyLabException = new TenantLegacyTlsExceptionOptions
                {
                    Enabled = true,
                    TenantId = tenantA,
                    ExpectedHost = "legacy-lab.internal",
                    CaFileName = "legacy-lab-ca.crt",
                },
                Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [tenantA.ToString("D")] = "Host=legacy-lab.internal;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Require",
                    [tenantB.ToString("D")] = "Host=legacy-lab.internal;Port=5432;Database=agenda;Username=agenda_owner;Password=p;SslMode=Require",
                },
            });

            Assert.True(legacyResolver.TryResolveConnectionString(tenantA, out var legacyCs));
            Assert.Contains(legacyCaPath, legacyCs, StringComparison.Ordinal);
            Assert.False(legacyResolver.TryResolveConnectionString(tenantB, out _));
        }
        finally
        {
            SysDirectory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void EnforceDestinationPolicy_ValidatesHostPortDatabaseAndOwner()
    {
        var tenantId = Guid.Parse("10000000-0000-0000-0000-000000000077");
        var expectedHost = $"pg-{tenantId:N}-rw.saas-tenant-databases.svc";

        var resolver = CreateResolver(new TenantDatabasesOptions
        {
            RequireVerifyFull = false,
            EnforceDestinationPolicy = true,
            ExpectedNamespace = "saas-tenant-databases",
            ServiceDnsSuffix = "svc",
            AllowedPort = 5432,
            ExpectedDatabaseName = "agenda",
            ExpectedUsername = "agenda_owner",
            Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [tenantId.ToString("D")] = $"Host={expectedHost};Port=5432;Database=agenda;Username=agenda_owner;Password=p",
            },
        });

        Assert.True(resolver.TryResolveConnectionString(tenantId, out _));

        var wrongOwner = CreateResolver(new TenantDatabasesOptions
        {
            EnforceDestinationPolicy = true,
            Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [tenantId.ToString("D")] = $"Host={expectedHost};Port=5432;Database=agenda;Username=billing_owner;Password=p",
            },
        });
        Assert.False(wrongOwner.TryResolveConnectionString(tenantId, out _));

        var wrongDb = CreateResolver(new TenantDatabasesOptions
        {
            EnforceDestinationPolicy = true,
            Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [tenantId.ToString("D")] = $"Host={expectedHost};Port=5432;Database=identity;Username=agenda_owner;Password=p",
            },
        });
        Assert.False(wrongDb.TryResolveConnectionString(tenantId, out _));

        var wrongPort = CreateResolver(new TenantDatabasesOptions
        {
            EnforceDestinationPolicy = true,
            Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [tenantId.ToString("D")] = $"Host={expectedHost};Port=5433;Database=agenda;Username=agenda_owner;Password=p",
            },
        });
        Assert.False(wrongPort.TryResolveConnectionString(tenantId, out _));
    }

    [Fact]
    public void DirectoryGrpcRegistration_EnforcesHttpsAnd32ByteKey()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vital-ag-dir-cfg-{Guid.NewGuid():N}");
        SysDirectory.CreateDirectory(tempDir);

        try
        {
            var caPath = Path.Combine(tempDir, "dir-ca.crt");
            var keyPath = Path.Combine(tempDir, "dir-key.txt");
            CreateDummyCaFile(caPath, "CN=Identity Test CA");
            File.WriteAllText(keyPath, "agenda-dir-service-key-at-least-32-bytes");

            var shortKeyConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["Directory:Mode"] = "Grpc",
                ["Directory:GrpcAddress"] = "https://identity-api:8090",
                ["Directory:InternalServiceKey"] = "short-key",
            });
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAgendaInfrastructure(shortKeyConfig));

            var insecureUriConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["Directory:Mode"] = "Grpc",
                ["Directory:GrpcAddress"] = "http://identity-api:8090",
                ["Directory:InternalServiceKey"] = "agenda-dir-service-key-at-least-32-bytes",
            });
            var spInsecure = new ServiceCollection().AddLogging().AddAgendaInfrastructure(insecureUriConfig).BuildServiceProvider();
            Assert.Throws<InvalidOperationException>(() => spInsecure.GetRequiredService<IAgendaDirectoryPort>());

            var validConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["Directory:Mode"] = "Grpc",
                ["Directory:GrpcAddress"] = "https://identity-api:8090",
                ["Directory:ServerCaCertificatePath"] = caPath,
                ["Directory:InternalServiceKeyFilePath"] = keyPath,
            });
            var services = new ServiceCollection().AddLogging().AddAgendaInfrastructure(validConfig);
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var port = scope.ServiceProvider.GetRequiredService<IAgendaDirectoryPort>();
            Assert.IsType<GrpcAgendaDirectoryAdapter>(port);
        }
        finally
        {
            SysDirectory.Delete(tempDir, recursive: true);
        }
    }

    private static IConfiguration BuildConfig(IDictionary<string, string?> extra)
    {
        using var rsa = RSA.Create(2048);
        var baseSettings = new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "saas-identity",
            ["Jwt:Audience"] = "vital-saas",
            ["Jwt:PublicKeyPem"] = rsa.ExportSubjectPublicKeyInfoPem(),
            ["Platform:Mode"] = "Local",
            ["AccessControl:Mode"] = "Local",
            ["Directory:Mode"] = "Local",
        };
        foreach (var kv in extra)
        {
            baseSettings[kv.Key] = kv.Value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(baseSettings).Build();
    }

    private static TenantConnectionResolver CreateResolver(TenantDatabasesOptions options)
    {
        var monitor = new StaticOptionsMonitor(options);
        return new TenantConnectionResolver(monitor, new PostgreSqlTlsTrustResolver(monitor));
    }

    private static void CreateDummyCaFile(string path, string subject)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(5));
        File.WriteAllText(path, cert.ExportCertificatePem());
    }
}
