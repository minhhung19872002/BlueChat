using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Compliance;

/// <summary>
/// Information barriers (T-253, docs/00 D59): who may not reach whom in this organisation, read once per request. A barrier
/// between two segments blocks both ways.
/// </summary>
public sealed class InformationBarriers(BlueChatDbContext db)
{
    private Dictionary<Guid, HashSet<Guid>>? _blocked;

    private async Task<Dictionary<Guid, HashSet<Guid>>> LoadAsync(CancellationToken ct)
    {
        if (_blocked is not null)
        {
            return _blocked;
        }

        var segments = (await db.Segments.AsNoTracking().ToListAsync(ct))
            .ToDictionary(s => s.Id, s => JsonSerializer.Deserialize<List<Guid>>(s.UserIds) ?? []);
        var blocked = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var barrier in await db.InformationBarriers.AsNoTracking().ToListAsync(ct))
        {
            if (!segments.TryGetValue(barrier.SegmentA, out var a) || !segments.TryGetValue(barrier.SegmentB, out var b))
            {
                continue;
            }

            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                foreach (var user in from)
                {
                    if (!blocked.TryGetValue(user, out var set))
                    {
                        blocked[user] = set = [];
                    }

                    set.UnionWith(to.Where(other => other != user));
                }
            }
        }

        return _blocked = blocked;
    }

    /// <summary>Everyone a barrier covers, with the people they may not reach.</summary>
    public async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> BlockedAsync(CancellationToken ct) => await LoadAsync(ct);

    /// <summary>The people <paramref name="userId"/> may not reach.</summary>
    public async Task<IReadOnlySet<Guid>> BlockedForAsync(Guid userId, CancellationToken ct) =>
        (await LoadAsync(ct)).TryGetValue(userId, out var set) ? set : new HashSet<Guid>();

    /// <summary>True when any two of these people may not reach each other.</summary>
    public async Task<bool> AnyBlockedAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var blocked = await LoadAsync(ct);
        return blocked.Count > 0 && userIds.Any(u => blocked.TryGetValue(u, out var set) && userIds.Any(set.Contains));
    }
}

/// <summary>
/// Data loss prevention (T-254, docs/00 D59): finds sensitive data in a message's text under the organisation's DLP policies,
/// before it is posted. Detection is deterministic: digit runs checked by Luhn (cards) or by province code (CCCD), keywords
/// as whole words with accents and case aside.
/// </summary>
public sealed partial class DataLossPrevention(BlueChatDbContext db)
{
    [GeneratedRegex(@"(?<![\d])(?:\d[ \-]?){12,18}\d(?![\d])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex DigitRuns();

    [GeneratedRegex(@"(?<![\d])\d{12}(?![\d])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex TwelveDigits();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])[A-Za-z]{2}\d{2}(?:[A-Za-z0-9]{11,30}|(?: [A-Za-z0-9]{4}){2,7}(?: [A-Za-z0-9]{1,3})?)(?![\p{L}\p{N}])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex IbanCandidates();

    /// <summary>The names of the policies the text breaks in this location (empty: it may be posted).</summary>
    public async Task<IReadOnlyList<string>> BreachesAsync(string text, RetentionLocations location, CancellationToken ct) =>
        (await BrokenAsync(text, location, ct)).Select(p => p.Name).ToList();

    /// <summary>The policies the text breaks in this location.</summary>
    public async Task<IReadOnlyList<DlpPolicy>> BrokenAsync(string text, RetentionLocations location, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var policies = await db.DlpPolicies.AsNoTracking().Where(p => p.Enabled).ToListAsync(ct);
        return policies.Where(p => p.Locations.HasFlag(location) && Breaks(p, text)).ToList();
    }

    public static bool Breaks(DlpPolicy policy, string text) =>
        (policy.Types.HasFlag(SensitiveInfoTypes.CreditCard) && HasCardNumber(text))
        || (policy.Types.HasFlag(SensitiveInfoTypes.VnCitizenId) && HasCitizenId(text))
        || (policy.Types.HasFlag(SensitiveInfoTypes.Iban) && HasIban(text))
        || HasKeyword(text, JsonSerializer.Deserialize<List<string>>(policy.Keywords) ?? []);

    public static bool HasCardNumber(string text) =>
        DigitRuns().Matches(text).Any(m =>
        {
            var digits = m.Value.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
            return digits.Length is >= 13 and <= 19 && Luhn(digits);
        });

    /// <summary>CCCD: the first three digits are a province code (001–096).</summary>
    public static bool HasCitizenId(string text) =>
        TwelveDigits().Matches(text).Any(m => int.Parse(m.Value.AsSpan(0, 3), CultureInfo.InvariantCulture) is >= 1 and <= 96);

    /// <summary>IBAN (ISO 13616): the first four characters moved to the end, letters as 10–35, the number mod 97 is 1.</summary>
    public static bool HasIban(string text) =>
        IbanCandidates().Matches(text).Any(m =>
        {
            var compact = m.Value.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
            if (compact.Length is < 15 or > 34)
            {
                return false;
            }

            var remainder = 0;
            foreach (var c in compact[4..] + compact[..4])
            {
                var value = char.IsAsciiDigit(c) ? c - '0' : c - 'A' + 10;
                remainder = value >= 10 ? (remainder * 100 + value) % 97 : (remainder * 10 + value) % 97;
            }

            return remainder == 1;
        });

    public static bool HasKeyword(string text, IReadOnlyList<string> keywords)
    {
        if (keywords.Count == 0)
        {
            return false;
        }

        var folded = " " + Fold(text) + " ";
        return keywords.Select(k => Fold(k).Trim()).Where(k => k.Length > 0)
            .Any(k => Regex.IsMatch(folded, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(k)}(?![\p{{L}}\p{{N}}])", RegexOptions.None, TimeSpan.FromMilliseconds(200)));
    }

    private static bool Luhn(int[] digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }

    /// <summary>Lower case without accents (đ as d), as BlueChat's searches fold Vietnamese.</summary>
    private static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
