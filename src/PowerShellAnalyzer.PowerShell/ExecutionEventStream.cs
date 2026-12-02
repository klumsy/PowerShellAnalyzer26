using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class ExecutionEventStream
{
    internal const int DataCapacity = 512;

    private readonly object _admission = new();
    private readonly Channel<BufferedEvent> _incoming = Channel.CreateUnbounded<BufferedEvent>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<BufferedEvent> _outgoing = Channel.CreateUnbounded<BufferedEvent>(
        new UnboundedChannelOptions { SingleWriter = true });
    private int _pendingData;
    private int _waitingProducers;
    private bool _stopData;
    private bool _completed;

    internal ExecutionEventStream() => Reader = new DeliveryReader(this);

    internal DeliveryReader Reader { get; }

    internal bool DataAdmissionStopped
    {
        get { lock (_admission) return _stopData; }
    }

    // Control events share the FIFO, but must be publishable under session locks
    // and while the consumer is paused or has stopped reading.
    internal void PublishControl(SessionEvent update) => _incoming.Writer.TryWrite(new(update, IsData: false));

    // Native pipeline callbacks can wait here, but callers must not hold session locks.
    internal bool PublishData(SessionEvent update)
    {
        lock (_admission)
        {
            // A slot spans both queues, so faster projection cannot move the backlog downstream.
            while (!_stopData && !_completed && _pendingData == DataCapacity)
            {
                _waitingProducers++;
                try { Monitor.Wait(_admission); }
                finally { _waitingProducers--; }
            }

            if (_stopData || _completed || !_incoming.Writer.TryWrite(new(update, IsData: true)))
                return false;

            _pendingData++;
            return true;
        }
    }

    internal void StopDataAdmission()
    {
        lock (_admission)
        {
            _stopData = true;
            Monitor.PulseAll(_admission);
        }
    }

    internal void Complete(Exception? error = null)
    {
        lock (_admission)
        {
            _completed = true;
            _incoming.Writer.TryComplete(error);
            Monitor.PulseAll(_admission);
        }
    }

    internal async Task ProjectAsync(Func<SessionEvent, SessionEvent> project)
    {
        try
        {
            await foreach (var item in _incoming.Reader.ReadAllAsync().ConfigureAwait(false))
                _outgoing.Writer.TryWrite(item with { Update = project(item.Update) });

            _outgoing.Writer.TryComplete();
        }
        catch (Exception error)
        {
            Complete(error);
            _outgoing.Writer.TryComplete(error);
        }
    }

    private void ReleaseData()
    {
        lock (_admission)
        {
            if (_pendingData-- == DataCapacity)
                Monitor.PulseAll(_admission);
        }
    }

    private readonly record struct BufferedEvent(SessionEvent Update, bool IsData);

    internal sealed class DeliveryReader(ExecutionEventStream owner) : ChannelReader<SessionEvent>
    {
        public override Task Completion => owner._outgoing.Reader.Completion;

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            owner._outgoing.Reader.WaitToReadAsync(cancellationToken);

        public override bool TryRead([MaybeNullWhen(false)] out SessionEvent item)
        {
            if (!owner._outgoing.Reader.TryRead(out var buffered))
            {
                item = null;
                return false;
            }

            if (buffered.IsData)
                owner.ReleaseData();

            item = buffered.Update;
            return true;
        }

        internal int PendingDataCount
        {
            get { lock (owner._admission) return owner._pendingData; }
        }

        internal bool IsProducerWaiting
        {
            get { lock (owner._admission) return owner._waitingProducers > 0; }
        }
    }
}
