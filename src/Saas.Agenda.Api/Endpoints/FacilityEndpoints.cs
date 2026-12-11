using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Saas.Agenda.Application.UseCases.Facilities;

namespace Saas.Agenda.Api.Endpoints;

public sealed record CreateConsultationRoomHttpRequest(
    string? Code,
    string? Name,
    string? Location);

public sealed record UpdateConsultationRoomHttpRequest(
    string? Code,
    string? Name,
    string? Location);

public sealed record UpdateFacilityStatusHttpRequest(bool Active);

public sealed record AssignConsultationRoomHttpRequest(
    Guid ConsultationRoomId,
    Guid SpecialistId,
    string? SpecialistName,
    string StartDateGmt6,
    string EndDateGmt6,
    string DailyStartTime,
    string DailyEndTime,
    IReadOnlyCollection<string>? DaysOfWeek,
    string? Notes);

public sealed record CreateOperatingRoomHttpRequest(
    string? Code,
    string? Name,
    string? Location,
    string? EquipmentNotes);

public sealed record UpdateOperatingRoomHttpRequest(
    string? Code,
    string? Name,
    string? Location,
    string? EquipmentNotes);

public sealed record CreateOperatingRoomReservationHttpRequest(
    Guid OperatingRoomId,
    Guid? SpecialistId,
    string? SpecialistName,
    string ReservedStartGmt6,
    int DurationMinutes,
    string? Purpose);

public sealed record OperatingRoomReservationDecisionHttpRequest(string? Note);

internal static class FacilityEndpoints
{
    public static void MapFacilityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapConsultationRooms(endpoints);
        MapConsultationRoomAssignments(endpoints);
        MapOperatingRooms(endpoints);
        MapOperatingRoomReservations(endpoints);
    }

    private static void MapConsultationRooms(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/consultation-rooms")
            .WithTags("ConsultationRooms")
            .RequireAuthorization()
            .AddEndpointFilter<ClinicActorAuthorityFilter>();

        group.MapGet("/", async (
                ClaimsPrincipal user,
                [FromQuery] bool includeInactive,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.ListRoomsAsync(actor, includeInactive, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("ListConsultationRooms")
            .Produces<IReadOnlyList<ConsultationRoomDto>>(StatusCodes.Status200OK);

        group.MapPost("/", async (
                ClaimsPrincipal user,
                CreateConsultationRoomHttpRequest request,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.CreateRoomAsync(
                    new CreateConsultationRoomCommand(actor, request.Code, request.Name, request.Location),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Created($"/v1/consultation-rooms/{result.Value.Id}", result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("CreateConsultationRoom")
            .Produces<ConsultationRoomDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPut("/{roomId:guid}", async (
                ClaimsPrincipal user,
                Guid roomId,
                UpdateConsultationRoomHttpRequest request,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.UpdateRoomAsync(
                    new UpdateConsultationRoomCommand(actor, roomId, request.Code, request.Name, request.Location),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("UpdateConsultationRoom")
            .Produces<ConsultationRoomDto>(StatusCodes.Status200OK);

        group.MapPatch("/{roomId:guid}/status", async (
                ClaimsPrincipal user,
                Guid roomId,
                UpdateFacilityStatusHttpRequest request,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.SetRoomStatusAsync(actor, roomId, request.Active, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("UpdateConsultationRoomStatus")
            .Produces<ConsultationRoomDto>(StatusCodes.Status200OK);
    }

    private static void MapConsultationRoomAssignments(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/consultation-room-assignments")
            .WithTags("ConsultationRoomAssignments")
            .RequireAuthorization()
            .AddEndpointFilter<ClinicActorAuthorityFilter>();

        group.MapGet("/", async (
                ClaimsPrincipal user,
                [FromQuery] Guid? roomId,
                [FromQuery] Guid? specialistId,
                [FromQuery] bool includeInactive,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.ListAssignmentsAsync(
                    actor, roomId, specialistId, !includeInactive, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("ListConsultationRoomAssignments")
            .Produces<IReadOnlyList<ConsultationRoomAssignmentDto>>(StatusCodes.Status200OK);

        group.MapPost("/", async (
                ClaimsPrincipal user,
                AssignConsultationRoomHttpRequest request,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.CreateAssignmentAsync(
                    new AssignConsultationRoomCommand(
                        actor,
                        request.ConsultationRoomId,
                        request.SpecialistId,
                        request.SpecialistName,
                        request.StartDateGmt6,
                        request.EndDateGmt6,
                        request.DailyStartTime,
                        request.DailyEndTime,
                        request.DaysOfWeek,
                        request.Notes),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Created($"/v1/consultation-room-assignments/{result.Value.Id}", result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("CreateConsultationRoomAssignment")
            .Produces<ConsultationRoomAssignmentDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapDelete("/{assignmentId:guid}", async (
                ClaimsPrincipal user,
                Guid assignmentId,
                ManageConsultationRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.RemoveAssignmentAsync(actor, assignmentId, cancellationToken);
                return result.IsSuccess
                    ? Results.NoContent()
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("RemoveConsultationRoomAssignment")
            .Produces(StatusCodes.Status204NoContent);
    }

    private static void MapOperatingRooms(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/operating-rooms")
            .WithTags("OperatingRooms")
            .RequireAuthorization()
            .AddEndpointFilter<ClinicActorAuthorityFilter>();

        group.MapGet("/", async (
                ClaimsPrincipal user,
                [FromQuery] bool includeInactive,
                ManageOperatingRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.ListAsync(actor, includeInactive, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("ListOperatingRooms")
            .Produces<IReadOnlyList<OperatingRoomDto>>(StatusCodes.Status200OK);

        group.MapPost("/", async (
                ClaimsPrincipal user,
                CreateOperatingRoomHttpRequest request,
                ManageOperatingRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.CreateAsync(
                    new CreateOperatingRoomCommand(
                        actor, request.Code, request.Name, request.Location, request.EquipmentNotes),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Created($"/v1/operating-rooms/{result.Value.Id}", result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("CreateOperatingRoom")
            .Produces<OperatingRoomDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPut("/{roomId:guid}", async (
                ClaimsPrincipal user,
                Guid roomId,
                UpdateOperatingRoomHttpRequest request,
                ManageOperatingRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.UpdateAsync(
                    new UpdateOperatingRoomCommand(
                        actor, roomId, request.Code, request.Name, request.Location, request.EquipmentNotes),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("UpdateOperatingRoom")
            .Produces<OperatingRoomDto>(StatusCodes.Status200OK);

        group.MapPatch("/{roomId:guid}/status", async (
                ClaimsPrincipal user,
                Guid roomId,
                UpdateFacilityStatusHttpRequest request,
                ManageOperatingRoomsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.SetStatusAsync(actor, roomId, request.Active, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("UpdateOperatingRoomStatus")
            .Produces<OperatingRoomDto>(StatusCodes.Status200OK);
    }

    private static void MapOperatingRoomReservations(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/operating-room-reservations")
            .WithTags("OperatingRoomReservations")
            .RequireAuthorization()
            .AddEndpointFilter<ClinicActorAuthorityFilter>();

        group.MapGet("/", async (
                ClaimsPrincipal user,
                [FromQuery] Guid? operatingRoomId,
                [FromQuery] Guid? specialistId,
                [FromQuery] string? status,
                [FromQuery] string? fromDateGmt6,
                [FromQuery] string? toDateGmt6,
                ManageOperatingRoomReservationsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.ListAsync(
                    actor, operatingRoomId, specialistId, status, fromDateGmt6, toDateGmt6, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("ListOperatingRoomReservations")
            .Produces<IReadOnlyList<OperatingRoomReservationDto>>(StatusCodes.Status200OK);

        group.MapPost("/", async (
                ClaimsPrincipal user,
                CreateOperatingRoomReservationHttpRequest request,
                ManageOperatingRoomReservationsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.RequestAsync(
                    new CreateOperatingRoomReservationCommand(
                        actor,
                        request.OperatingRoomId,
                        request.SpecialistId,
                        request.SpecialistName,
                        request.ReservedStartGmt6,
                        request.DurationMinutes,
                        request.Purpose),
                    cancellationToken);

                return result.IsSuccess
                    ? Results.Created($"/v1/operating-room-reservations/{result.Value.Id}", result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("CreateOperatingRoomReservation")
            .Produces<OperatingRoomReservationDto>(StatusCodes.Status201Created)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces<ProblemDetails>(StatusCodes.Status403Forbidden)
            .Produces<ProblemDetails>(StatusCodes.Status409Conflict);

        group.MapPost("/{reservationId:guid}/confirm", async (
                ClaimsPrincipal user,
                Guid reservationId,
                OperatingRoomReservationDecisionHttpRequest? request,
                ManageOperatingRoomReservationsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.ConfirmAsync(actor, reservationId, request?.Note, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("ConfirmOperatingRoomReservation")
            .Produces<OperatingRoomReservationDto>(StatusCodes.Status200OK);

        group.MapPost("/{reservationId:guid}/reject", async (
                ClaimsPrincipal user,
                Guid reservationId,
                OperatingRoomReservationDecisionHttpRequest? request,
                ManageOperatingRoomReservationsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.RejectAsync(actor, reservationId, request?.Note, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("RejectOperatingRoomReservation")
            .Produces<OperatingRoomReservationDto>(StatusCodes.Status200OK);

        group.MapPost("/{reservationId:guid}/complete", async (
                ClaimsPrincipal user,
                Guid reservationId,
                OperatingRoomReservationDecisionHttpRequest? request,
                ManageOperatingRoomReservationsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.CompleteAsync(actor, reservationId, request?.Note, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("CompleteOperatingRoomReservation")
            .Produces<OperatingRoomReservationDto>(StatusCodes.Status200OK);

        group.MapPost("/{reservationId:guid}/cancel", async (
                ClaimsPrincipal user,
                Guid reservationId,
                OperatingRoomReservationDecisionHttpRequest? request,
                ManageOperatingRoomReservationsUseCase useCase,
                HttpContext httpContext,
                CancellationToken cancellationToken) =>
            {
                if (!user.TryGetActorContext(out var actor))
                {
                    return Results.Unauthorized();
                }

                var result = await useCase.CancelAsync(actor, reservationId, request?.Note, cancellationToken);
                return result.IsSuccess
                    ? Results.Ok(result.Value)
                    : ProblemDetailsMapper.ToProblem(result.Error, httpContext);
            })
            .WithName("CancelOperatingRoomReservation")
            .Produces<OperatingRoomReservationDto>(StatusCodes.Status200OK);
    }
}
