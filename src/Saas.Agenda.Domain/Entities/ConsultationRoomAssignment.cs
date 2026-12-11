using System.Globalization;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Domain.Entities;

public sealed class ConsultationRoomAssignment
{
    private ConsultationRoomAssignment()
    {
    }

    private ConsultationRoomAssignment(
        Guid id,
        Guid tenantId,
        Guid consultationRoomId,
        Guid specialistId,
        string specialistName,
        DateOnly startDate,
        DateOnly endDate,
        TimeOnly dailyStartTime,
        TimeOnly dailyEndTime,
        string daysOfWeekCsv,
        string? notes,
        bool active,
        Guid createdByAccountId,
        string createdByName,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        ConsultationRoomId = consultationRoomId;
        SpecialistId = specialistId;
        SpecialistName = specialistName;
        StartDate = startDate;
        EndDate = endDate;
        DailyStartTime = dailyStartTime;
        DailyEndTime = dailyEndTime;
        DaysOfWeekCsv = daysOfWeekCsv;
        Notes = notes;
        Active = active;
        CreatedByAccountId = createdByAccountId;
        CreatedByName = createdByName;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ConsultationRoomId { get; private set; }
    public Guid SpecialistId { get; private set; }
    public string SpecialistName { get; private set; } = string.Empty;
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public TimeOnly DailyStartTime { get; private set; }
    public TimeOnly DailyEndTime { get; private set; }
    public string DaysOfWeekCsv { get; private set; } = string.Empty;
    public string? Notes { get; private set; }
    public bool Active { get; private set; }
    public Guid CreatedByAccountId { get; private set; }
    public string CreatedByName { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static Result<ConsultationRoomAssignment> Create(
        Guid id,
        Guid tenantId,
        Guid consultationRoomId,
        Guid specialistId,
        string specialistName,
        DateOnly startDate,
        DateOnly endDate,
        TimeOnly dailyStartTime,
        TimeOnly dailyEndTime,
        IReadOnlyCollection<ScheduleDayOfWeek> daysOfWeek,
        string? notes,
        Guid actorAccountId,
        string actorName,
        DateTimeOffset utcNow)
    {
        if (consultationRoomId == Guid.Empty || specialistId == Guid.Empty)
        {
            return Result.Failure<ConsultationRoomAssignment>(new DomainError(
                "INVALID_ASSIGNMENT_TARGET",
                "El consultorio y el especialista son obligatorios.",
                400));
        }

        if (endDate < startDate)
        {
            return Result.Failure<ConsultationRoomAssignment>(new DomainError(
                "INVALID_DATE_RANGE",
                "La fecha de fin de asignacion no puede ser anterior a la fecha de inicio.",
                400));
        }

        if (dailyEndTime <= dailyStartTime)
        {
            return Result.Failure<ConsultationRoomAssignment>(new DomainError(
                "INVALID_DAILY_TIME_RANGE",
                "La hora diaria de termino debe ser posterior a la hora de inicio (ej. 07:00 a 14:00).",
                400));
        }

        var distinctDays = daysOfWeek
            .Where(d => Enum.IsDefined(d))
            .Distinct()
            .OrderBy(d => (int)d)
            .ToList();

        if (distinctDays.Count == 0)
        {
            return Result.Failure<ConsultationRoomAssignment>(new DomainError(
                "INVALID_DAYS_OF_WEEK",
                "Selecciona al menos un dia de la semana para la asignacion del consultorio.",
                400));
        }

        var normNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (normNotes is not null && normNotes.Length > 300)
        {
            return Result.Failure<ConsultationRoomAssignment>(new DomainError(
                "INVALID_ASSIGNMENT_NOTES",
                "Las notas de asignacion no pueden exceder 300 caracteres.",
                400));
        }

        var csv = string.Join(",", distinctDays.Select(d => ((int)d).ToString(CultureInfo.InvariantCulture)));
        return Result.Success(new ConsultationRoomAssignment(
            id,
            tenantId,
            consultationRoomId,
            specialistId,
            string.IsNullOrWhiteSpace(specialistName) ? "Especialista" : specialistName.Trim(),
            startDate,
            endDate,
            dailyStartTime,
            dailyEndTime,
            csv,
            normNotes,
            active: true,
            actorAccountId,
            string.IsNullOrWhiteSpace(actorName) ? "Administrador" : actorName.Trim(),
            utcNow,
            utcNow));
    }

    public IReadOnlyList<ScheduleDayOfWeek> GetDaysOfWeek()
    {
        if (string.IsNullOrWhiteSpace(DaysOfWeekCsv))
        {
            return [];
        }

        var list = new List<ScheduleDayOfWeek>();
        foreach (var part in DaysOfWeekCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
                Enum.IsDefined(typeof(ScheduleDayOfWeek), num))
            {
                list.Add((ScheduleDayOfWeek)num);
            }
        }

        return list;
    }

    public void Deactivate(DateTimeOffset utcNow)
    {
        Active = false;
        UpdatedAtUtc = utcNow;
    }
}
