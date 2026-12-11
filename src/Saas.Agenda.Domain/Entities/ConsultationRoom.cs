using Saas.Agenda.Domain.Common;

namespace Saas.Agenda.Domain.Entities;

public sealed class ConsultationRoom
{
    private ConsultationRoom()
    {
    }

    private ConsultationRoom(
        Guid id,
        Guid tenantId,
        string code,
        string name,
        string? location,
        bool active,
        Guid createdByAccountId,
        string createdByName,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        Code = code;
        Name = name;
        Location = location;
        Active = active;
        CreatedByAccountId = createdByAccountId;
        CreatedByName = createdByName;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Location { get; private set; }
    public bool Active { get; private set; }
    public Guid CreatedByAccountId { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static Result<ConsultationRoom> Create(
        Guid id,
        Guid tenantId,
        string? code,
        string? name,
        string? location,
        Guid actorAccountId,
        string actorName,
        DateTimeOffset utcNow)
    {
        var validation = ValidateFields(code, name, location);
        if (validation.IsFailure)
        {
            return Result.Failure<ConsultationRoom>(validation.Error);
        }

        var (normCode, normName, normLoc) = validation.Value;
        return Result.Success(new ConsultationRoom(
            id,
            tenantId,
            normCode,
            normName,
            normLoc,
            active: true,
            actorAccountId,
            NormalizeActor(actorName),
            utcNow,
            utcNow));
    }

    public Result Update(string? code, string? name, string? location, DateTimeOffset utcNow)
    {
        var validation = ValidateFields(code, name, location);
        if (validation.IsFailure)
        {
            return Result.Failure(validation.Error);
        }

        var (normCode, normName, normLoc) = validation.Value;
        Code = normCode;
        Name = normName;
        Location = normLoc;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public void SetActive(bool active, DateTimeOffset utcNow)
    {
        Active = active;
        UpdatedAtUtc = utcNow;
    }

    private static Result<(string Code, string Name, string? Location)> ValidateFields(
        string? code,
        string? name,
        string? location)
    {
        var normCode = code?.Trim().ToUpperInvariant() ?? string.Empty;
        var normName = name?.Trim() ?? string.Empty;
        var normLoc = string.IsNullOrWhiteSpace(location) ? null : location.Trim();

        if (string.IsNullOrEmpty(normCode) || normCode.Length > 40)
        {
            return Result.Failure<(string, string, string?)>(new DomainError(
                "INVALID_ROOM_CODE",
                "El identificador del consultorio es obligatorio (maximo 40 caracteres).",
                400));
        }

        if (string.IsNullOrEmpty(normName) || normName.Length > 120)
        {
            return Result.Failure<(string, string, string?)>(new DomainError(
                "INVALID_ROOM_NAME",
                "El nombre del consultorio es obligatorio (maximo 120 caracteres).",
                400));
        }

        if (normLoc is not null && normLoc.Length > 160)
        {
            return Result.Failure<(string, string, string?)>(new DomainError(
                "INVALID_ROOM_LOCATION",
                "La ubicacion del consultorio no puede exceder 160 caracteres.",
                400));
        }

        return Result.Success((normCode, normName, normLoc));
    }

    private static string NormalizeActor(string? actorName) =>
        string.IsNullOrWhiteSpace(actorName) ? "Administrador" : actorName.Trim();
}
