using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace BlueChat.TestSupport;

/// <summary>
/// Sample data for a demonstration stack (spec §14.2, docs/00 D70), made through the API as its people: two organisations
/// (English "Northwind Labs", Vietnamese "Công ty Sao Mai"), 20 people each with names from many countries, teams with
/// standard and private channels, posts and replies, one-to-one and group chats in several languages, a file, a poll with
/// votes, reactions, scheduled and recurring meetings. Times are from now on (nothing in the future except meetings). Runs
/// once: a second run sees the first team and stops. The people can also sign in to the web through this issuer (login hint
/// = their login, e.g. "amara.okafor").
/// </summary>
public sealed class SampleData(TestBlueId issuer, Func<HttpClient> newClient)
{
    private sealed record Person(string Login, string Name, string Tenant, HttpClient Client)
    {
        public Guid Id { get; set; }
    }

    private sealed record Org(string Tenant, string Name, string Language, string TimeZone, string[] People, string[] Lines);

    private static readonly Org[] Orgs =
    [
        new("northwind", "Northwind Labs", "en", "Europe/London",
            ["Amara Okafor", "Liam O'Connor", "Sofia Rossi", "Hiroshi Tanaka", "Priya Natarajan", "Mateo García", "Elena Petrova",
             "Noah Schmidt", "Aisha Rahman", "Lucas Martin", "Chen Wei", "Fatima Zahra", "Jonas Lindqvist", "Ana Souza",
             "Kwame Mensah", "Yuki Sato", "Olivia Brown", "Ravi Kapoor", "Isabel Fernández", "Tomasz Nowak"],
            ["Morning! Has anyone looked at the release notes yet?", "I'll review them after the stand-up.",
             "Ciao a tutti, la demo è pronta per giovedì.", "テストはすべて通りました。", "Great work on the dashboard 🎉",
             "Can we move the sync to 3 pm?", "¿Alguien tiene el enlace del diseño?", "Sharing the agenda in a minute.",
             "Ich schaue mir das morgen an.", "Thanks, that fixed it.", "Let's keep the meeting short today.",
             "Bonne idée, je m'en occupe."]),
        new("saomai", "Công ty Sao Mai", "vi", "Asia/Ho_Chi_Minh",
            ["Nguyễn Thị Lan", "Trần Minh Quân", "Lê Hoàng Anh", "Phạm Thu Hà", "Hoàng Văn Nam", "Vũ Ngọc Mai", "Đặng Quốc Bảo",
             "Bùi Thanh Tâm", "Đỗ Khánh Linh", "Ngô Đức Huy", "Dương Mỹ Duyên", "Lý Gia Hân", "Phan Tuấn Kiệt", "Võ Thị Hồng",
             "Trịnh Hải Đăng", "Mai Phương Thảo", "Hồ Nhật Minh", "Châu Bảo Ngọc", "Tạ Quang Vinh", "Somchai Wongsakul"],
            ["Chào mọi người, sáng nay mình họp lúc 9 giờ nhé.", "Em gửi báo cáo tuần trong chiều nay ạ.",
             "Anh xem giúp em bản kế hoạch quý tới với.", "Ok, mình sẽ xem sau buổi họp.", "Cảm ơn cả nhóm, làm tốt lắm 👏",
             "Hello team, the client confirmed the schedule.", "Chị đã cập nhật số liệu trên bảng tính.",
             "Mai mình nghỉ phép, có gì nhắn tin cho mình nhé.", "ขอบคุณครับ เดี๋ยวผมส่งไฟล์ให้", "Họp xong mình chốt luôn nhé.",
             "Đã nhận, em xử lý ngay.", "Cuối tuần này cả nhóm đi ăn trưa nhé!"]),
    ];


    private static readonly string[] LunchVi = ["Phở", "Cơm tấm", "Bún chả"];
    private static readonly string[] LunchEn = ["Ramen", "Tacos", "Salad bar"];

    /// <summary>A client per person, against an API at <paramref name="api"/>.</summary>
    public static SampleData For(TestBlueId issuer, Uri api) => new(issuer, () => new HttpClient { BaseAddress = api });

    /// <summary>Fills the API with the sample data; returns how many people each organisation got (0: already there).</summary>
    public async Task<IReadOnlyDictionary<string, int>> RunAsync(CancellationToken ct)
    {
        using var probe = newClient();
        for (var i = 0; ; i++)
        {
            try
            {
                if ((await probe.GetAsync("/health/ready", ct)).IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (HttpRequestException)
            {
            }

            if (i == 120)
            {
                throw new InvalidOperationException("The API did not become ready.");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        var result = new Dictionary<string, int>();
        foreach (var org in Orgs)
        {
            issuer.SetTenantName(org.Tenant, org.Name);
            var people = new List<Person>();
            foreach (var name in org.People)
            {
                var login = Login(name);
                var user = new TestUser("sample-" + org.Tenant + "-" + login, org.Tenant, name, $"{login}@{org.Tenant}.test");
                issuer.AddUser(login, user);
                var client = newClient();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.Token(user, TimeSpan.FromHours(2)));
                client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue(org.Language));
                var person = new Person(login, name, org.Tenant, client);
                person.Id = (await DataAsync(await client.GetAsync("/api/v1/me", ct), ct)).GetProperty("userId").GetGuid();
                people.Add(person);
            }

            if ((await DataAsync(await people[0].Client.GetAsync("/api/v1/teams", ct), ct)).GetArrayLength() > 0)
            {
                result[org.Tenant] = 0;
                continue;
            }

            await SeedAsync(org, people, ct);
            result[org.Tenant] = people.Count;
        }

        return result;
    }

    private static string Login(string name) => string.Concat(name.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        .Replace("đ", "d", StringComparison.Ordinal).Replace("Đ", "D", StringComparison.Ordinal).ToLowerInvariant()
        .Replace(' ', '.').Replace("'", "", StringComparison.Ordinal);

    private static async Task SeedAsync(Org org, List<Person> people, CancellationToken ct)
    {
        var vi = org.Language == "vi";
        var line = 0;
        string Next() => org.Lines[line++ % org.Lines.Length];

        // Everyone in the Vietnamese organisation reads BlueChat in Vietnamese.
        foreach (var person in people)
        {
            var settings = await DataAsync(await person.Client.GetAsync("/api/v1/me/settings", ct), ct);
            var changed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
            changed["language"] = JsonSerializer.SerializeToElement(org.Language);
            changed["timeZone"] = JsonSerializer.SerializeToElement(org.TimeZone);
            await DataAsync(await person.Client.PutAsJsonAsync("/api/v1/me/settings", changed, ct), ct);
        }

        // Teams: everyone in the first, two smaller ones; a private channel in each.
        (string Name, string General, string Other, string Private, int[] Members)[] teams =
        [
            (vi ? "Toàn công ty" : "Everyone at Northwind", vi ? "Chung" : "General", vi ? "Thông báo" : "Announcements", vi ? "Ban điều hành" : "Leadership",
                Enumerable.Range(1, people.Count - 1).ToArray()),
            (vi ? "Dự án Bình Minh" : "Project Aurora", vi ? "Chung" : "General", vi ? "Thiết kế" : "Design", vi ? "Ngân sách" : "Budget", [1, 2, 3, 4, 5, 6, 7]),
            (vi ? "Kinh doanh" : "Sales", vi ? "Chung" : "General", vi ? "Khách hàng" : "Customers", vi ? "Hợp đồng" : "Contracts", [8, 9, 10, 11, 12]),
        ];
        Guid firstTeam = default, firstChannel = default;
        foreach (var (name, general, other, secret, members) in teams)
        {
            var owner = people[0];
            var team = await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams", new
            {
                name, firstChannelName = general, memberIds = members.Select(i => people[i].Id), visibility = 0,
            }, ct), ct);
            var teamId = team.GetProperty("id").GetGuid();
            var generalId = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
            if (firstTeam == default)
            {
                (firstTeam, firstChannel) = (teamId, generalId);
            }

            var otherId = (await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = other, description = (string?)null }, ct), ct))
                .GetProperty("id").GetGuid();
            await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new
            {
                name = secret, type = 1, memberIds = members.Take(2).Select(i => people[i].Id),
            }, ct), ct);
            foreach (var channel in new[] { generalId, otherId })
            {
                for (var p = 0; p < 3; p++)
                {
                    var author = people[members[(p * 3 + (channel == generalId ? 0 : 1)) % members.Length]];
                    var post = await DataAsync(await author.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
                        new { clientMessageId = Guid.NewGuid(), text = Next() }, ct), ct);
                    var postId = post.GetProperty("postId").GetGuid();
                    foreach (var r in members.Take(2))
                    {
                        await DataAsync(await people[r].Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{postId}/replies",
                            new { clientMessageId = Guid.NewGuid(), text = Next() }, ct), ct);
                    }
                }
            }
        }

        // One-to-one chats with a few lines each, a reaction on the last.
        for (var i = 0; i < 8; i++)
        {
            var (a, b) = (people[i], people[i + 10]);
            var chat = (await DataAsync(await a.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = b.Id }, ct), ct)).GetProperty("id").GetGuid();
            JsonElement last = default;
            for (var m = 0; m < 5; m++)
            {
                last = await DataAsync(await (m % 2 == 0 ? a : b).Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
                    new { clientMessageId = Guid.NewGuid(), text = Next(), importance = 0 }, ct), ct);
            }

            await DataAsync(await a.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{last.GetProperty("id").GetGuid()}/reactions", new { emoji = "👍" }, ct), ct);
        }

        // Group chats: a poll with votes, and a shared file.
        for (var g = 0; g < 3; g++)
        {
            var host = people[g * 3];
            var others = people.Skip(g * 3 + 1).Take(4).ToList();
            var chat = (await DataAsync(await host.Client.PostAsJsonAsync("/api/v1/chats/group", new
            {
                title = vi ? $"Nhóm chat {g + 1}" : $"Group chat {g + 1}", participantIds = others.Select(o => o.Id),
            }, ct), ct)).GetProperty("id").GetGuid();
            foreach (var who in others.Prepend(host))
            {
                await DataAsync(await who.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = Next(), importance = 0 }, ct), ct);
            }

            if (g == 0)
            {
                var poll = await DataAsync(await host.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls", new
                {
                    clientMessageId = Guid.NewGuid(), question = vi ? "Trưa nay ăn gì?" : "Where shall we have lunch?",
                    options = vi ? LunchVi : LunchEn,
                }, ct), ct);
                var pollId = poll.GetProperty("poll").GetProperty("id").GetGuid();
                for (var v = 0; v < others.Count; v++)
                {
                    await DataAsync(await others[v].Client.PutAsJsonAsync($"/api/v1/polls/{pollId}/vote", new { choices = new[] { v % 3 + 1 } }, ct), ct);
                }
            }

            if (g == 1)
            {
                var fileId = await UploadAsync(host, chat, vi ? "ke-hoach-quy.txt" : "quarterly-plan.txt",
                    vi ? "Kế hoạch quý: 1. Ra mắt sản phẩm 2. Tuyển thêm 3 người 3. Họp khách hàng hằng tháng\n"
                        : "Quarterly plan: 1. Launch 2. Hire three people 3. Monthly customer reviews\n", ct);
                await DataAsync(await host.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
                {
                    clientMessageId = Guid.NewGuid(), text = vi ? "Kế hoạch quý đây ạ." : "Here is the quarterly plan.", importance = 0, attachmentIds = new[] { fileId },
                }, ct), ct);
            }
        }

        // Meetings: tomorrow at 10 in the organisation's zone, a weekly one, and one in the first team's General channel.
        var zone = TimeZoneInfo.FindSystemTimeZoneById(org.TimeZone);
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date;
        DateTimeOffset At(int days, int hour) => new(today.AddDays(days).AddHours(hour), zone.GetUtcOffset(today.AddDays(days).AddHours(hour)));
        object Invite(params int[] who) => who.Select(i => new { userId = people[i].Id, required = true }).ToArray();
        await DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = vi ? "Họp kế hoạch tuần" : "Weekly planning", descriptionHtml = (string?)null, startAt = At(1, 10), endAt = At(1, 11), timeZone = org.TimeZone,
            recurrence = (string?)null, invitees = Invite(1, 2, 3, 4),
        }, ct), ct);
        await DataAsync(await people[1].Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = vi ? "Giao ban sáng thứ Hai" : "Monday stand-up", descriptionHtml = (string?)null, startAt = At(1, 9), endAt = At(1, 9).AddMinutes(15),
            timeZone = org.TimeZone, recurrence = "FREQ=WEEKLY;BYDAY=MO;COUNT=12", invitees = Invite(0, 2, 5, 6),
        }, ct), ct);
        await DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = vi ? "Họp toàn công ty" : "All-hands", descriptionHtml = (string?)null, startAt = At(3, 15), endAt = At(3, 16), timeZone = org.TimeZone,
            recurrence = (string?)null, invitees = Array.Empty<object>(), teamId = firstTeam, channelId = firstChannel,
        }, ct), ct);
    }

    /// <summary>A small file through the tus upload the web uses (creation, then one PATCH).</summary>
    private static async Task<Guid> UploadAsync(Person person, Guid chat, string name, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files");
        create.Headers.Add("Tus-Resumable", "1.0.0");
        create.Headers.Add("Upload-Length", bytes.Length.ToString(CultureInfo.InvariantCulture));
        create.Headers.Add("Upload-Metadata",
            $"filename {Convert.ToBase64String(Encoding.UTF8.GetBytes(name))},conversationId {Convert.ToBase64String(Encoding.UTF8.GetBytes(chat.ToString()))}");
        var created = await DataAsync(await person.Client.SendAsync(create, ct), ct);
        var fileId = created.GetProperty("id").GetGuid();
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/files/{fileId}") { Content = new ByteArrayContent(bytes) };
        patch.Headers.Add("Tus-Resumable", "1.0.0");
        patch.Headers.Add("Upload-Offset", "0");
        patch.Content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
        (await person.Client.SendAsync(patch, ct)).EnsureSuccessStatusCode();
        return fileId;
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {(int)response.StatusCode} {body}");
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").Clone();
    }
}
