using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Domain.Policies;

public static class RoomPolicy
{
    public static bool AssignmentsOverlap(ConsultationRoomAssignment candidate, ConsultationRoomAssignment existing)
    {
        if (!existing.Active || existing.Id == candidate.Id)
        {
            return false;
        }

        if (candidate.StartDate > existing.EndDate || existing.StartDate > candidate.EndDate)
        {
            return false;
        }

        var candidateDays = candidate.GetDaysOfWeek();
        var existingDays = existing.GetDaysOfWeek();
        if (!candidateDays.Any(d => existingDays.Contains(d)))
        {
            return false;
        }

        // Intervalos semiabiertos [start, end): 07:00-14:00 y 14:00-21:00 son contiguos y validos.
        return candidate.DailyStartTime < existing.DailyEndTime &&
               existing.DailyStartTime < candidate.DailyEndTime;
    }

    public static Result ValidateNoAssignmentConflicts(
        ConsultationRoomAssignment candidate,
        IEnumerable<ConsultationRoomAssignment> existingAssignments)
    {
        foreach (var existing in existingAssignments)
        {
            if (!AssignmentsOverlap(candidate, existing))
            {
                continue;
            }

            if (existing.ConsultationRoomId == candidate.ConsultationRoomId)
            {
                return Result.Failure(new DomainError(
                    "CONSULTATION_ROOM_ASSIGNMENT_CONFLICT",
                    $"El consultorio ya esta asignado a {existing.SpecialistName} del {Gmt6Clock.FormatDateGmt6(existing.StartDate)} al {Gmt6Clock.FormatDateGmt6(existing.EndDate)} ({Gmt6Clock.FormatTime(existing.DailyStartTime)}-{Gmt6Clock.FormatTime(existing.DailyEndTime)}).",
                    409));
            }

            if (existing.SpecialistId == candidate.SpecialistId)
            {
                return Result.Failure(new DomainError(
                    "SPECIALIST_ROOM_ASSIGNMENT_CONFLICT",
                    $"El especialista ya tiene otro consultorio asignado en ese mismo rango y horario ({Gmt6Clock.FormatTime(existing.DailyStartTime)}-{Gmt6Clock.FormatTime(existing.DailyEndTime)}).",
                    409));
            }
        }

        return Result.Success();
    }

    public static bool ReservationsOverlap(OperatingRoomReservation a, OperatingRoomReservation b) =>
        a.Id != b.Id &&
        a.OperatingRoomId == b.OperatingRoomId &&
        a.ReservedStartUtc < b.ReservedEndUtc &&
        b.ReservedStartUtc < a.ReservedEndUtc;

    public static bool BlocksOperatingRoomSlot(OperatingRoomReservationStatus status) =>
        status is OperatingRoomReservationStatus.CONFIRMADA or OperatingRoomReservationStatus.COMPLETADA;

    public static Result ValidateNoConfirmedOverlap(
        OperatingRoomReservation candidate,
        IEnumerable<OperatingRoomReservation> sameRoomReservations)
    {
        foreach (var existing in sameRoomReservations)
        {
            if (!BlocksOperatingRoomSlot(existing.Status))
            {
                continue;
            }

            if (ReservationsOverlap(candidate, existing))
            {
                return Result.Failure(new DomainError(
                    "OPERATING_ROOM_TIME_CONFLICT",
                    "El quirofano ya cuenta con una reserva confirmada o completada en ese horario.",
                    409));
            }
        }

        return Result.Success();
    }
}
