using System.Data.Common;
using Grpc.Core;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Application.UseCases.Appointments;
using Saas.Contracts.AgendaReference.V1;
using DomainAppointmentStatus = Saas.Agenda.Domain.ValueObjects.AppointmentStatus;
using ProtoAppointmentStatus = Saas.Contracts.AgendaReference.V1.AppointmentStatus;

namespace Saas.Agenda.Api.Grpc;

internal sealed class AgendaReferenceGrpcService(
    GetAppointmentReferenceUseCase useCase,
    InternalGrpcConsumerAuthenticator authenticator,
    InternalGrpcOptions options,
    ILogger<AgendaReferenceGrpcService> logger)
    : AgendaReferenceService.AgendaReferenceServiceBase
{
    private const int MaxCorrelationIdLength = 64;

    public override async Task<GetAppointmentReferenceResponse> GetAppointmentReference(
        GetAppointmentReferenceRequest request,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        var httpContext = context.GetHttpContext();
        var correlationId = ResolveCorrelationId(context.RequestHeaders, httpContext);

        EnsureTlsAndInternalListener(httpContext, correlationId);
        AuthenticateConsumer(context.RequestHeaders, correlationId);

        var tenantId = ParseRequiredUuid(request.TenantId, "tenant_id", "AGENDA_INVALID_TENANT_ID");
        var appointmentId = ParseRequiredUuid(request.AppointmentId, "appointment_id", "AGENDA_INVALID_APPOINTMENT_ID");

        var result = await ExecuteLookupAsync(tenantId, appointmentId, correlationId, context.CancellationToken);

        return result.Status switch
        {
            AppointmentReferenceLookupStatus.NotFound => throw new RpcException(new Status(
                StatusCode.NotFound,
                "[AGENDA_APPOINTMENT_NOT_FOUND] Appointment was not found.")),

            AppointmentReferenceLookupStatus.Found when result.Reference is not null =>
                MapResponse(result.Reference, correlationId),

            _ => ThrowInconsistentReference(tenantId, appointmentId, correlationId),
        };
    }

    private void EnsureTlsAndInternalListener(HttpContext httpContext, string correlationId)
    {
        var localPort = httpContext.Connection.LocalPort;
        var wrongPort = options.Port > 0 && localPort != 0 && localPort != options.Port;
        if (!httpContext.Request.IsHttps || wrongPort)
        {
            logger.LogWarning(
                "Rejected AgendaReferenceService call due to insecure transport or non-internal listener (IsHttps={IsHttps}, LocalPort={LocalPort}, CorrelationId={CorrelationId}).",
                httpContext.Request.IsHttps,
                localPort,
                correlationId);
            throw new RpcException(new Status(
                StatusCode.PermissionDenied,
                "[AGENDA_INSECURE_TRANSPORT] Agenda internal gRPC requires HTTPS/TLS on the internal listener."));
        }
    }

    private void AuthenticateConsumer(Metadata? headers, string correlationId)
    {
        try
        {
            var consumerId = authenticator.EnsureAuthenticated(headers);
            logger.LogDebug(
                "Authenticated internal consumer {ConsumerId} for GetAppointmentReference (CorrelationId={CorrelationId}).",
                consumerId,
                correlationId);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated)
        {
            logger.LogWarning(
                "Rejected unauthenticated GetAppointmentReference call (CorrelationId={CorrelationId}).",
                correlationId);
            throw;
        }
    }

    private async Task<AppointmentReferenceLookupResult> ExecuteLookupAsync(
        Guid tenantId,
        Guid appointmentId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await useCase.ExecuteAsync(tenantId, appointmentId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                "GetAppointmentReference request cancelled by caller (TenantId={TenantId}, AppointmentId={AppointmentId}, CorrelationId={CorrelationId}).",
                tenantId,
                appointmentId,
                correlationId);
            throw new RpcException(new Status(
                StatusCode.Cancelled,
                "[AGENDA_REQUEST_CANCELLED] Request was cancelled by caller."));
        }
        catch (TenantDatabaseUnavailableException ex)
        {
            logger.LogError(
                "GetAppointmentReference failed closed due to tenant database unavailability (ErrorCode={ErrorCode}, TenantId={TenantId}, CorrelationId={CorrelationId}).",
                ex.ErrorCode,
                tenantId,
                correlationId);
            throw new RpcException(new Status(
                StatusCode.Unavailable,
                "[AGENDA_PERSISTENCE_UNAVAILABLE] Appointment persistence is currently unavailable."));
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            logger.LogError(
                "GetAppointmentReference failed closed due to persistence error (ExceptionType={ExceptionType}, TenantId={TenantId}, CorrelationId={CorrelationId}).",
                ex.GetType().Name,
                tenantId,
                correlationId);
            throw new RpcException(new Status(
                StatusCode.Unavailable,
                "[AGENDA_PERSISTENCE_UNAVAILABLE] Appointment persistence is currently unavailable."));
        }
    }

    private GetAppointmentReferenceResponse MapResponse(AppointmentReferenceDto reference, string correlationId)
    {
        var protoStatus = MapStatus(reference.Status, reference.TenantId, reference.AppointmentId, correlationId);

        return new GetAppointmentReferenceResponse
        {
            TenantId = reference.TenantId.ToString("D"),
            AppointmentId = reference.AppointmentId.ToString("D"),
            PatientId = reference.PatientId.ToString("D"),
            SpecialistId = reference.SpecialistId.ToString("D"),
            Status = protoStatus,
        };
    }

    private ProtoAppointmentStatus MapStatus(
        DomainAppointmentStatus status,
        Guid tenantId,
        Guid appointmentId,
        string correlationId)
    {
        return status switch
        {
            DomainAppointmentStatus.PROGRAMADA => ProtoAppointmentStatus.Programada,
            DomainAppointmentStatus.CONFIRMADA => ProtoAppointmentStatus.Confirmada,
            DomainAppointmentStatus.EN_CURSO => ProtoAppointmentStatus.EnCurso,
            DomainAppointmentStatus.COMPLETADA => ProtoAppointmentStatus.Completada,
            DomainAppointmentStatus.CANCELADA => ProtoAppointmentStatus.Cancelada,
            DomainAppointmentStatus.NO_ASISTIO => ProtoAppointmentStatus.NoAsistio,
            _ => ThrowUnmappedStatus(tenantId, appointmentId, correlationId),
        };
    }

    private GetAppointmentReferenceResponse ThrowInconsistentReference(
        Guid tenantId,
        Guid appointmentId,
        string correlationId)
    {
        logger.LogError(
            "GetAppointmentReference detected inconsistent appointment identifiers (TenantId={TenantId}, AppointmentId={AppointmentId}, CorrelationId={CorrelationId}).",
            tenantId,
            appointmentId,
            correlationId);
        throw new RpcException(new Status(
            StatusCode.Unavailable,
            "[AGENDA_REFERENCE_INCONSISTENT] Appointment reference data failed integrity verification."));
    }

    private ProtoAppointmentStatus ThrowUnmappedStatus(
        Guid tenantId,
        Guid appointmentId,
        string correlationId)
    {
        logger.LogError(
            "GetAppointmentReference encountered unmapped appointment status (TenantId={TenantId}, AppointmentId={AppointmentId}, CorrelationId={CorrelationId}).",
            tenantId,
            appointmentId,
            correlationId);
        throw new RpcException(new Status(
            StatusCode.Unavailable,
            "[AGENDA_REFERENCE_INCONSISTENT] Appointment status could not be mapped."));
    }

    private static Guid ParseRequiredUuid(string? raw, string fieldName, string errorCode)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            !string.Equals(raw, raw.Trim(), StringComparison.Ordinal) ||
            !Guid.TryParse(raw, out var parsed) ||
            parsed == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"[{errorCode}] Field '{fieldName}' must be a valid non-empty UUID."));
        }

        return parsed;
    }

    private static string ResolveCorrelationId(Metadata? headers, HttpContext httpContext)
    {
        var headerValue = headers?
            .FirstOrDefault(h => !h.IsBinary &&
                                 string.Equals(h.Key, InternalGrpcOptions.CorrelationIdHeaderName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

        if (!string.IsNullOrWhiteSpace(headerValue))
        {
            var sanitized = headerValue.Trim()
                .Replace("\r", string.Empty, StringComparison.Ordinal)
                .Replace("\n", string.Empty, StringComparison.Ordinal);

            if (sanitized.Length > 0)
            {
                return sanitized.Length <= MaxCorrelationIdLength
                    ? sanitized
                    : sanitized[..MaxCorrelationIdLength];
            }
        }

        return httpContext.TraceIdentifier;
    }
}
