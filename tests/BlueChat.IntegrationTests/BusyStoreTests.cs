using System.Text.Json;
using BlueChat.Api.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace BlueChat.IntegrationTests;

/// <summary>BUG-209: Valkey too slow to answer is "try again", not a fault of the request.</summary>
public class BusyStoreTests
{
    [Fact]
    public async Task A_store_that_does_not_answer_in_time_is_503_to_try_again_and_anything_unexpected_stays_500()
    {
        (await AnswerAsync(new RedisTimeoutException(CommandFlags.None, "late", CommandStatus.WaitingToBeSent))).Should().Be((503, "temporarily_unavailable", "2"));
        (await AnswerAsync(new RedisConnectionException(ConnectionFailureType.SocketFailure, CommandFlags.None, "gone", null, CommandStatus.Unknown))).Should().Be((503, "temporarily_unavailable", "2"));
        (await AnswerAsync(new InvalidOperationException("bug"))).Should().Be((500, "internal_error", ""));
    }

    private static async Task<(int Status, string? Code, string RetryAfter)> AnswerAsync(Exception error)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        context.Features.Set<IExceptionHandlerFeature>(new ExceptionHandlerFeature { Error = error });
        await Problems.WriteErrorAsync(context);
        context.Response.Body.Position = 0;
        var body = await JsonDocument.ParseAsync(context.Response.Body);
        return (context.Response.StatusCode, body.RootElement.GetProperty("code").GetString(), context.Response.Headers.RetryAfter.ToString());
    }
}
