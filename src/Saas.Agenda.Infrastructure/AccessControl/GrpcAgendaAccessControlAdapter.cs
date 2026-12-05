using Grpc.Core;
using Microsoft.Extensions.Logging;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.ValueObjects;
using Saas.Agenda.Infrastructure.Security;
using Saas.Contracts.ClinicalAccess.V1;

namespace Saas.Agenda.Infrastructure.AccessControl;

internal sealed class GrpcAgendaAccessControlAdapter(
    InternalGrpcClient<ClinicalAccessService.ClinicalAccessServiceClient> transport,
    ILogger<GrpcAgendaAccessControlAdapter> logger) : IAgendaAccessControlPort
{
    public async Task<AccessControlCheckResult> EvaluatePatientAccessAsync(
        Guid actorAccountId, Guid tenantId, OrgRole actorRole, Guid patientId,
        AgendaAccessOperation operation, CancellationToken cancellationToken = default)
    {
        var capability = operation switch
        {
            AgendaAccessOperation.LIST_FILTER => ClinicalAccessCapability.AgendaListAppointments,
            AgendaAccessOperation.READ_APPOINTMENT => ClinicalAccessCapability.AgendaReadAppointment,
            AgendaAccessOperation.MANAGE_APPOINTMENT => ClinicalAccessCapability.AgendaManageAppointment,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        var client = new ClinicalAccessService.ClinicalAccessServiceClient(transport.Channel);
        try
        {
            using var call = client.EvaluatePatientAccessAsync(new EvaluatePatientAccessRequest
            {
                TenantId = tenantId.ToString("D"),
                ActorAccountId = actorAccountId.ToString("D"),
                ClaimedRole = actorRole.ToString(),
                PatientId = patientId.ToString("D"),
                Capability = capability
            }, transport.Call(cancellationToken));
            var reply = await call.ResponseAsync;
            return reply.Outcome switch
            {
                AccessEvaluationOutcome.Allowed when Guid.TryParseExact(reply.ResolvedRecordId, "D", out var resolved) &&
                    resolved != Guid.Empty && ValidBasis(actorRole, reply.AccessBasis) =>
                    AccessControlCheckResult.Allowed(),
                AccessEvaluationOutcome.Denied => Denied(),
                AccessEvaluationOutcome.PatientNotFound => AccessControlCheckResult.PatientNotFound(),
                _ => AccessControlCheckResult.Unavailable()
            };
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested && ex.StatusCode == StatusCode.PermissionDenied)
        {
            return Denied();
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Clinical access evaluation failed with {StatusCode}.", ex.StatusCode);
            return AccessControlCheckResult.Unavailable();
        }
    }

    public async Task<AuthorizedPatientsScopeResult> GetAuthorizedPatientIdsAsync(
        Guid actorAccountId, Guid tenantId, OrgRole actorRole, CancellationToken cancellationToken = default)
    {
        var client = new ClinicalAccessService.ClinicalAccessServiceClient(transport.Channel);
        try
        {
            using var call = client.GetAuthorizedPatientScopeAsync(new GetAuthorizedPatientScopeRequest
            {
                TenantId = tenantId.ToString("D"),
                ActorAccountId = actorAccountId.ToString("D"),
                ClaimedRole = actorRole.ToString(),
                Capability = ClinicalAccessCapability.AgendaListAppointments
            }, transport.Call(cancellationToken));
            return MapScope(actorRole, await call.ResponseAsync);
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested && ex.StatusCode == StatusCode.PermissionDenied)
        {
            return AuthorizedPatientsScopeResult.Denied();
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested && ex.StatusCode == StatusCode.ResourceExhausted)
        {
            return AuthorizedPatientsScopeResult.LimitExceeded();
        }
        catch (RpcException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Clinical access scope failed with {StatusCode}.", ex.StatusCode);
            return AuthorizedPatientsScopeResult.Unavailable();
        }
    }

    private static AuthorizedPatientsScopeResult MapScope(OrgRole role, GetAuthorizedPatientScopeResponse reply)
    {
        var ids = new HashSet<Guid>();
        if (reply.MaxScopeLimit <= 0 || reply.AllowedPatientIds.Count > reply.MaxScopeLimit)
        {
            return AuthorizedPatientsScopeResult.Unavailable();
        }

        foreach (var raw in reply.AllowedPatientIds)
        {
            if (!Guid.TryParseExact(raw, "D", out var id) || id == Guid.Empty || !ids.Add(id))
            {
                return AuthorizedPatientsScopeResult.Unavailable();
            }
        }

        return reply.ScopeKind switch
        {
            AuthorizedScopeKind.AllTenantPatients when role == OrgRole.ADMIN_CLINICA && ids.Count == 0 =>
                AuthorizedPatientsScopeResult.AllTenantPatients(),
            AuthorizedScopeKind.RestrictedPatientSet when ids.Count > 0 => AuthorizedPatientsScopeResult.RestrictedSet(ids),
            AuthorizedScopeKind.Empty when ids.Count == 0 => AuthorizedPatientsScopeResult.RestrictedSet(ids),
            _ => AuthorizedPatientsScopeResult.Unavailable()
        };
    }

    private static AccessControlCheckResult Denied() =>
        AccessControlCheckResult.Denied("FORBIDDEN_CLINICAL_ACCESS", "El actor no tiene acceso clínico vigente.");

    private static bool ValidBasis(OrgRole role, AccessBasis basis) => role switch
    {
        OrgRole.ADMIN_CLINICA => basis == AccessBasis.AdminClinicaAdministrative || basis == AccessBasis.AdminUnassignedInitialAppointment,
        OrgRole.ESPECIALISTA => basis is AccessBasis.PrimarySpecialist or AccessBasis.TreatingSpecialist,
        OrgRole.AUXILIAR => basis == AccessBasis.AuxiliarLinkedSpecialist,
        _ => false
    };
}
