using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>Who owns a directory group (contract 8.4, <c>GET groups/{id}/owners</c>): groups/delta says that a group changed, not who owns it.</summary>
public sealed class DirectoryGroupOwners(BlueIdTokenClient tokens, IHttpClientFactory http, BcSettings settings, ILogger<DirectoryGroupOwners> log)
{
    /// <summary>The owners' subjects; null when they could not be read (the next pass asks again).</summary>
    public async Task<IReadOnlyList<string>?> GetAsync(string blueIdTenantId, string groupId, CancellationToken ct)
    {
        try
        {
            var token = await tokens.GetAsync(settings.BlueIdAuthority + "/directory", "directory.read.all", blueIdTenantId, ct);
            using var client = http.CreateClient(BlueIdDefaults.HttpClient);
            var owners = new List<string>();
            string? cursor = null;
            do
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.BlueIdAuthority}/directory/v1/groups/{Uri.EscapeDataString(groupId)}/owners"
                    + (cursor is null ? "" : "?cursor=" + Uri.EscapeDataString(cursor)));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await client.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return []; // deleted meanwhile: the next round says so
                }

                if (!response.IsSuccessStatusCode)
                {
                    log.LogWarning("BlueID answered {Status} for the owners of a group", (int)response.StatusCode);
                    return null;
                }

                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var data = body.RootElement.GetProperty("data");
                owners.AddRange(data.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).OfType<string>());
                cursor = data.TryGetProperty("nextCursor", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            }
            while (cursor is not null);

            return owners;
        }
        catch (Exception error) when (error is BlueIdException or HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            || (error is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning(error, "The owners of a group could not be read from BlueID");
            return null;
        }
    }
}
