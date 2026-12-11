using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Saas.Agenda.Api.Endpoints;
using Saas.Agenda.Api.Grpc;
using Saas.Agenda.Api.OpenApi;
using Saas.Agenda.Infrastructure;
using Saas.Agenda.Infrastructure.Persistence;
using Saas.Agenda.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);
var requireIntegrated = !builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing");

var httpPort = builder.Configuration.GetValue("Ports:Http", 8080);
var internalGrpcOptions = InternalGrpcOptions.FromConfiguration(builder.Configuration);
var grpcMaterial = internalGrpcOptions.ValidateAndLoadMaterial(httpPort, TimeProvider.System);

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(httpPort, listen => listen.Protocols = HttpProtocols.Http1);

    if (grpcMaterial is not null)
    {
        options.Listen(grpcMaterial.BindAddress, grpcMaterial.Port, listen =>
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

builder.Services.AddAgendaInfrastructure(builder.Configuration, requireIntegrated);

JwtSecurityTokenHandler.DefaultMapInboundClaims = false;

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtPublicKeyMaterial>((options, publicKeyMaterial) =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = publicKeyMaterial.CreateTokenValidationParameters();
    });

builder.Services.AddAuthorization();
builder.Services.AddExceptionHandler<TenantDatabaseExceptionHandler>();
builder.Services.AddProblemDetails();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173", "http://127.0.0.1:5173", "http://localhost:4173", "http://127.0.0.1:4173"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("VitalFrontend", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

builder.Services.AddAgendaOpenApi();

WebApplication app;
try
{
    app = builder.Build();
}
catch
{
    grpcMaterial?.Dispose();
    throw;
}

if (grpcMaterial is not null)
{
    app.Lifetime.ApplicationStopped.Register(grpcMaterial.Dispose);
}

await InitializeDatabaseWithRetryAsync(app.Services, requireIntegrated, app.Logger);

app.UseExceptionHandler();
app.UseCors("VitalFrontend");
app.UseAuthentication();
app.UseAuthorization();

app.MapAgendaOpenApi();
app.MapHealthEndpoints();
app.MapAppointmentEndpoints();
app.MapScheduleEndpoints();
app.MapFacilityEndpoints();
app.MapMetricsEndpoints();

if (grpcMaterial is not null)
{
    app.MapGrpcService<TenantPreparationGrpcService>().AllowAnonymous().RequireHost($"*:{grpcMaterial.Port}");
    app.MapGrpcService<AgendaReferenceGrpcService>()
        .AllowAnonymous()
        .RequireHost($"*:{grpcMaterial.Port}");

    app.Logger.LogInformation(
        "Saas.Agenda.Api internal TLS gRPC provider enabled (Port={GrpcPort}, TlsEnabled=true).",
        grpcMaterial.Port);
}

app.Run();

static async Task InitializeDatabaseWithRetryAsync(
    IServiceProvider services,
    bool isProduction,
    ILogger logger)
{
    const int maxAttempts = 10;
    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var initializer = scope.ServiceProvider.GetRequiredService<AgendaDbInitializer>();
            await initializer.InitializeConfiguredTenantsAsync(isProduction);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && attempt < maxAttempts)
        {
            logger.LogWarning(
                ex,
                "Base de datos aún no disponible al inicializar Agenda (intento {Attempt}/{MaxAttempts}).",
                attempt,
                maxAttempts);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

public partial class Program;
