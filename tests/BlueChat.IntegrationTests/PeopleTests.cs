using System.Net;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

[Collection(StackCollection.Name)]
public sealed class PeopleTests(StackFixture stack)
{
    [Fact]
    public async Task People_are_found_by_name_or_email_without_accents_within_the_organisation_only()
    {
        var tenant = "people-" + Guid.NewGuid().ToString("N")[..10];
        var me = TestUser.New(tenant, "Me Myself");
        var dang = TestUser.New(tenant, "Đặng Văn An", $"an.dang.{Guid.NewGuid():N}@acme.test");
        var other = TestUser.New("people-" + Guid.NewGuid().ToString("N")[..10], "Đặng Khác");
        foreach (var user in new[] { me, dang, other })
        {
            await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(user)).GetAsync("/api/v1/me"));
        }

        using var client = stack.Client(stack.BlueId.Token(me));
        var found = await StackFixture.DataAsync(await client.GetAsync("/api/v1/people?q=dang%20van"));
        found.EnumerateArray().Select(person => person.GetProperty("displayName").GetString()).Should().Equal("Đặng Văn An");
        (await StackFixture.DataAsync(await client.GetAsync("/api/v1/people?q=myself"))).GetArrayLength().Should().Be(0, "the caller is not listed");
        (await StackFixture.DataAsync(await client.GetAsync($"/api/v1/people?q={Uri.EscapeDataString(dang.Email!)}"))).GetArrayLength().Should().Be(1);

        var guest = TestUser.New(tenant, "Guest") with { Guest = true };
        (await stack.Client(stack.BlueId.Token(guest)).GetAsync("/api/v1/people?q=dang")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
