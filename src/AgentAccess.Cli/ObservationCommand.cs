using System.Globalization;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Observation;
using AgentAccess.Provider.Supervisor;
using AgentAccess.State;

internal static class ObservationCommand
{
    public static async Task RunAsync(
        ObservationCliOptions options,
        ProviderSupervisor provider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(provider);
        var handle = await ResolveHandleAsync(provider, options);
        await using var manager = new UiObservationSessionManager(
            provider,
            provider,
            new PermissiveProviderProbe(provider),
            new SnapshotDiffer(),
            new UiObservationManagerOptions(
                MaximumSessions: 1,
                MaximumTerminalSessions: 2));
        var request = new UiObservationStartRequest(
            handle,
            DebounceMs: options.DebounceMs,
            CaptureTimeoutMs: options.CaptureTimeoutMs,
            JournalCapacity: options.JournalCapacity,
            SnapshotCapacity: options.SnapshotCapacity,
            SignalCapacity: options.SignalCapacity,
            MaxConsecutiveFailures: options.MaxConsecutiveFailures,
            SchemaVersion: AgentAccessObservationVersion.Schema);
        var status = await manager.StartAsync(request);
        Console.Error.WriteLine(
            $"Observation {status.SessionId} started through provider generation {provider.Health.Generation}. Press Ctrl+C to stop.");

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        var after = 0L;
        var json = AgentAccessJson.CreateOptions(
            writeIndented: !options.CompactJson);

        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var page = await manager.WaitForEventsAsync(
                    status.SessionId,
                    after,
                    limit: 200,
                    timeout: TimeSpan.FromSeconds(15),
                    cancellation.Token);
                if (page.CursorGap)
                {
                    Console.Error.WriteLine(
                        $"Observation cursor gap: earliest retained sequence is {page.EarliestAvailableSequence}.");
                }

                foreach (var item in page.Events)
                {
                    Console.WriteLine(JsonSerializer.Serialize(item, json));
                    after = item.Sequence;
                }

                var current = manager.GetStatus(status.SessionId);
                if (current is null
                    || current.IsTerminal
                    && (current.NewestRetainedEventSequence is not long latest
                        || after >= latest))
                {
                    if (current?.State is UiObservationSessionState.Faulted
                        or UiObservationSessionState.WindowLost)
                    {
                        Environment.ExitCode = 2;
                    }
                    break;
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
            // Ctrl+C is expected.
        }
        finally
        {
            Console.CancelKeyPress -= handler;
            await manager.StopAsync(
                status.SessionId,
                CancellationToken.None);
        }
    }

    public static void PrintUsage()
    {
        Console.WriteLine("Observation options:");
        Console.WriteLine("  --debounce-ms <25-5000>          Default 120");
        Console.WriteLine("  --capture-timeout-ms <100-60000> Default 5000");
        Console.WriteLine("  --journal-capacity <32-10000>     Default 512");
        Console.WriteLine("  --snapshot-capacity <2-500>       Default 20");
        Console.WriteLine("  --signal-capacity <8-10000>        Default 128");
        Console.WriteLine("  --max-failures <1-20>              Default 3");
        Console.WriteLine("  --max-depth <1-40>                 Default 12");
        Console.WriteLine("  --max-elements <10-10000>          Default 1200");
        Console.WriteLine("  --max-value-length <0-20000>       Default 4000");
        Console.WriteLine("  --compact");
    }

    private static async Task<long> ResolveHandleAsync(
        IUiWindowSource source,
        ObservationCliOptions options)
    {
        if (options.Handle is long handle)
        {
            return handle;
        }

        if (string.IsNullOrWhiteSpace(options.Title)
            && string.IsNullOrWhiteSpace(options.ProcessName))
        {
            throw new ArgumentException(
                "Continuous observation requires --handle, --title, or --process.");
        }

        var windows = await source.ListWindowsAsync();
        var matches = UiWindowSelector.Match(
            windows,
            options.Title,
            options.ProcessName);
        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                "No top-level window matched the observation selector.");
        }

        if (matches.Count > 1)
        {
            var candidates = string.Join(
                Environment.NewLine,
                matches.Take(10).Select(window =>
                    $"  {window.NativeWindowHandle}  {window.ProcessName ?? "unknown"}  {window.Title}"));
            throw new InvalidOperationException(
                $"The observation selector is ambiguous. Repeat with --handle:{Environment.NewLine}{candidates}");
        }

        return matches[0].NativeWindowHandle;
    }

    private sealed class PermissiveProviderProbe : IUiObservationWindowProbe
    {
        private readonly ProviderSupervisor _provider;

        public PermissiveProviderProbe(ProviderSupervisor provider) =>
            _provider = provider;

        public bool IsWindowAlive(long nativeWindowHandle) =>
            nativeWindowHandle > 0
            && _provider.Health.State is not ProviderSupervisorState.Faulted
                and not ProviderSupervisorState.Stopping;
    }
}

internal sealed record ObservationCliOptions(
    long? Handle,
    string? Title,
    string? ProcessName,
    int DebounceMs,
    int CaptureTimeoutMs,
    int JournalCapacity,
    int SnapshotCapacity,
    int SignalCapacity,
    int MaxConsecutiveFailures,
    int MaxDepth,
    int MaxElements,
    int MaxValueLength,
    bool CompactJson)
{
    public static ObservationCliOptions Parse(string[] args)
    {
        long? handle = null;
        string? title = null;
        string? process = null;
        var debounceMs = 120;
        var captureTimeoutMs = 5000;
        var journalCapacity = 512;
        var snapshotCapacity = 20;
        var signalCapacity = 128;
        var maxFailures = 3;
        var maxDepth = TargetSelector.DefaultMaxDepth;
        var maxElements = TargetSelector.DefaultMaxElements;
        var maxValueLength = TargetSelector.DefaultMaxValueLength;
        var compact = false;

        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            string Next()
            {
                if (index + 1 >= args.Length)
                {
                    throw new ArgumentException(
                        $"Missing value after {option}.");
                }
                return args[++index];
            }

            switch (option.ToLowerInvariant())
            {
                case "--handle":
                    handle = TargetSelector.ParseHandle(Next());
                    break;
                case "--title":
                    title = TargetSelector.RequireNonBlank(Next(), option);
                    break;
                case "--process":
                    process = TargetSelector.RequireNonBlank(Next(), option);
                    break;
                case "--debounce-ms":
                    debounceMs = TargetSelector.ParseBoundedInt(
                        Next(), option, 25, 5000);
                    break;
                case "--capture-timeout-ms":
                    captureTimeoutMs = TargetSelector.ParseBoundedInt(
                        Next(), option, 100, 60000);
                    break;
                case "--journal-capacity":
                    journalCapacity = TargetSelector.ParseBoundedInt(
                        Next(), option, 32, 10000);
                    break;
                case "--snapshot-capacity":
                    snapshotCapacity = TargetSelector.ParseBoundedInt(
                        Next(), option, 2, 500);
                    break;
                case "--signal-capacity":
                    signalCapacity = TargetSelector.ParseBoundedInt(
                        Next(), option, 8, 10000);
                    break;
                case "--max-failures":
                    maxFailures = TargetSelector.ParseBoundedInt(
                        Next(), option, 1, 20);
                    break;
                case "--max-depth":
                    maxDepth = TargetSelector.ParseBoundedInt(
                        Next(), option, 1, 40);
                    break;
                case "--max-elements":
                    maxElements = TargetSelector.ParseBoundedInt(
                        Next(), option, 10, 10000);
                    break;
                case "--max-value-length":
                    maxValueLength = TargetSelector.ParseBoundedInt(
                        Next(), option, 0, 20000);
                    break;
                case "--compact":
                    compact = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown observe option '{option}'.");
            }
        }

        if (handle is not null
            && (!string.IsNullOrWhiteSpace(title)
                || !string.IsNullOrWhiteSpace(process)))
        {
            throw new ArgumentException(
                "Use --handle alone, or --title/--process without --handle.");
        }

        return new ObservationCliOptions(
            handle,
            title,
            process,
            debounceMs,
            captureTimeoutMs,
            journalCapacity,
            snapshotCapacity,
            signalCapacity,
            maxFailures,
            maxDepth,
            maxElements,
            maxValueLength,
            compact);
    }
}
