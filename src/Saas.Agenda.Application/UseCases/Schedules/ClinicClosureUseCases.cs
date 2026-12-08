using Saas.Agenda.Application.Ports;
using Saas.Agenda.Domain.Common;
using Saas.Agenda.Domain.Entities;
using Saas.Agenda.Domain.Policies;
using Saas.Agenda.Domain.ValueObjects;

namespace Saas.Agenda.Application.UseCases.Schedules;

public sealed record ClinicClosureDto(
    Guid Id,
    Guid TenantId,
    string DateGmt6,
    string Reason,
    string UpdatedAtGmt6,
    string UpdatedByName);

public sealed record CreateClinicClosureCommand(
    AgendaActorContext Actor,
    string DateGmt6,
    string Reason);

public sealed record DeleteClinicClosureCommand(
    AgendaActorContext Actor,
    Guid ClosureId);

public sealed class ListClinicClosuresUseCase(
    IScheduleRepository scheduleRepository,
    ITenantAccessStatePort tenantAccessStatePort,
    IClockPort clock)
{
    public async Task<Result<IReadOnlyList<ClinicClosureDto>>> ExecuteAsync(
        AgendaActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            actor,
            requireWriteRole: false,
            tenantAccessStatePort,
            cancellationToken);

        if (tenantCheck.IsFailure)
        {
            return Result.Failure<IReadOnlyList<ClinicClosureDto>>(tenantCheck.Error);
        }

        var todayGmt6 = Gmt6Clock.TodayGmt6(clock.UtcNow);
        var items = await scheduleRepository.ListClinicClosuresAsync(
            tenantCheck.Value,
            todayGmt6,
            cancellationToken);

        return Result.Success<IReadOnlyList<ClinicClosureDto>>(
            items.Select(ToDto).ToArray());
    }

    internal static ClinicClosureDto ToDto(ClinicScheduleClosure closure) => new(
        closure.Id,
        closure.TenantId,
        Gmt6Clock.FormatDateGmt6(closure.DateGmt6),
        closure.Reason,
        Gmt6Clock.FormatIsoGmt6(closure.UpdatedAtUtc),
        closure.UpdatedByName);
}

public sealed class CreateClinicClosureUseCase(
    IScheduleRepository scheduleRepository,
    ITenantAccessStatePort tenantAccessStatePort,
    IClockPort clock)
{
    public async Task<Result<ClinicClosureDto>> ExecuteAsync(
        CreateClinicClosureCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            command.Actor,
            requireWriteRole: false,
            tenantAccessStatePort,
            cancellationToken);

        if (tenantCheck.IsFailure)
        {
            return Result.Failure<ClinicClosureDto>(tenantCheck.Error);
        }

        if (command.Actor.Role != OrgRole.ADMIN_CLINICA)
        {
            return Result.Failure<ClinicClosureDto>(new DomainError(
                "FORBIDDEN_CLINIC_CLOSURE_ROLE",
                "Solo AdminClinica puede registrar días de cierre general de la clínica.",
                403));
        }

        var utcNow = clock.UtcNow;
        var validation = SchedulePolicy.ValidateClinicClosureInput(
            command.DateGmt6,
            command.Reason,
            Gmt6Clock.TodayGmt6(utcNow));

        if (validation.IsFailure)
        {
            return Result.Failure<ClinicClosureDto>(validation.Error);
        }

        var (dateGmt6, normalizedReason) = validation.Value;
        var (dayStartUtc, dayEndExclusiveUtc) = Gmt6Clock.ToUtcDayBounds(dateGmt6, dateGmt6);

        var closure = ClinicScheduleClosure.Create(
            Guid.NewGuid(),
            tenantCheck.Value,
            dateGmt6,
            normalizedReason,
            command.Actor.AccountId,
            command.Actor.FullName,
            utcNow);

        var outcome = await scheduleRepository.TryAddClinicClosureAsync(
            closure,
            dayStartUtc,
            dayEndExclusiveUtc,
            cancellationToken);

        if (outcome.AlreadyExists)
        {
            return Result.Failure<ClinicClosureDto>(new DomainError(
                "CLINIC_CLOSURE_ALREADY_EXISTS",
                $"La clínica ya tiene un cierre general registrado para el {Gmt6Clock.FormatDateGmt6(dateGmt6)}.",
                409));
        }

        if (!outcome.Succeeded)
        {
            var sampleSlots = outcome.ConflictingAppointments
                .OrderBy(a => a.ScheduledStartUtc)
                .Select(a =>
                {
                    var (d, s) = Gmt6Clock.ToGmt6DateAndTime(a.ScheduledStartUtc);
                    var (_, e) = Gmt6Clock.ToGmt6DateAndTime(a.ScheduledEndUtc);
                    return $"{Gmt6Clock.FormatDateGmt6(d)} {Gmt6Clock.FormatTime(s)}-{Gmt6Clock.FormatTime(e)} (-06:00)";
                })
                .ToArray();

            return Result.Failure<ClinicClosureDto>(
                SchedulePolicy.BuildClinicClosureConflictError(
                    dateGmt6,
                    outcome.ConflictingAppointments.Count,
                    sampleSlots));
        }

        return Result.Success(ListClinicClosuresUseCase.ToDto(closure));
    }
}

public sealed class DeleteClinicClosureUseCase(
    IScheduleRepository scheduleRepository,
    ITenantAccessStatePort tenantAccessStatePort)
{
    public async Task<Result> ExecuteAsync(
        DeleteClinicClosureCommand command,
        CancellationToken cancellationToken = default)
    {
        var tenantCheck = await AgendaUseCaseGuards.RequireActiveClinicActorAsync(
            command.Actor,
            requireWriteRole: false,
            tenantAccessStatePort,
            cancellationToken);

        if (tenantCheck.IsFailure)
        {
            return Result.Failure(tenantCheck.Error);
        }

        if (command.Actor.Role != OrgRole.ADMIN_CLINICA)
        {
            return Result.Failure(new DomainError(
                "FORBIDDEN_CLINIC_CLOSURE_ROLE",
                "Solo AdminClinica puede retirar días de cierre general de la clínica.",
                403));
        }

        var existing = await scheduleRepository.GetClinicClosureByIdAsync(
            tenantCheck.Value,
            command.ClosureId,
            cancellationToken);

        if (existing is null)
        {
            return Result.Failure(new DomainError(
                "CLINIC_CLOSURE_NOT_FOUND",
                "Cierre general de clínica no encontrado.",
                404));
        }

        await scheduleRepository.DeleteClinicClosureAsync(existing, cancellationToken);
        return Result.Success();
    }
}
