using System.Threading.Channels;

namespace PR_Risk_Analyzer.Services;

/// <summary>
/// Thread-safe queue that decouples webhook receipt from analysis execution.
/// The WebhookController enqueues a PR number; AnalysisWorker drains it.
/// </summary>
public sealed class AnalysisQueue
{
    // Unbounded channel: never blocks the producer (webhook handler)
    private readonly Channel<int> _channel =
        Channel.CreateUnbounded<int>(new UnboundedChannelOptions
        {
            SingleReader = true,   // only AnalysisWorker reads
            SingleWriter = false   // multiple concurrent webhooks can write
        });

    public void Enqueue(int prNumber) =>
        _channel.Writer.TryWrite(prNumber);

    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);
}
