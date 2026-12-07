using System.Security.Claims;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Identity;

/// <summary>The bot a request of the Bot API comes from (docs/00 D91).</summary>
public sealed class BotCaller
{
    public Guid BotId { get; private set; }

    public Guid BotUserId { get; private set; }

    public string Name { get; private set; } = "";

    public bool IsSet => BotId != Guid.Empty;

    internal void Set(Guid botId, Guid userId, string name) => (BotId, BotUserId, Name) = (botId, userId, name);
}

/// <summary>
/// Resolves a BlueID application token (<c>idtyp = app</c>) on <c>/api/v1/bot</c> to one of the organisation's bots: the token's <c>tid</c>
/// is the organisation, its <c>client_id</c> the bot's client, and it must carry the role <c>Chat.Bot</c> (contract 3.1, 1.26). The request
/// then acts as the bot's own user; anything else is refused.
/// </summary>
public sealed class BotIdentity(BlueChatDbContext db, JobIdentity identity, BotCaller caller)
{
    public const string PathPrefix = "/api/v1/bot";
    public const string Role = "Chat.Bot";

    public async Task<bool> ResolveAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (principal.FindFirstValue(BlueIdClaims.TokenSubjectType) != "app" || !principal.FindAll(BlueIdClaims.Roles).Any(r => r.Value == Role)
            || principal.FindFirstValue(BlueIdClaims.Tenant) is not { } tid || (principal.FindFirstValue("client_id") ?? principal.FindFirstValue("azp")) is not { } client)
        {
            return false;
        }

        var bot = await (from tenant in db.Tenants.IgnoreQueryFilters()
                         join b in db.Bots.IgnoreQueryFilters() on tenant.Id equals b.TenantId
                         where tenant.BlueIdTenantId == tid && tenant.DeletedAt == null && b.BlueIdClientId == client && b.DeletedAt == null && b.Enabled
                         select new { b.Id, b.TenantId, b.UserId, b.Name }).AsNoTracking().FirstOrDefaultAsync(ct);
        if (bot is null || await identity.ActAsAsync(bot.TenantId, bot.UserId, ct) != ResolveFailure.None)
        {
            return false;
        }

        caller.Set(bot.Id, bot.UserId, bot.Name);
        return true;
    }
}
