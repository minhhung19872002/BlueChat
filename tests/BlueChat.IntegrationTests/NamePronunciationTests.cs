using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>
/// Name pronunciation (T-751): a person records how they say their name; colleagues see it on the profile card and play it; a new
/// recording replaces the old one, deleting removes it, and the organisation's messaging setting turns the feature off.
/// </summary>
[Collection(StackCollection.Name)]
public sealed class NamePronunciationTests(StackFixture stack)
{
    /// <summary>The first bytes of a WebM file (EBML header), as a browser's MediaRecorder writes it.</summary>
    private static readonly byte[] Webm = [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0xF7, 0x81, 0x01, 0x42, 0xF2, 0x81];

    private static ByteArrayContent Audio(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    [Fact]
    public async Task A_recorded_name_plays_from_the_profile_card_until_deleted_or_turned_off()
    {
        var tid = "np-" + Guid.NewGuid().ToString("N")[..10];
        TestUser[] users = [TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }, TestUser.New(tid, "Ann"), TestUser.New(tid, "Bob")];
        var clients = users.Select(u => stack.Client(stack.BlueId.Token(u), "en")).ToArray();
        var (admin, ann, bob) = (clients[0], clients[1], clients[2]);
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("namePronunciation").GetBoolean().Should().BeTrue();

        // Not audio: refused. A WebM recording: kept, shown on the card, played back as audio.
        (await ann.PutAsync("/api/v1/me/name-pronunciation", Audio("not audio at all"u8.ToArray()))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await DataAsync(await bob.GetAsync($"/api/v1/people/{annId}"))).GetProperty("namePronunciation").GetBoolean().Should().BeFalse();
        (await ann.PutAsync("/api/v1/me/name-pronunciation", Audio(Webm))).IsSuccessStatusCode.Should().BeTrue();
        (await DataAsync(await bob.GetAsync($"/api/v1/people/{annId}"))).GetProperty("namePronunciation").GetBoolean().Should().BeTrue();
        var played = await bob.GetAsync($"/api/v1/people/{annId}/name-pronunciation");
        played.StatusCode.Should().Be(HttpStatusCode.OK);
        played.Content.Headers.ContentType!.MediaType.Should().Be("audio/webm");
        (await played.Content.ReadAsByteArrayAsync()).Should().Equal(Webm);

        // A retake replaces it.
        var retake = Webm.Concat(new byte[] { 0x01, 0x02 }).ToArray();
        (await ann.PutAsync("/api/v1/me/name-pronunciation", Audio(retake))).IsSuccessStatusCode.Should().BeTrue();
        (await (await bob.GetAsync($"/api/v1/people/{annId}/name-pronunciation")).Content.ReadAsByteArrayAsync()).Should().Equal(retake);

        // The organisation turns it off: no recording on cards, none to record; back on, it is there again.
        (await DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/messaging-settings", new { priorityAccountChatControl = false, namePronunciation = false })))
            .GetProperty("namePronunciation").GetBoolean().Should().BeFalse();
        (await DataAsync(await bob.GetAsync($"/api/v1/people/{annId}"))).GetProperty("namePronunciation").GetBoolean().Should().BeFalse();
        (await bob.GetAsync($"/api/v1/people/{annId}/name-pronunciation")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ann.PutAsync("/api/v1/me/name-pronunciation", Audio(Webm))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("namePronunciation").GetBoolean().Should().BeFalse();
        await DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/messaging-settings", new { priorityAccountChatControl = false, namePronunciation = true }));
        (await DataAsync(await bob.GetAsync($"/api/v1/people/{annId}"))).GetProperty("namePronunciation").GetBoolean().Should().BeTrue();

        // Deleted: gone from the card.
        (await ann.DeleteAsync("/api/v1/me/name-pronunciation")).IsSuccessStatusCode.Should().BeTrue();
        (await DataAsync(await bob.GetAsync($"/api/v1/people/{annId}"))).GetProperty("namePronunciation").GetBoolean().Should().BeFalse();
        (await bob.GetAsync($"/api/v1/people/{annId}/name-pronunciation")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
