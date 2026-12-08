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
    public async Task<ClinicActorAuthority> ValidateActorAsync(AgendaActorContext actor, CancellationToken cancellationToken)
    {
        if (actor.TenantId is not Guid tenantId || tenantId == Guid.Empty || actor.AccountId == Guid.Empty)
        {
            return ClinicActorAuthority.Denied;
        }

        var opts = optionsAccessor.Value;
        var key = opts.ResolveInternalServiceKey();
        if (opts.SimulateUnavailable || string.IsNullOrWhiteSpace(key))
        {
            return ClinicActorAuthority.Unavailable;
        }

        try
        {
            using var call = client.GetAccountAuthorizationContextAsync(new GetAccountAuthorizationContextRequest
            {
                TenantId = tenantId.ToString("D"),
                AccountId = actor.AccountId.ToString("D")
            }, new Metadata { { "x-internal-service-key", key } },
                DateTime.UtcNow.AddSeconds(Math.Clamp(opts.TimeoutSeconds, 1, 60)), cancellationToken);
            var reply = await call.ResponseAsync;
            if (!Guid.TryParseExact(reply.TenantId, "D", out var returnedTenant) || returnedTenant != tenantId ||
                !Guid.TryParseExact(reply.AccountId, "D", out var returnedAccount) || returnedAccount != actor.AccountId ||
                !Enum.IsDefined(reply.Role) || reply.Role == OrganizationalRole.Unspecified)
            {
                return ClinicActorAuthority.Unavailable;
            }

            var role = actor.Role switch
            {
                OrgRole.ADMIN_CLINICA => OrganizationalRole.AdminClinica,
                OrgRole.ESPECIALISTA => OrganizationalRole.Especialista,
                OrgRole.AUXILIAR => OrganizationalRole.Auxiliar,
                _ => OrganizationalRole.Unspecified
            };
            return reply.Active && !reply.MustChangePassword && reply.Role == role
                ? ClinicActorAuthority.Allowed
                : ClinicActorAuthority.Denied;
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested && ex.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied)
        {
            return ClinicActorAuthority.Denied;
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Identity account authority check failed with {StatusCode}.", ex.StatusCode);
            return ClinicActorAuthority.Unavailable;
        }
    }

    public async Task<ClinicActorAuthority> ValidateAuxiliaryLinkAsync(
        Guid tenantId,
        Guid auxiliaryAccountId,
        Guid specialistId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty || auxiliaryAccountId == Guid.Empty || specialistId == Guid.Empty)
        {
            return ClinicActorAuthority.Denied;
        }

        var opts = optionsAccessor.Value;
        var key = opts.ResolveInternalServiceKey();
        if (opts.SimulateUnavailable || string.IsNullOrWhiteSpace(key))
        {
            return ClinicActorAuthority.Unavailable;
        }

        try
        {
            using var call = client.GetAccountAuthorizationContextAsync(new GetAccountAuthorizationContextRequest
            {
                TenantId = tenantId.ToString("D"),
                AccountId = auxiliaryAccountId.ToString("D")
            }, new Metadata { { "x-internal-service-key", key } },
                DateTime.UtcNow.AddSeconds(Math.Clamp(opts.TimeoutSeconds, 1, 60)), cancellationToken);
            var reply = await call.ResponseAsync;
            if (!Guid.TryParseExact(reply.TenantId, "D", out var returnedTenant) || returnedTenant != tenantId ||
                !Guid.TryParseExact(reply.AccountId, "D", out var returnedAccount) || returnedAccount != auxiliaryAccountId ||
                !Enum.IsDefined(reply.Role) || reply.Role == OrganizationalRole.Unspecified)
            {
                return ClinicActorAuthority.Unavailable;
            }

            if (!reply.Active || reply.MustChangePassword || reply.Role != OrganizationalRole.Auxiliar)
            {
                return ClinicActorAuthority.Denied;
            }

            var isLinked = reply.LinkedSpecialistIds.Any(rawId =>
                Guid.TryParseExact(rawId, "D", out var linkedId) && linkedId == specialistId);

            return isLinked ? ClinicActorAuthority.Allowed : ClinicActorAuthority.Denied;
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested && ex.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied)
        {
            return ClinicActorAuthority.Denied;
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Identity auxiliary link check failed with {StatusCode}.", ex.StatusCode);
            return ClinicActorAuthority.Unavailable;
        }
    }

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
