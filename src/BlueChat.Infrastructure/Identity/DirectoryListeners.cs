using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>Told when an organisation's people changed: a directory round (docs/00 D83) or someone's first sign-in.</summary>
public interface IDirectoryListener
{
    /// <summary>Runs in its own scope, whose tenant is not yet set.</summary>
    Task PeopleChangedAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Calls every <see cref="IDirectoryListener"/>, each in a new scope; a failing listener is logged, not thrown (the next
/// directory pass calls it again).</summary>
public sealed class DirectoryListeners(IServiceScopeFactory scopes, ILogger<DirectoryListeners> log)
{
    public async Task PeopleChangedAsync(Guid tenantId, CancellationToken ct)
    {
        await using var probe = scopes.CreateAsyncScope();
        var count = probe.ServiceProvider.GetServices<IDirectoryListener>().Count();
        for (var i = 0; i < count; i++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var listener = scope.ServiceProvider.GetServices<IDirectoryListener>().ElementAt(i);
            try
            {
                await listener.PeopleChangedAsync(tenantId, ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogWarning(error, "{Listener} failed for tenant {TenantId}", listener.GetType().Name, tenantId);
            }
        }
    }
}
