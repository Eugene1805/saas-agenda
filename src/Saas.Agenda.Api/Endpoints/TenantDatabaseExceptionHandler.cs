using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Saas.Agenda.Application.Ports;
using Saas.Agenda.Infrastructure.Persistence.Repositories;

namespace Saas.Agenda.Api.Endpoints;

internal sealed class TenantDatabaseExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is FacilityConflictException conflict)
        {
            var conflictProblem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = conflict.Code,
                Detail = conflict.Message,
                Instance = httpContext.Request.Path,
            };
            conflictProblem.Extensions["code"] = conflict.Code;

            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            await httpContext.Response.WriteAsJsonAsync(conflictProblem, cancellationToken);
            return true;
        }

        if (exception is not TenantDatabaseUnavailableException unavailable)
        {
            return false;
        }

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = unavailable.ErrorCode,
            Detail = unavailable.Message,
            Instance = httpContext.Request.Path,
        };
        problem.Extensions["code"] = unavailable.ErrorCode;

        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
