namespace Saas.Agenda.Domain.Entities;

public sealed class ClinicScheduleClosure
{
    private ClinicScheduleClosure() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public DateOnly DateGmt6 { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public Guid UpdatedByAccountId { get; private set; }
    public string UpdatedByName { get; private set; } = string.Empty;
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static ClinicScheduleClosure Create(
        Guid id,
        Guid tenantId,
        DateOnly dateGmt6,
        string reason,
        Guid updatedByAccountId,
        string updatedByName,
        DateTimeOffset updatedAtUtc)
    {
        return new ClinicScheduleClosure
        {
            Id = id,
            TenantId = tenantId,
            DateGmt6 = dateGmt6,
            Reason = reason,
            UpdatedByAccountId = updatedByAccountId,
            UpdatedByName = updatedByName,
            UpdatedAtUtc = updatedAtUtc.ToUniversalTime(),
        };
    }
}
