using Grpc.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.ValueObjects;
using Saas.Contracts.IdentityDirectory.V1;

namespace Saas.Agenda.Infrastructure.Directory;

internal sealed class GrpcAgendaDirectoryAdapter(
    IdentityDirectoryService.IdentityDirectoryServiceClient client,
    IOptions<DirectoryOptions> optionsAccessor,
    ILogger<GrpcAgendaDirectoryAdapter> logger) : IAgendaDirectoryPort
{
    public async Task<SpecialistLookupResult> GetSpecialistAsync(
        Guid tenantId,
        Guid specialistId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty || specialistId == Guid.Empty)
        {
            return SpecialistLookupResult.NotFound();
        }

        var opts = optionsAccessor.Value;
        if (opts.SimulateUnavailable)
        {
            return SpecialistLookupResult.Unavailable();
        }

        Metadata? headers = null;
        var resolvedKey = opts.ResolveInternalServiceKey();
        if (!string.IsNullOrWhiteSpace(resolvedKey))
        {
            headers = new Metadata
            {
                { "x-internal-service-key", resolvedKey },
            };
        }

        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, opts.TimeoutSeconds));
        var request = new GetSpecialistRequest
        {
            TenantId = tenantId.ToString("D"),
            SpecialistId = specialistId.ToString("D"),
        };

        try
        {
            var response = await client.GetSpecialistAsync(
                request,
                headers,
                deadline,
                cancellationToken).ResponseAsync;

            if (!Guid.TryParse(response.TenantId, out var parsedTenantId) ||
                !Guid.TryParse(response.SpecialistId, out var parsedSpecialistId) ||
                parsedTenantId != tenantId ||
                parsedSpecialistId != specialistId)
            {
                logger.LogWarning(
                    "IdentityDirectory devolvió identificadores incompatibles para TenantId={TenantId}, SpecialistId={SpecialistId}. Aplicando fallo cerrado.",
                    tenantId,
                    specialistId);
                return SpecialistLookupResult.Unavailable();
            }

            var specialty = string.IsNullOrWhiteSpace(response.Specialty)
                ? null
                : response.Specialty;

            return SpecialistLookupResult.Found(new SpecialistSummary(
                parsedSpecialistId,
                parsedTenantId,
                response.FullName,
                specialty,
                response.Active));
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.FailedPrecondition)
        {
            if (ex.StatusCode == StatusCode.FailedPrecondition)
            {
                logger.LogWarning(
                    "IdentityDirectory rechazó SpecialistId={SpecialistId} en TenantId={TenantId} por rol incompatible (FailedPrecondition).",
                    specialistId,
                    tenantId);
            }

            return SpecialistLookupResult.NotFound();
        }
        catch (RpcException ex)
        {
            logger.LogWarning(
                ex,
                "Fallo al consultar GetSpecialist en IdentityDirectory para TenantId={TenantId}, SpecialistId={SpecialistId} (gRPC StatusCode={StatusCode}). Aplicando fallo cerrado.",
                tenantId,
                specialistId,
                ex.StatusCode);
            return SpecialistLookupResult.Unavailable();
        }
    }
}
