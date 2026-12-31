namespace BlueChat.Media.Tests;

/// <summary>The API → media node control commands (docs/00 D38).</summary>
public sealed class NodeCommandTests
{
    [Fact]
    public void Every_command_survives_the_trip_through_its_json()
    {
        var call = Guid.NewGuid();
        var who = Guid.NewGuid().ToString("N");
        NodeCommand[] commands =
        [
            new(call, NodeAction.Mute, who),
            new(call, NodeAction.Permissions, who, CallPermissions.Camera),
            new(call, NodeAction.Permissions, who, CallPermissions.None),
            // BUG-152: the higher flags travel too.
            new(call, NodeAction.Permissions, who, CallPermissions.Microphone | CallPermissions.Produce | CallPermissions.Masked | CallPermissions.AudioOnly
                | CallPermissions.RealTimeText),
            new(call, NodeAction.Remove, who),
            new(call, NodeAction.End),
            new(call, NodeAction.Rename, who, Name: "An (Sales)"),
            // T-1038: the longest caption, in letters JSON escapes, still fits.
            new(call, NodeAction.Caption, Text: new string('ệ', NodeCommand.MaxCaption), Sequence: long.MaxValue),
        ];
        foreach (var command in commands)
        {
            NodeCommand.Parse(command.Write()).Should().Be(command);
        }

        NodeCommand.ChannelFor("node-a").Should().Be("bc:media:control:node-a");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"v":2,"call":"00000000000000000000000000000001","action":"End"}""")]
    [InlineData("""{"v":"1","call":"00000000000000000000000000000001","action":"End"}""")]
    [InlineData("""{"v":1,"call":"not-a-guid","action":"End"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Explode"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"3"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Mute"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Mute","participant":"bob"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Permissions","participant":"00000000000000000000000000000002"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Permissions","participant":"00000000000000000000000000000002","permissions":99}""")]
    // A rename (T-664) carries a name: present, not blank, at most 100 characters, no control characters.
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Rename","participant":"00000000000000000000000000000002"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Rename","participant":"00000000000000000000000000000002","name":"  "}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Rename","participant":"00000000000000000000000000000002","name":"a\nb"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Rename","name":"An"}""")]
    // A caption (T-1038) carries words and its number.
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Caption","sequence":1}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Caption","text":"","sequence":1}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Caption","text":"Hello"}""")]
    [InlineData("""{"v":1,"call":"00000000000000000000000000000001","action":"Caption","text":"Hello","sequence":"1"}""")]
    public void Anything_else_is_not_a_command(string json) => NodeCommand.Parse(json).Should().BeNull();

    [Fact]
    public void An_oversized_message_is_not_read() =>
        NodeCommand.Parse("""{"v":1,"call":"00000000000000000000000000000001","action":"End","pad":" """ + new string('x', NodeCommand.MaxBytes) + "\"}")
            .Should().BeNull();
}
