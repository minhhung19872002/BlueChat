using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>What groups/delta does not say of collaboration groups: who owns one (contract 8.4, <c>GET groups/{id}/owners</c>), and whether guests
/// may see what is in it now (contract 1.89, 8.7): one setting of the organisation changes that for every group without a change of any of them.</summary>
public sealed class DirectoryGroupOwners(BlueIdTokenClient tokens, IHttpClientFactory http, BcSettings settings, ILogger<DirectoryGroupOwners> log)
{
    /// <summary>The owners' subjects; null when they could not be read (the next pass asks again).</summary>
    public Task<IReadOnlyList<string>?> GetAsync(string blueIdTenantId, string groupId, CancellationToken ct) =>
        ReadAsync(blueIdTenantId, $"groups/{Uri.EscapeDataString(groupId)}/owners", item => item.GetProperty("id").GetString(), ct);

    /// <summary>Collaboration groups whose guests may not see what is in them now; null when that could not be read. BlueID before 1.89 does not
    /// say it: guests may.</summary>
    public Task<IReadOnlyList<string>?> ClosedToGuestsAsync(string blueIdTenantId, CancellationToken ct) =>
        ReadAsync(blueIdTenantId, "groups?top=999&filter=" + Uri.EscapeDataString("type eq \"COLLABORATION\""),
            item => item.TryGetProperty("guestAccess", out var access) && access.ValueKind == JsonValueKind.False ? item.GetProperty("id").GetString() : null, ct);

    private async Task<IReadOnlyList<string>?> ReadAsync(string blueIdTenantId, string path, Func<JsonElement, string?> pick, CancellationToken ct)
    {
        try
        {
            var token = await tokens.GetAsync(settings.BlueIdAuthority + "/directory", "directory.read.all", blueIdTenantId, ct);
            using var client = http.CreateClient(BlueIdDefaults.HttpClient);
            var found = new List<string>();
            string? cursor = null;
            do
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.BlueIdAuthority}/directory/v1/{path}"
                    + (cursor is null ? "" : (path.Contains('?') ? "&" : "?") + "cursor=" + Uri.EscapeDataString(cursor)));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await client.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return []; // deleted meanwhile: the next round says so
                }

                if (!response.IsSuccessStatusCode)
                {
                    log.LogWarning("BlueID answered {Status} for {Path}", (int)response.StatusCode, path);
                    return null;
                }

                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var data = body.RootElement.GetProperty("data");
                found.AddRange(data.GetProperty("items").EnumerateArray().Select(pick).OfType<string>());
                cursor = data.TryGetProperty("nextCursor", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            }
            while (cursor is not null);

            return found;
        }
        catch (Exception error) when (error is BlueIdException or HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            || (error is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning(error, "{Path} could not be read from BlueID", path);
            return null;
        }
    }
}
