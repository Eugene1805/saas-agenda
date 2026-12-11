using Microsoft.EntityFrameworkCore;
using Npgsql;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;
using Saas.Agenda.Infrastructure.Persistence.Tenancy;

namespace Saas.Agenda.Infrastructure.Persistence.Repositories;

public sealed class FacilityConflictException(string code, string message, Exception inner)
    : Exception(message, inner)
{
    public string Code { get; } = code;
}

internal sealed class EfFacilityRepository(TenantAgendaDbContextAccessor contextAccessor)
    : IFacilityRepository
{
    public Task<IReadOnlyList<ConsultationRoom>> ListConsultationRoomsAsync(
        Guid tenantId,
        bool includeInactive,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync<IReadOnlyList<ConsultationRoom>>(
            contextAccessor,
            tenantId,
            async dbContext =>
            {
                var query = dbContext.ConsultationRooms
                    .AsNoTracking()
                    .Where(r => r.TenantId == tenantId);
                if (!includeInactive)
                {
                    query = query.Where(r => r.Active);
                }

                return await query
                    .OrderBy(r => r.Code)
                    .ToListAsync(cancellationToken);
            },
            cancellationToken);
    }

    public Task<ConsultationRoom?> GetConsultationRoomByIdAsync(
        Guid tenantId,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            tenantId,
            dbContext => dbContext.ConsultationRooms
                .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.Id == roomId, cancellationToken),
            cancellationToken);
    }

    public Task AddConsultationRoomAsync(
        ConsultationRoom room,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            room.TenantId,
            async dbContext =>
            {
                try
                {
                    await dbContext.ConsultationRooms.AddAsync(room, cancellationToken);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    throw new FacilityConflictException(
                        "ROOM_CODE_ALREADY_EXISTS",
                        $"Ya existe un consultorio con la clave '{room.Code}' en esta clinica.",
                        ex);
                }
            },
            cancellationToken);
    }

    public Task UpdateConsultationRoomAsync(
        ConsultationRoom room,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            room.TenantId,
            async dbContext =>
            {
                try
                {
                    dbContext.ConsultationRooms.Update(room);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    throw new FacilityConflictException(
                        "ROOM_CODE_ALREADY_EXISTS",
                        $"Ya existe otro consultorio con la clave '{room.Code}' en esta clinica.",
                        ex);
                }
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<ConsultationRoomAssignment>> ListConsultationRoomAssignmentsAsync(
        Guid tenantId,
        Guid? roomId = null,
        Guid? specialistId = null,
        bool activeOnly = true,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync<IReadOnlyList<ConsultationRoomAssignment>>(
            contextAccessor,
            tenantId,
            async dbContext =>
            {
                var query = dbContext.ConsultationRoomAssignments
                    .AsNoTracking()
                    .Where(a => a.TenantId == tenantId);

                if (activeOnly)
                {
                    query = query.Where(a => a.Active);
                }

                if (roomId is Guid rId)
                {
                    query = query.Where(a => a.ConsultationRoomId == rId);
                }

                if (specialistId is Guid sId)
                {
                    query = query.Where(a => a.SpecialistId == sId);
                }

                return await query
                    .OrderBy(a => a.StartDate)
                    .ThenBy(a => a.DailyStartTime)
                    .ToListAsync(cancellationToken);
            },
            cancellationToken);
    }

    public Task<ConsultationRoomAssignment?> GetConsultationRoomAssignmentByIdAsync(
        Guid tenantId,
        Guid assignmentId,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            tenantId,
            dbContext => dbContext.ConsultationRoomAssignments
                .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Id == assignmentId, cancellationToken),
            cancellationToken);
    }

    public Task AddConsultationRoomAssignmentAsync(
        ConsultationRoomAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            assignment.TenantId,
            async dbContext =>
            {
                await dbContext.ConsultationRoomAssignments.AddAsync(assignment, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
            },
            cancellationToken);
    }

    public Task UpdateConsultationRoomAssignmentAsync(
        ConsultationRoomAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            assignment.TenantId,
            async dbContext =>
            {
                dbContext.ConsultationRoomAssignments.Update(assignment);
                await dbContext.SaveChangesAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<OperatingRoom>> ListOperatingRoomsAsync(
        Guid tenantId,
        bool includeInactive,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync<IReadOnlyList<OperatingRoom>>(
            contextAccessor,
            tenantId,
            async dbContext =>
            {
                var query = dbContext.OperatingRooms
                    .AsNoTracking()
                    .Where(r => r.TenantId == tenantId);
                if (!includeInactive)
                {
                    query = query.Where(r => r.Active);
                }

                return await query
                    .OrderBy(r => r.Code)
                    .ToListAsync(cancellationToken);
            },
            cancellationToken);
    }

    public Task<OperatingRoom?> GetOperatingRoomByIdAsync(
        Guid tenantId,
        Guid operatingRoomId,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            tenantId,
            dbContext => dbContext.OperatingRooms
                .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.Id == operatingRoomId, cancellationToken),
            cancellationToken);
    }

    public Task AddOperatingRoomAsync(
        OperatingRoom operatingRoom,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            operatingRoom.TenantId,
            async dbContext =>
            {
                try
                {
                    await dbContext.OperatingRooms.AddAsync(operatingRoom, cancellationToken);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    throw new FacilityConflictException(
                        "ROOM_CODE_ALREADY_EXISTS",
                        $"Ya existe un quirofano con la clave '{operatingRoom.Code}' en esta clinica.",
                        ex);
                }
            },
            cancellationToken);
    }

    public Task UpdateOperatingRoomAsync(
        OperatingRoom operatingRoom,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            operatingRoom.TenantId,
            async dbContext =>
            {
                try
                {
                    dbContext.OperatingRooms.Update(operatingRoom);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    throw new FacilityConflictException(
                        "ROOM_CODE_ALREADY_EXISTS",
                        $"Ya existe otro quirofano con la clave '{operatingRoom.Code}' en esta clinica.",
                        ex);
                }
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<OperatingRoomReservation>> ListOperatingRoomReservationsAsync(
        Guid tenantId,
        Guid? operatingRoomId = null,
        Guid? specialistId = null,
        OperatingRoomReservationStatus? status = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toExclusiveUtc = null,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync<IReadOnlyList<OperatingRoomReservation>>(
            contextAccessor,
            tenantId,
            async dbContext =>
            {
                var query = dbContext.OperatingRoomReservations
                    .AsNoTracking()
                    .Where(r => r.TenantId == tenantId);

                if (operatingRoomId is Guid roomId)
                {
                    query = query.Where(r => r.OperatingRoomId == roomId);
                }

                if (specialistId is Guid specId)
                {
                    query = query.Where(r => r.SpecialistId == specId);
                }

                if (status is OperatingRoomReservationStatus st)
                {
                    query = query.Where(r => r.Status == st);
                }

                if (fromUtc is DateTimeOffset from)
                {
                    query = query.Where(r => r.ReservedStartUtc >= from);
                }

                if (toExclusiveUtc is DateTimeOffset toExcl)
                {
                    query = query.Where(r => r.ReservedStartUtc < toExcl);
                }

                return await query
                    .OrderByDescending(r => r.ReservedStartUtc)
                    .ToListAsync(cancellationToken);
            },
            cancellationToken);
    }

    public Task<OperatingRoomReservation?> GetOperatingRoomReservationByIdAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            tenantId,
            dbContext => dbContext.OperatingRoomReservations
                .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.Id == reservationId, cancellationToken),
            cancellationToken);
    }

    public Task AddOperatingRoomReservationAsync(
        OperatingRoomReservation reservation,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            reservation.TenantId,
            async dbContext =>
            {
                await dbContext.OperatingRoomReservations.AddAsync(reservation, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
            },
            cancellationToken);
    }

    public Task UpdateOperatingRoomReservationAsync(
        OperatingRoomReservation reservation,
        CancellationToken cancellationToken = default)
    {
        return TenantPersistenceHelper.ExecuteAsync(
            contextAccessor,
            reservation.TenantId,
            async dbContext =>
            {
                try
                {
                    dbContext.OperatingRoomReservations.Update(reservation);
                    await dbContext.SaveChangesAsync(cancellationToken);
                    dbContext.ChangeTracker.Clear();
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation })
                {
                    throw new FacilityConflictException(
                        "OPERATING_ROOM_TIME_CONFLICT",
                        "El quirofano ya cuenta con otra reserva confirmada en ese mismo horario.",
                        ex);
                }
            },
            cancellationToken);
    }
}
