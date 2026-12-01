using Microsoft.AspNetCore.SignalR;

namespace MareSynchronosServer.Hubs;

public sealed class SessionGuardFilter : IHubFilter
{
    public async ValueTask<object> InvokeMethodAsync(
        HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object>> next)
    {
        if (invocationContext.Hub is MareHub hub && await hub.RejectInvalidSessionIfDueAsync().ConfigureAwait(false))
        {
            throw new HubException("Session closed");
        }

        return await next(invocationContext).ConfigureAwait(false);
    }
}
