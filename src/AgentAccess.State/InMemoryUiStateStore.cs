using AgentAccess.Core;

namespace AgentAccess.State;

public sealed class InMemoryUiStateStore : IUiStateStore
{
    private readonly object _gate = new();
    private readonly LinkedList<UiSnapshot> _recent = new();
    private readonly IUiSnapshotDiffer _differ;
    private readonly int _capacity;
    private UiSnapshot? _latest;
    private UiSnapshotDiff? _latestDiff;

    public InMemoryUiStateStore(IUiSnapshotDiffer differ, int capacity = 20)
    {
        _differ = differ ?? throw new ArgumentNullException(nameof(differ));
        _capacity = Math.Clamp(capacity, 2, 500);
    }

    public UiSnapshot? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    public UiSnapshotDiff? LatestDiff
    {
        get
        {
            lock (_gate)
            {
                return _latestDiff;
            }
        }
    }

    public IReadOnlyCollection<UiSnapshot> Recent
    {
        get
        {
            lock (_gate)
            {
                return _recent.ToArray();
            }
        }
    }

    public UiSnapshotDiff Add(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_gate)
        {
            var diff = _differ.Diff(_latest, snapshot);
            _latest = snapshot;
            _latestDiff = diff;
            _recent.AddFirst(snapshot);
            while (_recent.Count > _capacity)
            {
                _recent.RemoveLast();
            }

            return diff;
        }
    }

    public UiSnapshot? Get(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            return null;
        }

        lock (_gate)
        {
            return _recent.FirstOrDefault(snapshot =>
                string.Equals(snapshot.Id, snapshotId, StringComparison.Ordinal));
        }
    }
}
