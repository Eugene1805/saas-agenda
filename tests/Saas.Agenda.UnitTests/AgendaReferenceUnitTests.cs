using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Saas.Agenda.Api.Grpc;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Application.UseCases.Appointments;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;
using Saas.Contracts.AgendaReference.V1;
using DomainAppointmentStatus = Saas.Agenda.Domain.ValueObjects.AppointmentStatus;
using ProtoAppointmentStatus = Saas.Contracts.AgendaReference.V1.AppointmentStatus;

namespace Saas.Agenda.UnitTests;

public sealed class AgendaReferenceUnitTests
{
    private static readonly string ValidServiceKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    [Fact]
    public async Task GetAppointmentReferenceUseCase_ReturnsMinimalReference_WithIncludeHistoryFalse_AndNoMutation()
    {
        var repo = new SpyAppointmentRepository();
        var (appointment, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            DateTimeOffset.UtcNow.AddDays(1),
            30,
            "Consulta general",
            TestFixtures.AdminNorteId,
            "Admin",
            DateTimeOffset.UtcNow);
        repo.Items.Add(appointment);

        var useCase = new GetAppointmentReferenceUseCase(repo);
        var result = await useCase.ExecuteAsync(TestFixtures.NorteTenantId, appointment.Id);

        Assert.Equal(AppointmentReferenceLookupStatus.Found, result.Status);
        Assert.NotNull(result.Reference);
        Assert.Equal(TestFixtures.NorteTenantId, result.Reference!.TenantId);
        Assert.Equal(appointment.Id, result.Reference.AppointmentId);
        Assert.Equal(TestFixtures.Pat0101Id, result.Reference.PatientId);
        Assert.Equal(TestFixtures.MendozaNorteId, result.Reference.SpecialistId);
        Assert.Equal(DomainAppointmentStatus.PROGRAMADA, result.Reference.Status);
        Assert.Equal(1, repo.GetByIdCallCount);
        Assert.False(repo.LastIncludeHistory);
        Assert.Equal(DomainAppointmentStatus.PROGRAMADA, appointment.Status);
        Assert.Single(appointment.History);
    }

    [Fact]
    public async Task GetAppointmentReferenceUseCase_ReturnsNotFound_ForMissingOrCrossTenantAppointment()
    {
        var repo = new SpyAppointmentRepository();
        var (appointment, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            DateTimeOffset.UtcNow.AddDays(1),
            30,
            "Consulta",
            TestFixtures.AdminNorteId,
            "Admin",
            DateTimeOffset.UtcNow);
        repo.Items.Add(appointment);

        var useCase = new GetAppointmentReferenceUseCase(repo);

        var missing = await useCase.ExecuteAsync(TestFixtures.NorteTenantId, Guid.NewGuid());
        Assert.Equal(AppointmentReferenceLookupStatus.NotFound, missing.Status);

        var crossTenant = await useCase.ExecuteAsync(TestFixtures.ValleTenantId, appointment.Id);
        Assert.Equal(AppointmentReferenceLookupStatus.NotFound, crossTenant.Status);
    }

    [Fact]
    public async Task GetAppointmentReferenceUseCase_ReturnsInconsistentData_WhenIdentifiersMismatch()
    {
        var repo = new SpyAppointmentRepository();
        var (appointment, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.ValleTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            DateTimeOffset.UtcNow.AddDays(1),
            30,
            "Consulta",
            TestFixtures.AdminNorteId,
            "Admin",
            DateTimeOffset.UtcNow);
        repo.OverrideReturnedAppointment = appointment;

        var useCase = new GetAppointmentReferenceUseCase(repo);
        var result = await useCase.ExecuteAsync(TestFixtures.NorteTenantId, appointment.Id);

        Assert.Equal(AppointmentReferenceLookupStatus.InconsistentData, result.Status);
    }

    [Theory]
    [InlineData(DomainAppointmentStatus.PROGRAMADA, ProtoAppointmentStatus.Programada)]
    [InlineData(DomainAppointmentStatus.CONFIRMADA, ProtoAppointmentStatus.Confirmada)]
    [InlineData(DomainAppointmentStatus.EN_CURSO, ProtoAppointmentStatus.EnCurso)]
    [InlineData(DomainAppointmentStatus.COMPLETADA, ProtoAppointmentStatus.Completada)]
    [InlineData(DomainAppointmentStatus.CANCELADA, ProtoAppointmentStatus.Cancelada)]
    [InlineData(DomainAppointmentStatus.NO_ASISTIO, ProtoAppointmentStatus.NoAsistio)]
    public async Task GrpcService_ExplicitlyMapsAllSixDomainStatuses(
        DomainAppointmentStatus domainStatus,
        ProtoAppointmentStatus expectedProtoStatus)
    {
        var repo = new SpyAppointmentRepository();
        var appointment = CreateAppointmentInStatus(domainStatus);
        repo.Items.Add(appointment);

        var (service, _) = CreateGrpcService(repo);
        var context = CreateServerCallContext(
            isHttps: true,
            localPort: InternalGrpcOptions.DefaultPort,
            headers: new Metadata
            {
                { InternalGrpcOptions.HeaderName, ValidServiceKey },
                { InternalGrpcOptions.CorrelationIdHeaderName, "corr-status-test" },
            });

        var response = await service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = appointment.Id.ToString("D"),
            },
            context);

        Assert.Equal(expectedProtoStatus, response.Status);
        Assert.Equal(appointment.TenantId.ToString("D"), response.TenantId);
        Assert.Equal(appointment.Id.ToString("D"), response.AppointmentId);
        Assert.Equal(appointment.PatientId.ToString("D"), response.PatientId);
        Assert.Equal(appointment.SpecialistId.ToString("D"), response.SpecialistId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key-value")]
    public async Task GrpcService_RejectsMissingOrInvalidCredential_BeforePersistenceLookup(string? presentedKey)
    {
        var repo = new SpyAppointmentRepository();
        var (service, logger) = CreateGrpcService(repo);

        var headers = new Metadata
        {
            { InternalGrpcOptions.CorrelationIdHeaderName, "corr-unauth-1" },
        };
        if (presentedKey is not null)
        {
            headers.Add(InternalGrpcOptions.HeaderName, presentedKey);
        }

        var context = CreateServerCallContext(isHttps: true, localPort: InternalGrpcOptions.DefaultPort, headers: headers);

        var ex = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = Guid.NewGuid().ToString("D"),
            },
            context));

        Assert.Equal(StatusCode.Unauthenticated, ex.StatusCode);
        Assert.Equal(0, repo.GetByIdCallCount);
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains(ValidServiceKey, StringComparison.Ordinal));
        if (!string.IsNullOrEmpty(presentedKey))
        {
            Assert.DoesNotContain(logger.Entries, e => e.Message.Contains(presentedKey, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task GrpcService_RejectsDuplicateCredentialHeaders_BeforePersistenceLookup()
    {
        var repo = new SpyAppointmentRepository();
        var (service, _) = CreateGrpcService(repo);
        var headers = new Metadata
        {
            { InternalGrpcOptions.HeaderName, ValidServiceKey },
            { InternalGrpcOptions.HeaderName, ValidServiceKey },
        };
        var context = CreateServerCallContext(isHttps: true, localPort: InternalGrpcOptions.DefaultPort, headers: headers);

        var ex = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = Guid.NewGuid().ToString("D"),
            },
            context));

        Assert.Equal(StatusCode.Unauthenticated, ex.StatusCode);
        Assert.Equal(0, repo.GetByIdCallCount);
    }

    [Fact]
    public async Task GrpcService_RejectsNonHttpsOrWrongPort_BeforePersistenceLookup()
    {
        var repo = new SpyAppointmentRepository();
        var (service, _) = CreateGrpcService(repo);
        var headers = new Metadata { { InternalGrpcOptions.HeaderName, ValidServiceKey } };

        var nonTlsContext = CreateServerCallContext(isHttps: false, localPort: InternalGrpcOptions.DefaultPort, headers: headers);
        var nonTlsEx = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = Guid.NewGuid().ToString("D"),
            },
            nonTlsContext));
        Assert.Equal(StatusCode.PermissionDenied, nonTlsEx.StatusCode);

        var wrongPortContext = CreateServerCallContext(isHttps: true, localPort: 8080, headers: headers);
        var wrongPortEx = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = Guid.NewGuid().ToString("D"),
            },
            wrongPortContext));
        Assert.Equal(StatusCode.PermissionDenied, wrongPortEx.StatusCode);
        Assert.Equal(0, repo.GetByIdCallCount);
    }

    [Theory]
    [InlineData("", "11111111-1111-1111-1111-111111111111")]
    [InlineData("not-a-guid", "11111111-1111-1111-1111-111111111111")]
    [InlineData("00000000-0000-0000-0000-000000000000", "11111111-1111-1111-1111-111111111111")]
    [InlineData("10000000-0000-0000-0000-000000000001", "")]
    [InlineData("10000000-0000-0000-0000-000000000001", " 11111111-1111-1111-1111-111111111111 ")]
    public async Task GrpcService_RejectsInvalidIdentifiers_WithInvalidArgument(string tenantId, string appointmentId)
    {
        var repo = new SpyAppointmentRepository();
        var (service, _) = CreateGrpcService(repo);
        var context = CreateServerCallContext(
            isHttps: true,
            localPort: InternalGrpcOptions.DefaultPort,
            headers: new Metadata { { InternalGrpcOptions.HeaderName, ValidServiceKey } });

        var ex = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = tenantId,
                AppointmentId = appointmentId,
            },
            context));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Equal(0, repo.GetByIdCallCount);
    }

    [Fact]
    public async Task GrpcService_MapsPersistenceUnavailable_AndLogsErrorWithoutSensitiveData()
    {
        var repo = new SpyAppointmentRepository
        {
            ExceptionToThrow = new TenantDatabaseUnavailableException(
                TestFixtures.NorteTenantId,
                "TENANT_DATABASE_UNAVAILABLE",
                "Host=secret-host;Password=secret-pass"),
        };
        var (service, logger) = CreateGrpcService(repo);
        var context = CreateServerCallContext(
            isHttps: true,
            localPort: InternalGrpcOptions.DefaultPort,
            headers: new Metadata
            {
                { InternalGrpcOptions.HeaderName, ValidServiceKey },
                { InternalGrpcOptions.CorrelationIdHeaderName, "corr-db-down" },
            });

        var ex = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = Guid.NewGuid().ToString("D"),
            },
            context));

        Assert.Equal(StatusCode.Unavailable, ex.StatusCode);
        Assert.DoesNotContain("secret-pass", ex.Status.Detail, StringComparison.Ordinal);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("corr-db-down", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("secret-pass", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GrpcService_PropagatesCallerCancellation_WithoutLoggingErrorOrUnavailable()
    {
        var repo = new SpyAppointmentRepository
        {
            ExceptionToThrow = new OperationCanceledException(),
        };
        var (service, logger) = CreateGrpcService(repo);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var context = CreateServerCallContext(
            isHttps: true,
            localPort: InternalGrpcOptions.DefaultPort,
            headers: new Metadata { { InternalGrpcOptions.HeaderName, ValidServiceKey } },
            cancellationToken: cts.Token);

        var ex = await Assert.ThrowsAsync<RpcException>(() => service.GetAppointmentReference(
            new GetAppointmentReferenceRequest
            {
                TenantId = TestFixtures.NorteTenantId.ToString("D"),
                AppointmentId = Guid.NewGuid().ToString("D"),
            },
            context));

        Assert.Equal(StatusCode.Cancelled, ex.StatusCode);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public void InternalGrpcOptions_DisabledByDefault_ReturnsNullWithoutCertificates()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["InternalGrpc:Enabled"] = "false",
            })
            .Build();

        var options = InternalGrpcOptions.FromConfiguration(config);
        Assert.False(options.Enabled);
        Assert.Equal(InternalGrpcOptions.DefaultPort, options.Port);
        Assert.Null(options.ValidateAndLoadMaterial(8080, TimeProvider.System));
    }

    [Fact]
    public void InternalGrpcOptions_EnabledWithInvalidConfigOrCertificates_FailsClosed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vital-ag-unit-grpc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var keyPath = Path.Combine(tempDir, "clinical.key");
            File.WriteAllText(keyPath, ValidServiceKey);

            var shortKeyPath = Path.Combine(tempDir, "short.key");
            File.WriteAllText(shortKeyPath, "too-short");

            var (certPath, privKeyPath) = CreateEphemeralServerCertFiles(tempDir, isCa: false, includeEku: true, includeSan: true, expired: false);
            var (caCertPath, caKeyPath) = CreateEphemeralServerCertFiles(tempDir, isCa: true, includeEku: true, includeSan: true, expired: false, prefix: "ca");
            var (expCertPath, expKeyPath) = CreateEphemeralServerCertFiles(tempDir, isCa: false, includeEku: true, includeSan: true, expired: true, prefix: "exp");

            // 1. Port collision with HTTP port.
            Assert.Throws<InvalidOperationException>(() =>
                BuildOptions(8080, certPath, privKeyPath, keyPath).ValidateAndLoadMaterial(8080, TimeProvider.System));

            // 2. Legacy inline key rejected.
            var legacyCfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["InternalGrpc:Enabled"] = "true",
                    ["InternalGrpc:Port"] = "8094",
                    ["InternalGrpc:ServerCertificatePath"] = certPath,
                    ["InternalGrpc:ServerPrivateKeyPath"] = privKeyPath,
                    ["InternalGrpc:InternalServiceKey"] = ValidServiceKey,
                    ["InternalGrpc:Consumers:Clinical:ServiceKeyFilePath"] = keyPath,
                })
                .Build();
            Assert.Throws<InvalidOperationException>(() =>
                InternalGrpcOptions.FromConfiguration(legacyCfg).ValidateAndLoadMaterial(8080, TimeProvider.System));

            // 3. Unknown consumer rejected.
            var unknownConsumerCfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["InternalGrpc:Enabled"] = "true",
                    ["InternalGrpc:Port"] = "8094",
                    ["InternalGrpc:ServerCertificatePath"] = certPath,
                    ["InternalGrpc:ServerPrivateKeyPath"] = privKeyPath,
                    ["InternalGrpc:Consumers:OtherService:ServiceKeyFilePath"] = keyPath,
                })
                .Build();
            Assert.Throws<InvalidOperationException>(() =>
                InternalGrpcOptions.FromConfiguration(unknownConsumerCfg).ValidateAndLoadMaterial(8080, TimeProvider.System));

            // 4. Short key rejected.
            Assert.Throws<InvalidOperationException>(() =>
                BuildOptions(8094, certPath, privKeyPath, shortKeyPath).ValidateAndLoadMaterial(8080, TimeProvider.System));

            // 5. CA cert rejected as server cert.
            Assert.Throws<InvalidOperationException>(() =>
                BuildOptions(8094, caCertPath, caKeyPath, keyPath).ValidateAndLoadMaterial(8080, TimeProvider.System));

            // 6. Expired cert rejected.
            Assert.Throws<InvalidOperationException>(() =>
                BuildOptions(8094, expCertPath, expKeyPath, keyPath).ValidateAndLoadMaterial(8080, TimeProvider.System));

            // 7. Valid config succeeds and loads cert + fingerprint.
            using var material = BuildOptions(8094, certPath, privKeyPath, keyPath)
                .ValidateAndLoadMaterial(8080, TimeProvider.System);
            Assert.NotNull(material);
            Assert.Equal(8094, material!.Port);
            Assert.True(material.ServerCertificate.HasPrivateKey);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static InternalGrpcOptions BuildOptions(int port, string certPath, string privKeyPath, string keyFilePath)
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["InternalGrpc:Enabled"] = "true",
                ["InternalGrpc:Port"] = port.ToString(),
                ["InternalGrpc:ServerCertificatePath"] = certPath,
                ["InternalGrpc:ServerPrivateKeyPath"] = privKeyPath,
                ["InternalGrpc:Consumers:Clinical:ServiceKeyFilePath"] = keyFilePath,
            })
            .Build();
        return InternalGrpcOptions.FromConfiguration(cfg);
    }

    private static (string CertPath, string KeyPath) CreateEphemeralServerCertFiles(
        string dir,
        bool isCa,
        bool includeEku,
        bool includeSan,
        bool expired,
        string prefix = "srv")
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(isCa, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));

        if (includeEku)
        {
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        }

        if (includeSan)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            req.CertificateExtensions.Add(san.Build());
        }

        var now = DateTimeOffset.UtcNow;
        var notBefore = expired ? now.AddDays(-10) : now.AddMinutes(-5);
        var notAfter = expired ? now.AddDays(-1) : now.AddDays(5);
        using var cert = req.CreateSelfSigned(notBefore, notAfter);

        var certPath = Path.Combine(dir, $"{prefix}.crt");
        var keyPath = Path.Combine(dir, $"{prefix}.key");
        File.WriteAllText(certPath, cert.ExportCertificatePem());
        File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
        return (certPath, keyPath);
    }

    private static (AgendaReferenceGrpcService Service, RecordingLogger<AgendaReferenceGrpcService> Logger) CreateGrpcService(
        SpyAppointmentRepository repo)
    {
        var fingerprint = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ValidServiceKey));
        var authenticator = new InternalGrpcConsumerAuthenticator([(InternalGrpcOptions.ClinicalConsumerId, fingerprint)]);
        var options = new InternalGrpcOptions { Enabled = true, Port = InternalGrpcOptions.DefaultPort };
        var logger = new RecordingLogger<AgendaReferenceGrpcService>();
        var service = new AgendaReferenceGrpcService(new GetAppointmentReferenceUseCase(repo), authenticator, options, logger);
        return (service, logger);
    }

    private static Appointment CreateAppointmentInStatus(DomainAppointmentStatus targetStatus)
    {
        var now = DateTimeOffset.UtcNow;
        var (appointment, _) = Appointment.Create(
            Guid.NewGuid(),
            TestFixtures.NorteTenantId,
            TestFixtures.Pat0101Id,
            TestFixtures.MendozaNorteId,
            now.AddDays(1),
            30,
            "Consulta",
            TestFixtures.AdminNorteId,
            "Admin",
            now);

        if (targetStatus != DomainAppointmentStatus.PROGRAMADA)
        {
            appointment.TransitionStatus(targetStatus, TestFixtures.AdminNorteId, "Admin", null, now.AddMinutes(1));
        }

        return appointment;
    }

    private static ServerCallContext CreateServerCallContext(
        bool isHttps,
        int localPort,
        Metadata? headers = null,
        CancellationToken cancellationToken = default)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Scheme = isHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        httpContext.Connection.LocalPort = localPort;
        return new TestServerCallContext(httpContext, headers ?? [], cancellationToken);
    }

    private sealed class SpyAppointmentRepository : IAppointmentRepository
    {
        public List<Appointment> Items { get; } = [];
        public Appointment? OverrideReturnedAppointment { get; set; }
        public Exception? ExceptionToThrow { get; set; }
        public int GetByIdCallCount { get; private set; }
        public bool LastIncludeHistory { get; private set; }

        public Task<Appointment?> GetByIdAsync(
            Guid tenantId,
            Guid appointmentId,
            bool includeHistory,
            CancellationToken cancellationToken = default)
        {
            GetByIdCallCount++;
            LastIncludeHistory = includeHistory;

            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            if (OverrideReturnedAppointment is not null)
            {
                return Task.FromResult<Appointment?>(OverrideReturnedAppointment);
            }

            return Task.FromResult(Items.FirstOrDefault(a => a.TenantId == tenantId && a.Id == appointmentId));
        }

        public Task<IReadOnlyList<Appointment>> ListAsync(AppointmentQueryFilter filter, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Appointment>> ListActiveBySpecialistInRangeAsync(Guid tenantId, Guid specialistId, DateTimeOffset startUtc, DateTimeOffset endUtc, Guid? excludeAppointmentId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Appointment>> ListFutureActiveBySpecialistAsync(Guid tenantId, Guid specialistId, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Appointment>> ListFutureActiveByTenantExcludingSpecialistsAsync(Guid tenantId, IReadOnlySet<Guid> excludedSpecialistIds, DateTimeOffset fromUtc, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyDictionary<DomainAppointmentStatus, int>> CountByStatusAsync(Guid? tenantId, DateTimeOffset? fromUtc, DateTimeOffset? toExclusiveUtc, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<PlatformAppointmentStatusCountsResult> CountPlatformByTenantAndStatusAsync(DateTimeOffset? fromUtc, DateTimeOffset? toExclusiveUtc, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<RepositoryWriteOutcome> AddAsync(Appointment appointment, AppointmentHistoryEntry initialHistory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<RepositoryWriteOutcome> UpdateWithHistoryAsync(Appointment appointment, AppointmentHistoryEntry historyEntry, bool checkClinicClosure = false, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class TestServerCallContext(
        HttpContext httpContext,
        Metadata requestHeaders,
        CancellationToken cancellationToken) : ServerCallContext
    {
        private readonly Dictionary<object, object> _userState = new()
        {
            ["__HttpContext"] = httpContext,
        };

        protected override string MethodCore => "/vital.agenda_reference.v1.AgendaReferenceService/GetAppointmentReference";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "127.0.0.1";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);
        protected override Metadata RequestHeadersCore => requestHeaders;
        protected override CancellationToken CancellationTokenCore => cancellationToken;
        protected override Metadata ResponseTrailersCore { get; } = [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(null, new Dictionary<string, List<AuthProperty>>());
        protected override IDictionary<object, object> UserStateCore => _userState;

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
            throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
