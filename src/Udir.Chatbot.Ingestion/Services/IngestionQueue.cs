using System.Threading.Channels;

namespace Udir.Chatbot.Ingestion.Services;

/// <summary>In-memory queue of job ids; the database holds the authoritative job state.</summary>
public sealed class IngestionQueue
{
    private readonly Channel<int> _channel = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });

    public void Enqueue(int jobId) => _channel.Writer.TryWrite(jobId);

    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}
