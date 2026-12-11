using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Domain.Entities;

public sealed class OperatingRoomReservation
{
    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 720;

    private OperatingRoomReservation()
    {
    }

    private OperatingRoomReservation(
        Guid id,
        Guid tenantId,
        Guid operatingRoomId,
        Guid specialistId,
        string specialistName,
        Guid requestedByAccountId,
        string requestedByName,
        OrgRole requestedByRole,
        DateTimeOffset reservedStartUtc,
        int durationMinutes,
        string purpose,
        OperatingRoomReservationStatus status,
        DateTimeOffset utcNow)
    {
        Id = id;
        TenantId = tenantId;
        OperatingRoomId = operatingRoomId;
        SpecialistId = specialistId;
        SpecialistName = specialistName;
        RequestedByAccountId = requestedByAccountId;
        RequestedByName = requestedByName;
        RequestedByRole = requestedByRole;
        ReservedStartUtc = reservedStartUtc.ToUniversalTime();
        DurationMinutes = durationMinutes;
        ReservedEndUtc = ReservedStartUtc.AddMinutes(durationMinutes);
        Purpose = purpose;
        Status = status;
        CreatedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid OperatingRoomId { get; private set; }
    public Guid SpecialistId { get; private set; }
    public string SpecialistName { get; private set; } = string.Empty;
    public Guid RequestedByAccountId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public OrgRole RequestedByRole { get; private set; }
    public DateTimeOffset ReservedStartUtc { get; private set; }
    public DateTimeOffset ReservedEndUtc { get; private set; }
    public int DurationMinutes { get; private set; }
    public string Purpose { get; private set; } = string.Empty;
    public OperatingRoomReservationStatus Status { get; private set; }
    public Guid? DecidedByAccountId { get; private set; }
    public string? DecidedByName { get; private set; }
    public string? DecisionNote { get; private set; }
    public DateTimeOffset? DecidedAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static Result<OperatingRoomReservation> Request(
        Guid id,
        Guid tenantId,
        Guid operatingRoomId,
        Guid specialistId,
        string specialistName,
        Guid requestedByAccountId,
        string requestedByName,
        OrgRole requestedByRole,
        DateTimeOffset reservedStartUtc,
        int durationMinutes,
        string? purpose,
        DateTimeOffset utcNow)
    {
        if (operatingRoomId == Guid.Empty || specialistId == Guid.Empty)
        {
            return Result.Failure<OperatingRoomReservation>(new DomainError(
                "INVALID_RESERVATION_TARGET",
                "Debes seleccionar un quirofano y un especialista responsables.",
                400));
        }

        if (durationMinutes < MinDurationMinutes || durationMinutes > MaxDurationMinutes)
        {
            return Result.Failure<OperatingRoomReservation>(new DomainError(
                "INVALID_RESERVATION_DURATION",
                $"La duracion de reserva de quirofano debe estar entre {MinDurationMinutes} y {MaxDurationMinutes} minutos.",
                400));
        }

        var trimmedPurpose = purpose?.Trim() ?? string.Empty;
        if (trimmedPurpose.Length < 5 || trimmedPurpose.Length > 400)
        {
            return Result.Failure<OperatingRoomReservation>(new DomainError(
                "INVALID_RESERVATION_PURPOSE",
                "Indica el motivo o procedimiento del uso de quirofano (5 a 400 caracteres).",
                400));
        }

        return Result.Success(new OperatingRoomReservation(
            id,
            tenantId,
            operatingRoomId,
            specialistId,
            string.IsNullOrWhiteSpace(specialistName) ? "Especialista" : specialistName.Trim(),
            requestedByAccountId,
            string.IsNullOrWhiteSpace(requestedByName) ? "Personal clinico" : requestedByName.Trim(),
            requestedByRole,
            reservedStartUtc,
            durationMinutes,
            trimmedPurpose,
            OperatingRoomReservationStatus.PENDIENTE_CONFIRMACION,
            utcNow));
    }

    public Result Confirm(Guid adminId, string adminName, string? note, DateTimeOffset utcNow)
    {
        if (Status != OperatingRoomReservationStatus.PENDIENTE_CONFIRMACION)
        {
            return Result.Failure(new DomainError(
                "INVALID_RESERVATION_TRANSITION",
                "Solo las solicitudes pendientes pueden confirmarse.",
                409));
        }

        var trimmedNote = TrimNote(note);
        if (trimmedNote is not null && trimmedNote.Length > 400)
        {
            return TooLongNoteError();
        }

        Status = OperatingRoomReservationStatus.CONFIRMADA;
        DecidedByAccountId = adminId;
        DecidedByName = NormalizeName(adminName);
        DecisionNote = trimmedNote ?? "Disponibilidad confirmada por administracion.";
        DecidedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public Result Reject(Guid adminId, string adminName, string? note, DateTimeOffset utcNow)
    {
        if (Status != OperatingRoomReservationStatus.PENDIENTE_CONFIRMACION)
        {
            return Result.Failure(new DomainError(
                "INVALID_RESERVATION_TRANSITION",
                "Solo las solicitudes pendientes pueden rechazarse.",
                409));
        }

        var trimmedNote = TrimNote(note);
        if (string.IsNullOrEmpty(trimmedNote))
        {
            return Result.Failure(new DomainError(
                "REJECTION_REASON_REQUIRED",
                "Indica el motivo del rechazo de disponibilidad de quirofano.",
                400));
        }

        if (trimmedNote.Length > 400)
        {
            return TooLongNoteError();
        }

        Status = OperatingRoomReservationStatus.RECHAZADA;
        DecidedByAccountId = adminId;
        DecidedByName = NormalizeName(adminName);
        DecisionNote = trimmedNote;
        DecidedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public Result Complete(Guid actorId, string actorName, string? note, DateTimeOffset utcNow)
    {
        if (Status != OperatingRoomReservationStatus.CONFIRMADA)
        {
            return Result.Failure(new DomainError(
                "INVALID_RESERVATION_TRANSITION",
                "Solo las reservas confirmadas pueden marcarse como completadas.",
                409));
        }

        var trimmedNote = TrimNote(note);
        if (trimmedNote is not null && trimmedNote.Length > 400)
        {
            return TooLongNoteError();
        }

        Status = OperatingRoomReservationStatus.COMPLETADA;
        DecidedByAccountId = actorId;
        DecidedByName = NormalizeName(actorName);
        DecisionNote = trimmedNote ?? DecisionNote ?? "Uso de quirofano completado.";
        DecidedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    public Result Cancel(Guid actorId, string actorName, string? note, DateTimeOffset utcNow)
    {
        if (Status != OperatingRoomReservationStatus.PENDIENTE_CONFIRMACION &&
            Status != OperatingRoomReservationStatus.CONFIRMADA)
        {
            return Result.Failure(new DomainError(
                "INVALID_RESERVATION_TRANSITION",
                "La reserva ya se encuentra cerrada y no puede cancelarse.",
                409));
        }

        var trimmedNote = TrimNote(note);
        if (trimmedNote is not null && trimmedNote.Length > 400)
        {
            return TooLongNoteError();
        }

        Status = OperatingRoomReservationStatus.CANCELADA;
        DecidedByAccountId = actorId;
        DecidedByName = NormalizeName(actorName);
        DecisionNote = trimmedNote ?? "Reserva cancelada.";
        DecidedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
        return Result.Success();
    }

    private static string? TrimNote(string? note) =>
        string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static string NormalizeName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Usuario" : name.Trim();

    private static Result TooLongNoteError() =>
        Result.Failure(new DomainError(
            "INVALID_DECISION_NOTE",
            "La nota no puede exceder 400 caracteres.",
            400));
}
