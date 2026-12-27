using System.Globalization;
using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Provider.Supervisor;
using AgentAccess.State;

var command = args.FirstOrDefault()?.Trim().ToLowerInvariant() ?? "tree";
if (command is "help" or "--help" or "-h")
{
    PrintUsage();
    return;
}

if (command is "version" or "--version")
{
    Console.WriteLine(AgentAccessVersion.Product);
    return;
}

try
{
    if (command == "observe")
    {
        var observationOptions = ObservationCliOptions.Parse(
            args.Skip(1).ToArray());
        await using var observationProvider = CreateProvider(
            observationOptions.MaxDepth,
            observationOptions.MaxElements,
            observationOptions.MaxValueLength);
        await ObservationCommand.RunAsync(
            observationOptions,
            observationProvider);
        return;
    }

    if (command == "health")
    {
        EnsureNoArguments(args.Skip(1).ToArray(), "health");
        await using var healthProvider = CreateProvider(
            TargetSelector.DefaultMaxDepth,
            TargetSelector.DefaultMaxElements,
            TargetSelector.DefaultMaxValueLength);
        Console.WriteLine(JsonSerializer.Serialize(
            healthProvider.Health,
            AgentAccessJson.CreateOptions(writeIndented: true)));
        return;
    }

    var selector = TargetSelector.Parse(args.Skip(1).ToArray());
    if (command == "windows")
    {
        EnsureWindowListOptions(selector);
    }

    await using var provider = CreateProvider(
        selector.MaxDepth,
        selector.MaxElements,
        selector.MaxValueLength);
    var differ = new SnapshotDiffer();
    var json = AgentAccessJson.CreateOptions(
        writeIndented: !selector.CompactJson);

    if (command == "windows")
    {
        Console.WriteLine(JsonSerializer.Serialize(
            await provider.ListWindowsAsync(),
            json));
        return;
    }

    if (selector.DelayMs > 0)
    {
        Console.Error.WriteLine(
            $"Waiting {selector.DelayMs} ms before isolated capture...");
        await Task.Delay(selector.DelayMs);
    }

    var explicitHandle = await ResolveExplicitHandleAsync(
        provider,
        selector);
    switch (command)
    {
        case "snapshot":
        case "json":
            Console.WriteLine(JsonSerializer.Serialize(
                await CaptureAsync(provider, explicitHandle),
                json));
            break;
        case "tree":
            Console.Write(TreeFormatter.Format(
                await CaptureAsync(provider, explicitHandle)));
            break;
        case "watch":
            await WatchAsync(
                provider,
                differ,
                selector,
                explicitHandle,
                json);
            break;
        default:
            throw new ArgumentException(
                $"Unknown command '{command}'. Run 'AgentAccess.Cli help'.");
    }
}
catch (OperationCanceledException)
{
    // Ctrl+C is a normal watch/observe exit.
}
catch (Exception ex)
{
    Console.Error.WriteLine(
        $"AgentAccess error: {SafeMessage(ex)}");
    Environment.ExitCode = 1;
}

static async Task WatchAsync(
    IUiWindowSource source,
    IUiSnapshotDiffer differ,
    TargetSelector selector,
    long? explicitHandle,
    JsonSerializerOptions json)
{
    UiSnapshot? previous = null;
    Console.Error.WriteLine(
        $"Watching through the isolated provider every {selector.IntervalMs} ms. Press Ctrl+C to stop.");
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += handler;
    try
    {
        while (!cancellation.IsCancellationRequested)
        {
            var current = await CaptureAsync(
                source,
                explicitHandle,
                cancellation.Token);
            var diff = differ.Diff(previous, current);
            if (previous is null || diff.HasChanges)
            {
                Console.WriteLine(JsonSerializer.Serialize(diff, json));
            }

            previous = current;
            await Task.Delay(
                selector.IntervalMs,
                cancellation.Token);
        }
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}

static async Task<long?> ResolveExplicitHandleAsync(
    IUiWindowSource source,
    TargetSelector selector)
{
    if (selector.Handle is not null)
    {
        return selector.Handle;
    }

    if (string.IsNullOrWhiteSpace(selector.Title)
        && string.IsNullOrWhiteSpace(selector.ProcessName))
    {
        return null;
    }

    var windows = await source.ListWindowsAsync();
    var matches = UiWindowSelector.Match(
        windows,
        selector.Title,
        selector.ProcessName);
    if (matches.Count == 0)
    {
        throw new InvalidOperationException(
            "No top-level window matched. Run 'windows' to inspect candidates.");
    }

    if (matches.Count > 1)
    {
        var candidates = string.Join(
            Environment.NewLine,
            matches.Take(10).Select(window =>
                $"  {window.NativeWindowHandle}  {window.ProcessName ?? "unknown"}  {window.Title}"));
        throw new InvalidOperationException(
            $"The selector is ambiguous. Repeat with --handle:{Environment.NewLine}{candidates}");
    }

    return matches[0].NativeWindowHandle;
}

static Task<UiSnapshot> CaptureAsync(
    IUiWindowSource source,
    long? explicitHandle,
    CancellationToken cancellationToken = default) =>
    explicitHandle is long handle
        ? source.CaptureWindowAsync(handle, cancellationToken)
        : source.CaptureActiveWindowAsync(cancellationToken);

static ProviderSupervisor CreateProvider(
    int maxDepth,
    int maxElements,
    int maxValueLength) =>
    new(ProviderSupervisorOptions.FromApplicationBaseDirectory() with
    {
        CaptureMaxDepth = maxDepth,
        CaptureMaxElements = maxElements,
        CaptureMaxValueLength = maxValueLength
    });

static void EnsureWindowListOptions(TargetSelector selector)
{
    if (selector.Handle is not null
        || !string.IsNullOrWhiteSpace(selector.Title)
        || !string.IsNullOrWhiteSpace(selector.ProcessName)
        || selector.DelayMs != 0
        || selector.IntervalMs != TargetSelector.DefaultIntervalMs
        || selector.MaxDepth != TargetSelector.DefaultMaxDepth
        || selector.MaxElements != TargetSelector.DefaultMaxElements
        || selector.MaxValueLength != TargetSelector.DefaultMaxValueLength)
    {
        throw new ArgumentException(
            "The 'windows' command does not accept target, delay, interval, or capture options.");
    }
}

static void EnsureNoArguments(string[] values, string command)
{
    if (values.Length != 0)
    {
        throw new ArgumentException(
            $"The '{command}' command does not accept options.");
    }
}

static string SafeMessage(Exception exception) =>
    exception is TimeoutException
        ? "The isolated provider exceeded its bounded deadline."
        : exception.Message.Length <= 300
            ? exception.Message
            : exception.Message[..300];

static void PrintUsage()
{
    Console.WriteLine("AgentAccess.Cli - inspect Windows accessibility through the isolated provider");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  AgentAccess.Cli windows [--compact]");
    Console.WriteLine("  AgentAccess.Cli tree|snapshot|watch [target] [options]");
    Console.WriteLine("  AgentAccess.Cli observe [target] [observation options]");
    Console.WriteLine("  AgentAccess.Cli health");
    Console.WriteLine("  AgentAccess.Cli version");
    Console.WriteLine();
    Console.WriteLine("Target:");
    Console.WriteLine("  --handle <decimal|0xhex>");
    Console.WriteLine("  --title <text>");
    Console.WriteLine("  --process <name>");
    Console.WriteLine("  (no target) active non-self window");
    Console.WriteLine();
    Console.WriteLine("Capture options:");
    Console.WriteLine("  --max-depth <1-40>           Default 12");
    Console.WriteLine("  --max-elements <10-10000>    Default 1200");
    Console.WriteLine("  --max-value-length <0-20000> Default 4000");
    Console.WriteLine("  --delay-ms <0-60000>");
    Console.WriteLine("  --interval-ms <100-60000>");
    Console.WriteLine("  --compact");
    Console.WriteLine();
    ObservationCommand.PrintUsage();
}

internal sealed record TargetSelector(
    long? Handle,
    string? Title,
    string? ProcessName,
    int DelayMs,
    int IntervalMs,
    int MaxDepth,
    int MaxElements,
    int MaxValueLength,
    bool CompactJson)
{
    public const int DefaultIntervalMs = 750;
    public const int DefaultMaxDepth = 12;
    public const int DefaultMaxElements = 1200;
    public const int DefaultMaxValueLength = 4000;

    public static TargetSelector Parse(string[] args)
    {
        long? handle = null;
        string? title = null;
        string? process = null;
        var delay = 0;
        var interval = DefaultIntervalMs;
        var maxDepth = DefaultMaxDepth;
        var maxElements = DefaultMaxElements;
        var maxValueLength = DefaultMaxValueLength;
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
                    handle = ParseHandle(Next());
                    break;
                case "--title":
                    title = RequireNonBlank(Next(), option);
                    break;
                case "--process":
                    process = RequireNonBlank(Next(), option);
                    break;
                case "--delay-ms":
                    delay = ParseBoundedInt(Next(), option, 0, 60000);
                    break;
                case "--interval-ms":
                    interval = ParseBoundedInt(Next(), option, 100, 60000);
                    break;
                case "--max-depth":
                    maxDepth = ParseBoundedInt(Next(), option, 1, 40);
                    break;
                case "--max-elements":
                    maxElements = ParseBoundedInt(Next(), option, 10, 10000);
                    break;
                case "--max-value-length":
                    maxValueLength = ParseBoundedInt(Next(), option, 0, 20000);
                    break;
                case "--compact":
                    compact = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown option '{option}'.");
            }
        }

        if (handle is not null
            && (!string.IsNullOrWhiteSpace(title)
                || !string.IsNullOrWhiteSpace(process)))
        {
            throw new ArgumentException(
                "Use --handle alone, or --title/--process without --handle.");
        }

        return new TargetSelector(
            handle,
            title,
            process,
            delay,
            interval,
            maxDepth,
            maxElements,
            maxValueLength,
            compact);
    }

    internal static long ParseHandle(string value)
    {
        long handle;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(
                    value.AsSpan(2),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out handle))
            {
                throw new ArgumentException(
                    $"Invalid hexadecimal handle '{value}'.");
            }
        }
        else if (!long.TryParse(
                     value,
                     NumberStyles.Integer,
                     CultureInfo.InvariantCulture,
                     out handle))
        {
            throw new ArgumentException(
                $"Invalid decimal handle '{value}'.");
        }

        return handle > 0
            ? handle
            : throw new ArgumentOutOfRangeException(
                nameof(value),
                "Window handle must be positive.");
    }

    internal static int ParseBoundedInt(
        string value,
        string option,
        int minimum,
        int maximum)
    {
        if (!int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed)
            || parsed < minimum
            || parsed > maximum)
        {
            throw new ArgumentOutOfRangeException(
                option,
                $"{option} must be from {minimum} through {maximum}.");
        }

        return parsed;
    }

    internal static string RequireNonBlank(
        string value,
        string option) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException($"{option} cannot be blank.")
            : value;
}
