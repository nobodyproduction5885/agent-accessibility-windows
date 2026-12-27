using AgentAccess.Core;

namespace AgentAccess.Observation;

internal sealed class UiObservationMetricsAccumulator
{
    private readonly object _gate = new();
    private long _signalsReceived;
    private long _signalsCoalesced;
    private long _signalsDropped;
    private long _capturesAttempted;
    private long _capturesSucceeded;
    private long _capturesFailed;
    private long _capturesTimedOut;
    private int _consecutiveFailures;
    private double? _lastCaptureDurationMs;
    private double _totalCaptureDurationMs;
    private double? _maximumCaptureDurationMs;
    private int _lastElementCount;
    private bool _lastSnapshotTruncated;

    public void RecordSignals(int count)
    {
        if (count <= 0)
        {
            return;
        }

        Interlocked.Add(ref _signalsReceived, count);
        if (count > 1)
        {
            Interlocked.Add(ref _signalsCoalesced, count - 1);
        }
    }

    public void RecordDroppedSignal() => Interlocked.Increment(ref _signalsDropped);

    public void RecordDroppedSignals(long count)
    {
        if (count > 0)
        {
            Interlocked.Add(ref _signalsDropped, count);
        }
    }

    public void RecordCaptureStarted() => Interlocked.Increment(ref _capturesAttempted);

    public void RecordCaptureSucceeded(double durationMs, int elementCount, bool truncated)
    {
        Interlocked.Increment(ref _capturesSucceeded);
        Interlocked.Exchange(ref _consecutiveFailures, 0);
        lock (_gate)
        {
            _lastCaptureDurationMs = durationMs;
            _totalCaptureDurationMs += durationMs;
            _maximumCaptureDurationMs = _maximumCaptureDurationMs is null
                ? durationMs
                : Math.Max(_maximumCaptureDurationMs.Value, durationMs);
            _lastElementCount = elementCount;
            _lastSnapshotTruncated = truncated;
        }
    }

    public int RecordCaptureFailure(double? durationMs = null)
    {
        Interlocked.Increment(ref _capturesFailed);
        var failures = Interlocked.Increment(ref _consecutiveFailures);
        if (durationMs is double value)
        {
            lock (_gate)
            {
                _lastCaptureDurationMs = value;
                _maximumCaptureDurationMs = _maximumCaptureDurationMs is null
                    ? value
                    : Math.Max(_maximumCaptureDurationMs.Value, value);
            }
        }

        return failures;
    }

    public int RecordCaptureTimeout(double durationMs)
    {
        Interlocked.Increment(ref _capturesTimedOut);
        var failures = Interlocked.Increment(ref _consecutiveFailures);
        lock (_gate)
        {
            _lastCaptureDurationMs = durationMs;
            _maximumCaptureDurationMs = _maximumCaptureDurationMs is null
                ? durationMs
                : Math.Max(_maximumCaptureDurationMs.Value, durationMs);
        }

        return failures;
    }

    public UiObservationMetrics Snapshot()
    {
        lock (_gate)
        {
            var succeeded = Interlocked.Read(ref _capturesSucceeded);
            return new UiObservationMetrics(
                Interlocked.Read(ref _signalsReceived),
                Interlocked.Read(ref _signalsCoalesced),
                Interlocked.Read(ref _signalsDropped),
                Interlocked.Read(ref _capturesAttempted),
                succeeded,
                Interlocked.Read(ref _capturesFailed),
                Interlocked.Read(ref _capturesTimedOut),
                Volatile.Read(ref _consecutiveFailures),
                _lastCaptureDurationMs,
                succeeded == 0 ? null : _totalCaptureDurationMs / succeeded,
                _maximumCaptureDurationMs,
                _lastElementCount,
                _lastSnapshotTruncated);
        }
    }
}
