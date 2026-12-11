using Saas.Agenda.Application.Ports;
using Saas.Agenda.Application.UseCases.Facilities;
using Saas.Agenda.Application.UseCases.Metrics;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.UnitTests;

public sealed class FacilitiesAndOperatingRoomTests
{
    private readonly InMemoryFacilityRepository _facilities = new();
    private readonly StubTenantAccessStatePort _platform = new();
    private readonly StubAgendaDirectoryPort _directory = new();
    private readonly FakeClock _clock = new(DateTimeOffset.Parse("2026-12-10T10:00:00-06:00"));

    [Fact]
    public async Task ConsultationRooms_AllowsContiguousShiftsAndBlocksOverlaps()
    {
        var sut = new ManageConsultationRoomsUseCase(_facilities, _platform, _directory, _clock);

        var deniedCreate = await sut.CreateRoomAsync(new CreateConsultationRoomCommand(
            TestFixtures.MendozaNorteActor, "CONS-101", "Consultorio 1", "Planta Baja"));
        Assert.Equal(403, deniedCreate.Error.HttpStatus);

        var room1Res = await sut.CreateRoomAsync(new CreateConsultationRoomCommand(
            TestFixtures.AdminNorteActor, "cons-101", "Consultorio 1 - Cardiologia", "Planta Baja"));
        Assert.True(room1Res.IsSuccess);
        Assert.Equal("CONS-101", room1Res.Value.Code);

        var room2Res = await sut.CreateRoomAsync(new CreateConsultationRoomCommand(
            TestFixtures.AdminNorteActor, "cons-102", "Consultorio 2 - Medicina General", "Planta Baja"));
        Assert.True(room2Res.IsSuccess);

        var weekdays = new[] { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY" };

        // 07:00 - 14:00 para Dra. Sofia Mendoza
        var morning = await sut.CreateAssignmentAsync(new AssignConsultationRoomCommand(
            TestFixtures.AdminNorteActor,
            room1Res.Value.Id,
            TestFixtures.MendozaNorteId,
            "Dra. Sofia Mendoza",
            "2026-12-10",
            "2027-03-10",
            "07:00",
            "14:00",
            weekdays,
            "Turno matutino"));
        Assert.True(morning.IsSuccess);

        // 14:00 - 21:00 contiguo en el mismo consultorio para Dr. Mateo Salazar -> permitido
        var afternoon = await sut.CreateAssignmentAsync(new AssignConsultationRoomCommand(
            TestFixtures.AdminNorteActor,
            room1Res.Value.Id,
            TestFixtures.SalazarNorteId,
            "Dr. Mateo Salazar",
            "2026-12-10",
            "2027-03-10",
            "14:00",
            "21:00",
            weekdays,
            "Turno vespertino"));
        Assert.True(afternoon.IsSuccess);

        // Emplame en mismo consultorio (13:00 - 15:00) -> 409 CONFLICT
        var roomOverlap = await sut.CreateAssignmentAsync(new AssignConsultationRoomCommand(
            TestFixtures.AdminNorteActor,
            room1Res.Value.Id,
            TestFixtures.SalazarNorteId,
            "Dr. Mateo Salazar",
            "2026-12-15",
            "2026-12-30",
            "13:00",
            "15:00",
            ["WEDNESDAY"],
            "Traslape"));
        Assert.False(roomOverlap.IsSuccess);
        Assert.Equal(409, roomOverlap.Error.HttpStatus);
        Assert.Equal("CONSULTATION_ROOM_ASSIGNMENT_CONFLICT", roomOverlap.Error.Code);

        // Mismo especialista (Dra. Mendoza) en otro consultorio en el mismo horario -> 409 CONFLICT
        var specOverlap = await sut.CreateAssignmentAsync(new AssignConsultationRoomCommand(
            TestFixtures.AdminNorteActor,
            room2Res.Value.Id,
            TestFixtures.MendozaNorteId,
            "Dra. Sofia Mendoza",
            "2026-12-15",
            "2026-12-30",
            "10:00",
            "12:00",
            ["MONDAY"],
            "Doble asignacion"));
        Assert.False(specOverlap.IsSuccess);
        Assert.Equal(409, specOverlap.Error.HttpStatus);
        Assert.Equal("SPECIALIST_ROOM_ASSIGNMENT_CONFLICT", specOverlap.Error.Code);
    }

    [Fact]
    public async Task OperatingRoomReservations_And_BiMetrics_WorkEndToEnd()
    {
        var orUseCase = new ManageOperatingRoomsUseCase(_facilities, _platform, _clock);
        var resUseCase = new ManageOperatingRoomReservationsUseCase(_facilities, _platform, _directory, _clock);
        var metricsUseCase = new GetClinicOperatingRoomMetricsUseCase(_facilities, _platform, _clock);

        var or1 = await orUseCase.CreateAsync(new CreateOperatingRoomCommand(
            TestFixtures.AdminNorteActor, "quir-01", "Quirofano Central 1", "Nivel 2", "Arco en C"));
        Assert.True(or1.IsSuccess);

        // Especialista solicita reserva -> PENDIENTE_CONFIRMACION
        var req1 = await resUseCase.RequestAsync(new CreateOperatingRoomReservationCommand(
            TestFixtures.MendozaNorteActor,
            or1.Value.Id,
            null,
            null,
            "2026-12-12T09:00:00-06:00",
            120,
            "Implante de marcapasos bicameral"));
        Assert.True(req1.IsSuccess);
        Assert.Equal("PENDIENTE_CONFIRMACION", req1.Value.Status);

        // Especialista no puede confirmar disponibilidad -> 403
        var deniedConfirm = await resUseCase.ConfirmAsync(TestFixtures.MendozaNorteActor, req1.Value.Id, "Auto-confirmar");
        Assert.Equal(403, deniedConfirm.Error.HttpStatus);

        // Auxiliar vinculado tambien puede solicitar otra reserva
        var req2 = await resUseCase.RequestAsync(new CreateOperatingRoomReservationCommand(
            TestFixtures.AuxNorteActor,
            or1.Value.Id,
            TestFixtures.MendozaNorteId,
            "Dra. Sofia Mendoza",
            "2026-12-12T10:00:00-06:00",
            90,
            "Cateterismo paralelo"));
        Assert.True(req2.IsSuccess);

        // Admin confirma req1 -> CONFIRMADA
        var confirmed1 = await resUseCase.ConfirmAsync(TestFixtures.AdminNorteActor, req1.Value.Id, "Sala lista.");
        Assert.True(confirmed1.IsSuccess);
        Assert.Equal("CONFIRMADA", confirmed1.Value.Status);

        // Confirmar req2 que se empalma -> 409 CONFLICT
        var conflictConfirm = await resUseCase.ConfirmAsync(TestFixtures.AdminNorteActor, req2.Value.Id, "Intentar");
        Assert.False(conflictConfirm.IsSuccess);
        Assert.Equal(409, conflictConfirm.Error.HttpStatus);
        Assert.Equal("OPERATING_ROOM_TIME_CONFLICT", conflictConfirm.Error.Code);

        // BI reporte de quirofanos para AdminClinica
        var biDenied = await metricsUseCase.ExecuteAsync(TestFixtures.MendozaNorteActor);
        Assert.Equal(403, biDenied.Error.HttpStatus);

        var biReport = await metricsUseCase.ExecuteAsync(TestFixtures.AdminNorteActor, "2026-12-10", "2026-12-19");
        Assert.True(biReport.IsSuccess);
        Assert.Equal("OPERATING_ROOM_USAGE", biReport.Value.KpiKey);
        Assert.Equal(1, biReport.Value.Data.TotalOperatingRooms);
        Assert.Equal(2, biReport.Value.Data.TotalReservations);
        Assert.Equal(2.0, biReport.Value.Data.ConfirmedHours);
        Assert.Equal(1.5, biReport.Value.Data.PendingHours);
        Assert.Single(biReport.Value.Data.ByRoom);
        Assert.Equal(1, biReport.Value.Data.ByRoom[0].ConfirmedCount);
        Assert.Equal(1, biReport.Value.Data.ByRoom[0].PendingCount);
    }

    private sealed class InMemoryFacilityRepository : IFacilityRepository
    {
        private readonly List<ConsultationRoom> _rooms = [];
        private readonly List<ConsultationRoomAssignment> _assignments = [];
        private readonly List<OperatingRoom> _operatingRooms = [];
        private readonly List<OperatingRoomReservation> _reservations = [];

        public Task<IReadOnlyList<ConsultationRoom>> ListConsultationRoomsAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ConsultationRoom>>(_rooms.Where(r => r.TenantId == tenantId && (includeInactive || r.Active)).ToList());

        public Task<ConsultationRoom?> GetConsultationRoomByIdAsync(Guid tenantId, Guid roomId, CancellationToken ct = default)
            => Task.FromResult(_rooms.FirstOrDefault(r => r.TenantId == tenantId && r.Id == roomId));

        public Task AddConsultationRoomAsync(ConsultationRoom room, CancellationToken ct = default)
        {
            _rooms.Add(room);
            return Task.CompletedTask;
        }

        public Task UpdateConsultationRoomAsync(ConsultationRoom room, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<ConsultationRoomAssignment>> ListConsultationRoomAssignmentsAsync(
            Guid tenantId, Guid? roomId = null, Guid? specialistId = null, bool activeOnly = true, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ConsultationRoomAssignment>>(_assignments
                .Where(a => a.TenantId == tenantId && (!activeOnly || a.Active) && (roomId is null || a.ConsultationRoomId == roomId) && (specialistId is null || a.SpecialistId == specialistId))
                .ToList());

        public Task<ConsultationRoomAssignment?> GetConsultationRoomAssignmentByIdAsync(Guid tenantId, Guid assignmentId, CancellationToken ct = default)
            => Task.FromResult(_assignments.FirstOrDefault(a => a.TenantId == tenantId && a.Id == assignmentId));

        public Task AddConsultationRoomAssignmentAsync(ConsultationRoomAssignment assignment, CancellationToken ct = default)
        {
            _assignments.Add(assignment);
            return Task.CompletedTask;
        }

        public Task UpdateConsultationRoomAssignmentAsync(ConsultationRoomAssignment assignment, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<OperatingRoom>> ListOperatingRoomsAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<OperatingRoom>>(_operatingRooms.Where(r => r.TenantId == tenantId && (includeInactive || r.Active)).ToList());

        public Task<OperatingRoom?> GetOperatingRoomByIdAsync(Guid tenantId, Guid operatingRoomId, CancellationToken ct = default)
            => Task.FromResult(_operatingRooms.FirstOrDefault(r => r.TenantId == tenantId && r.Id == operatingRoomId));

        public Task AddOperatingRoomAsync(OperatingRoom operatingRoom, CancellationToken ct = default)
        {
            _operatingRooms.Add(operatingRoom);
            return Task.CompletedTask;
        }

        public Task UpdateOperatingRoomAsync(OperatingRoom operatingRoom, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<OperatingRoomReservation>> ListOperatingRoomReservationsAsync(
            Guid tenantId, Guid? operatingRoomId = null, Guid? specialistId = null, OperatingRoomReservationStatus? status = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toExclusiveUtc = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<OperatingRoomReservation>>(_reservations
                .Where(r => r.TenantId == tenantId &&
                    (operatingRoomId is null || r.OperatingRoomId == operatingRoomId) &&
                    (specialistId is null || r.SpecialistId == specialistId) &&
                    (status is null || r.Status == status) &&
                    (fromUtc is null || r.ReservedStartUtc >= fromUtc) &&
                    (toExclusiveUtc is null || r.ReservedStartUtc < toExclusiveUtc))
                .ToList());

        public Task<OperatingRoomReservation?> GetOperatingRoomReservationByIdAsync(Guid tenantId, Guid reservationId, CancellationToken ct = default)
            => Task.FromResult(_reservations.FirstOrDefault(r => r.TenantId == tenantId && r.Id == reservationId));

        public Task AddOperatingRoomReservationAsync(OperatingRoomReservation reservation, CancellationToken ct = default)
        {
            _reservations.Add(reservation);
            return Task.CompletedTask;
        }

        public Task UpdateOperatingRoomReservationAsync(OperatingRoomReservation reservation, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
