using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Application.UseCases.Appointments;
using Saas.Agenda.Application.UseCases.Facilities;
using Saas.Agenda.Application.UseCases.Metrics;
using Saas.Agenda.Application.UseCases.Schedules;
using Saas.Agenda.Infrastructure.AccessControl;
using Saas.Agenda.Infrastructure.Directory;
using Saas.Agenda.Infrastructure.Persistence;
using Saas.Agenda.Infrastructure.Persistence.Repositories;
using Saas.Agenda.Infrastructure.Persistence.Tenancy;
using Saas.Agenda.Infrastructure.Platform;
using Saas.Agenda.Infrastructure.Security;
using Saas.Contracts.PlatformIdentity.V1;
using Saas.Contracts.ClinicalAccess.V1;
using Saas.Contracts.IdentityDirectory.V1;

namespace Saas.Agenda.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddAgendaInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isProduction = false)
    {
        var jwtSection = configuration.GetSection(JwtOptions.SectionName);
        if (!string.IsNullOrWhiteSpace(jwtSection["SigningKey"]))
        {
            throw new InvalidOperationException(
                "IDENTITY-SEC-01: La configuración heredada Jwt:SigningKey (HS256) ya no es admitida. Configura Jwt:PublicKeyPem o Jwt:PublicKeyPemPath.");
        }

        if (!string.IsNullOrWhiteSpace(jwtSection["PrivateKeyPem"]) ||
            !string.IsNullOrWhiteSpace(jwtSection["PrivateKeyPemPath"]))
        {
            throw new InvalidOperationException(
                "IDENTITY-SEC-01: saas-agenda es un servicio consumidor y no debe recibir Jwt:PrivateKeyPem ni Jwt:PrivateKeyPemPath.");
        }

        services.Configure<JwtOptions>(jwtSection);
        var jwtOptions = jwtSection.Get<JwtOptions>() ?? new JwtOptions();
        services.AddSingleton(JwtPublicKeyMaterial.Create(jwtOptions));
        services.Configure<PlatformOptions>(configuration.GetSection(PlatformOptions.SectionName));
        var directorySection = configuration.GetSection(DirectoryOptions.SectionName);
        services.Configure<DirectoryOptions>(directorySection);
        var directoryOptions = directorySection.Get<DirectoryOptions>() ?? new DirectoryOptions();
        services.Configure<AccessControlOptions>(configuration.GetSection(AccessControlOptions.SectionName));
        var databasesSection = configuration.GetSection(TenantDatabasesOptions.SectionName);
        services.Configure<TenantDatabasesOptions>(databasesSection);
        if (isProduction)
        {
            services.AddOptions<TenantDatabasesOptions>()
                .Validate(options => options.RequireVerifyFull && options.EnforceDestinationPolicy &&
                    options.ExpectedDatabaseName == TenantDatabasesOptions.DefaultDatabaseName &&
                    options.ExpectedUsername == TenantDatabasesOptions.DefaultUsername,
                    "Production requires VerifyFull and the service-private PostgreSQL destination.")
                .ValidateOnStart();
        }

        services.AddSingleton<PostgreSqlTlsTrustResolver>();
        services.AddSingleton<ITenantConnectionResolver, TenantConnectionResolver>();
        services.AddSingleton<TenantDataSourcePool>();
        services.AddSingleton<ITenantAgendaDbContextFactory, NpgsqlTenantAgendaDbContextFactory>();
        services.AddSingleton<ITenantDatabaseMigratorPort, EfTenantDatabaseMigrator>();
        services.AddScoped<TenantAgendaDbContextAccessor>();

        services.AddSingleton<IClockPort, SystemClockAdapter>();
        services.AddScoped<IAppointmentRepository, EfAppointmentRepository>();
        services.AddScoped<IScheduleRepository, EfScheduleRepository>();
        services.AddScoped<IFacilityRepository, EfFacilityRepository>();
        if (InternalGrpcClient<TenantAccessService.TenantAccessServiceClient>.IsIntegrated(configuration, "Platform", isProduction))
        {
            InternalGrpcClient<TenantAccessService.TenantAccessServiceClient>.Register(services, configuration, "Platform");
            services.AddScoped<ITenantAccessStatePort, GrpcTenantAccessStateAdapter>();
        }
        else
        {
            services.AddScoped<ITenantAccessStatePort, LocalTenantAccessStateAdapter>();
        }

        if (InternalGrpcClient<IdentityDirectoryService.IdentityDirectoryServiceClient>.IsIntegrated(configuration, "Directory", isProduction))
        {
            var serviceKey = directoryOptions.ResolveInternalServiceKey();
            if (string.IsNullOrWhiteSpace(serviceKey) ||
                Encoding.UTF8.GetByteCount(serviceKey) < 32)
            {
                throw new InvalidOperationException(
                    "Directory:InternalServiceKey (o InternalServiceKeyFilePath) debe tener al menos 32 bytes UTF-8 cuando Directory:Mode=Grpc.");
            }

            services.AddSingleton(sp =>
            {
                var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("IdentityDirectoryGrpcChannel");
                var channel = GrpcTlsChannelFactory.CreateChannel(
                    directoryOptions.GrpcAddress,
                    directoryOptions.ServerCaCertificatePath,
                    logger);
                return new IdentityDirectoryService.IdentityDirectoryServiceClient(channel);
            });
            services.AddScoped<IAgendaDirectoryPort, GrpcAgendaDirectoryAdapter>();
        }
        else
        {
            services.AddScoped<IAgendaDirectoryPort, LocalAgendaDirectoryAdapter>();
        }
        if (InternalGrpcClient<ClinicalAccessService.ClinicalAccessServiceClient>.IsIntegrated(configuration, "AccessControl", isProduction))
        {
            InternalGrpcClient<ClinicalAccessService.ClinicalAccessServiceClient>.Register(services, configuration, "AccessControl");
            services.AddScoped<IAgendaAccessControlPort, GrpcAgendaAccessControlAdapter>();
        }
        else
        {
            services.AddScoped<IAgendaAccessControlPort, LocalAgendaAccessControlAdapter>();
        }
        services.AddScoped<AgendaDbInitializer>();

        services.AddScoped<ListAppointmentsUseCase>();
        services.AddScoped<GetAppointmentByIdUseCase>();
        services.AddScoped<GetAppointmentReferenceUseCase>();
        services.AddScoped<CreateAppointmentUseCase>();
        services.AddScoped<RescheduleAppointmentUseCase>();
        services.AddScoped<TransitionAppointmentStatusUseCase>();

        services.AddScoped<GetClinicScheduleUseCase>();
        services.AddScoped<UpdateClinicScheduleUseCase>();
        services.AddScoped<ListClinicClosuresUseCase>();
        services.AddScoped<CreateClinicClosureUseCase>();
        services.AddScoped<DeleteClinicClosureUseCase>();
        services.AddScoped<GetSpecialistScheduleUseCase>();
        services.AddScoped<UpdateSpecialistScheduleUseCase>();
        services.AddScoped<UpsertSpecialistExceptionUseCase>();
        services.AddScoped<DeleteSpecialistExceptionUseCase>();
        services.AddScoped<GetSpecialistAvailabilityUseCase>();

        services.AddScoped<GetClinicAgendaMetricsUseCase>();
        services.AddScoped<GetPlatformAgendaMetricsUseCase>();
        services.AddScoped<GetClinicOperatingRoomMetricsUseCase>();
        services.AddScoped<ManageConsultationRoomsUseCase>();
        services.AddScoped<ManageOperatingRoomsUseCase>();
        services.AddScoped<ManageOperatingRoomReservationsUseCase>();

        return services;
    }
}
