using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace TBT5Star
{
    /// <summary>
    /// Fan-out of live notifications to the pages (server-sent events on /api/devices/events): "devices" when
    /// the USB picture changed, "log" for each new entry of the <see cref="DeviceLog"/>.
    /// </summary>
    public sealed class LiveEvents
    {
        private readonly object _gate = new();
        private readonly List<Channel<(string Type, string Data)>> _subscribers = [];

        /// <param name="data">One line of text (JSON): server-sent events end a message at a blank line.</param>
        public void Publish(string type, string data)
        {
            lock (_gate)
            {
                foreach (Channel<(string, string)> subscriber in _subscribers)
                {
                    subscriber.Writer.TryWrite((type, data));
                }
            }
        }

        /// <summary>Everything published from now on, until cancelled.</summary>
        public async IAsyncEnumerable<(string Type, string Data)> Subscribe([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // A page that stops reading (asleep, hung) loses its oldest messages, never blocks the others.
            Channel<(string, string)> channel = Channel.CreateBounded<(string, string)>(
                new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });
            lock (_gate)
            {
                _subscribers.Add(channel);
            }

            try
            {
                await foreach ((string, string) message in channel.Reader.ReadAllAsync(cancellationToken))
                {
                    yield return message;
                }
            }
            finally
            {
                lock (_gate)
                {
                    _subscribers.Remove(channel);
                }
            }
        }
    }
}
