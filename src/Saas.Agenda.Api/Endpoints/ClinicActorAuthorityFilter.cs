using Saas.Agenda.Application.Ports;

namespace Saas.Agenda.Api.Endpoints;

internal sealed class ClinicActorAuthorityFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!http.User.TryGetActorContext(out var actor) || actor.TenantId is null)
        {
            return await next(context);
        }

        var directory = http.RequestServices.GetRequiredService<IAgendaDirectoryPort>();
        var authority = await directory.ValidateActorAsync(actor, http.RequestAborted);
        return authority switch
        {
            ClinicActorAuthority.Allowed => await next(context),
            ClinicActorAuthority.Denied => Results.Problem(statusCode: 403, extensions: new Dictionary<string, object?>
            {
                ["code"] = "ACTOR_NOT_AUTHORIZED"
            }),
            _ => Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
            {
                ["code"] = "IDENTITY_AUTHORITY_UNAVAILABLE"
            })
        };
    }
}
