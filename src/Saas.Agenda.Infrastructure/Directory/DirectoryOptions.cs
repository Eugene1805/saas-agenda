using System.Text;

namespace Saas.Agenda.Infrastructure.Directory;

public sealed class SpecialistSeedEntry
{
    public Guid SpecialistId { get; init; }
    public Guid TenantId { get; init; }
    public string FullName { get; init; } = string.Empty;
    public string? Specialty { get; init; }
    public bool Active { get; init; }
}

public sealed class DirectoryOptions
{
    public const string SectionName = "Directory";

    public string Mode { get; init; } = "Local";
    public string GrpcAddress { get; init; } = "https://identity-api:8082";
    public string ServerCaCertificatePath { get; init; } = string.Empty;
    public string InternalServiceKey { get; init; } = string.Empty;
    public string InternalServiceKeyFilePath { get; init; } = string.Empty;
    public int TimeoutSeconds { get; init; } = 3;
    public bool SimulateUnavailable { get; init; }
    public List<SpecialistSeedEntry> Specialists { get; init; } = [];
    public Dictionary<Guid, List<Guid>> AuxiliaryLinks { get; init; } = [];

    public string ResolveInternalServiceKey()
    {
        if (!string.IsNullOrWhiteSpace(InternalServiceKeyFilePath))
        {
            var rawPath = InternalServiceKeyFilePath.Trim();
            if (rawPath.Contains("..", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Directory:InternalServiceKeyFilePath no debe contener segmentos '..'.");
            }

            var fullPath = Path.GetFullPath(rawPath);
            if (!File.Exists(fullPath))
            {
                throw new InvalidOperationException(
                    "El archivo configurado en Directory:InternalServiceKeyFilePath no existe.");
            }

            return File.ReadAllText(fullPath, Encoding.UTF8).Trim();
        }

        return InternalServiceKey.Trim();
    }
}
