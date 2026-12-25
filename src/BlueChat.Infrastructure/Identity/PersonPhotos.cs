using System.Net;
using System.Net.Http.Headers;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Identity;

public sealed record PersonPhoto(byte[] Bytes, string ContentType);

/// <summary>
/// People's photos (T-968) live in BlueID (contract 8.4, <c>GET users/{id}/photo?size=48|96|240</c>) and are read with the organisation's own
/// directory token. A photo is kept in Valkey for an hour under its version, so a new photo is a new key and people opening the same chats
/// do not each ask BlueID.
/// </summary>
public sealed class PersonPhotos(BlueIdTokenClient tokens, IHttpClientFactory http, BcSettings settings, IConnectionMultiplexer valkey, ILogger<PersonPhotos> log)
{
    public static readonly IReadOnlyList<int> Sizes = [48, 96, 240];

    /// <summary>The contract's limit for one size.</summary>
    private const int MaxBytes = 256 * 1024;
    private static readonly TimeSpan Keep = TimeSpan.FromHours(1);

    public async Task<PersonPhoto?> GetAsync(string blueIdTenantId, string subject, string version, int size, CancellationToken ct)
    {
        var store = valkey.GetDatabase();
        var key = $"bc:photo:{blueIdTenantId}:{subject}:{size}:{version}";
        if ((byte[]?)await store.StringGetAsync(key) is { Length: > 0 } kept && TypeOf(kept) is { } keptType)
        {
            return new PersonPhoto(kept, keptType);
        }

        try
        {
            var token = await tokens.GetAsync(settings.BlueIdAuthority + "/directory", "directory.read.all", blueIdTenantId, ct);
            using var client = http.CreateClient(BlueIdDefaults.HttpClient);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{settings.BlueIdAuthority}/directory/v1/users/{Uri.EscapeDataString(subject)}/photo?size={size}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes)
            {
                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    log.LogWarning("BlueID answered {Status} for a person's photo", (int)response.StatusCode);
                }

                return null;
            }

            await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (TypeOf(bytes) is not { } type)
            {
                return null;
            }

            await store.StringSetAsync(key, bytes, Keep);
            return new PersonPhoto(bytes, type);
        }
        catch (Exception error) when (error is BlueIdException or HttpRequestException || (error is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // Initials are shown instead.
            log.LogWarning(error, "A person's photo could not be read from BlueID");
            return null;
        }
    }

    /// <summary>PNG or JPEG by its first bytes, never by what a header says.</summary>
    private static string? TypeOf(byte[] bytes) =>
        bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg" : null;
}
