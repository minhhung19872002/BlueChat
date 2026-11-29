namespace BlueChat.Infrastructure.Chat;

/// <summary>Marks the saves made by <see cref="MessageStore"/>. Every other save that adds, changes or removes a chat
/// message is refused by the save interceptor, so sequence numbers, de-duplication and events cannot be bypassed by
/// editing a tracked message somewhere else (spec §13: all message writes go through IMessageStore).</summary>
internal static class MessageWriteScope
{
    private static readonly AsyncLocal<int> Depth = new();

    public static bool Active => Depth.Value > 0;

    public static IDisposable Enter()
    {
        Depth.Value++;
        return new Exit();
    }

    private sealed class Exit : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
            {
                return;
            }

            _done = true;
            Depth.Value--;
        }
    }
}
