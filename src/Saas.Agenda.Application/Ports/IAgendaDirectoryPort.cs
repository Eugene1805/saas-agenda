using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.Ports;

public sealed record SpecialistLookupResult(
    bool DirectoryUnavailable,
    SpecialistSummary? Specialist)
{
    public static SpecialistLookupResult Found(SpecialistSummary specialist) => new(false, specialist);
    public static SpecialistLookupResult NotFound() => new(false, null);
    public static SpecialistLookupResult Unavailable() => new(true, null);
}

public enum ClinicActorAuthority { Allowed, Denied, Unavailable }

public interface IAgendaDirectoryPort
{
    Task<ClinicActorAuthority> ValidateActorAsync(AgendaActorContext actor, CancellationToken cancellationToken) =>
        Task.FromResult(ClinicActorAuthority.Allowed);

    Task<ClinicActorAuthority> ValidateAuxiliaryLinkAsync(
        Guid tenantId,
        Guid auxiliaryAccountId,
        Guid specialistId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ClinicActorAuthority.Allowed);

    Task<SpecialistLookupResult> GetSpecialistAsync(
        Guid tenantId,
        Guid specialistId,
        CancellationToken cancellationToken = default);
}
