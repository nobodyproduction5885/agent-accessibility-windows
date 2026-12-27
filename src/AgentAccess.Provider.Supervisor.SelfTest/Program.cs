using AgentAccess.Core;
using AgentAccess.Provider.Protocol;
using AgentAccess.Provider.Supervisor;

var tests = new (string Name, Func<Task> Run)[]
{
    ("restart budget bounded", RestartBudgetBoundedAsync),
    ("restart window prunes", RestartWindowAsync),
    ("restart backoff bounded", RestartBackoffAsync),
    ("restart backoff cannot overflow", RestartBackoffCannotOverflowAsync),
    ("worker missing rejected", MissingWorkerAsync),
    ("worker directory rejected", WorkerDirectoryAsync),
    ("worker filename rejected", WorkerFilenameAsync),
    ("worker path accepted", WorkerAcceptedAsync),
    ("invalid startup timeout", InvalidStartupAsync),
    ("invalid heartbeat", InvalidHeartbeatAsync),
    ("invalid frame size", InvalidFrameAsync),
    ("capture bounds validated", CaptureBoundsValidatedAsync),
    ("invalid capture bounds rejected", InvalidCaptureBoundsAsync),
    ("CLI capture bounds parsed", CliCaptureBoundsParsedAsync),
    ("CLI capture bounds rejected", CliCaptureBoundsRejectedAsync),
    ("invalid package identity rejected", InvalidPackageIdentityAsync),
    ("package identity failure is stable", PackageIdentityFailureStableAsync),
    ("package identity verifier exception is stable", PackageIdentityExceptionStableAsync),
    ("initial health stopped", InitialHealthAsync),
    ("registry initially empty", InitialRegistryAsync)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures.Add($"{test.Name}: {ex.Message}");
        Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

Console.WriteLine($"Provider supervisor self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    Environment.ExitCode = 1;
}

static Task RestartBudgetBoundedAsync()
{
    var budget = NewBudget(2);
    True(budget.TryConsume(DateTimeOffset.UnixEpoch, out _));
    True(budget.TryConsume(DateTimeOffset.UnixEpoch.AddSeconds(1), out _));
    False(budget.TryConsume(DateTimeOffset.UnixEpoch.AddSeconds(2), out _));
    Equal(0, budget.Remaining(DateTimeOffset.UnixEpoch.AddSeconds(2)));
    return Task.CompletedTask;
}

static Task RestartWindowAsync()
{
    var budget = NewBudget(1);
    True(budget.TryConsume(DateTimeOffset.UnixEpoch, out _));
    True(budget.TryConsume(DateTimeOffset.UnixEpoch.AddMinutes(2), out _));
    return Task.CompletedTask;
}

static Task RestartBackoffAsync()
{
    var budget = NewBudget(4);
    _ = budget.TryConsume(DateTimeOffset.UnixEpoch, out var first);
    _ = budget.TryConsume(DateTimeOffset.UnixEpoch.AddSeconds(1), out var second);
    _ = budget.TryConsume(DateTimeOffset.UnixEpoch.AddSeconds(2), out var third);
    Equal(TimeSpan.FromMilliseconds(10), first);
    Equal(TimeSpan.FromMilliseconds(20), second);
    Equal(TimeSpan.FromMilliseconds(25), third);
    return Task.CompletedTask;
}

static Task RestartBackoffCannotOverflowAsync()
{
    var maximumBackoff = TimeSpan.FromSeconds(30);
    var budget = new ProviderRestartBudget(
        maximumRestarts: 100,
        window: TimeSpan.FromMinutes(1),
        minimumBackoff: TimeSpan.FromMilliseconds(250),
        maximumBackoff);
    var now = DateTimeOffset.UnixEpoch;
    var observed = TimeSpan.Zero;
    for (var index = 0; index < 100; index++)
    {
        True(budget.TryConsume(now, out observed));
        True(observed <= maximumBackoff);
    }

    Equal(maximumBackoff, observed);
    False(budget.TryConsume(now, out _));
    return Task.CompletedTask;
}

static Task MissingWorkerAsync()
{
    Throws<FileNotFoundException>(() =>
        ProviderWorkerLocator.Validate(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe"),
            false));
    return Task.CompletedTask;
}

static Task WorkerDirectoryAsync()
{
    var root = TempDirectory();
    try
    {
        Throws<InvalidOperationException>(() =>
            ProviderWorkerLocator.Validate(root, false));
    }
    finally
    {
        Directory.Delete(root, true);
    }

    return Task.CompletedTask;
}

static Task WorkerFilenameAsync()
{
    var root = TempDirectory();
    var file = Path.Combine(root, "wrong.exe");
    File.WriteAllBytes(file, [0]);
    try
    {
        Throws<InvalidOperationException>(() =>
            ProviderWorkerLocator.Validate(file, false));
    }
    finally
    {
        Directory.Delete(root, true);
    }

    return Task.CompletedTask;
}

static Task WorkerAcceptedAsync()
{
    var root = TempDirectory();
    var file = Path.Combine(root, ProviderWorkerLocator.WorkerFileName);
    File.WriteAllBytes(file, [0]);
    try
    {
        Equal(Path.GetFullPath(file),
            ProviderWorkerLocator.Validate(file, false));
    }
    finally
    {
        Directory.Delete(root, true);
    }

    return Task.CompletedTask;
}

static Task InvalidStartupAsync()
{
    using var fixture = WorkerFixture.Create();
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with
        {
            StartupTimeout = TimeSpan.FromMilliseconds(10)
        }).Validate());
    return Task.CompletedTask;
}

static Task InvalidHeartbeatAsync()
{
    using var fixture = WorkerFixture.Create();
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with
        {
            HeartbeatTimeout = fixture.Options.HeartbeatInterval
        }).Validate());
    return Task.CompletedTask;
}

static Task InvalidFrameAsync()
{
    using var fixture = WorkerFixture.Create();
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { MaximumFrameBytes = 12 }).Validate());
    return Task.CompletedTask;
}

static Task CaptureBoundsValidatedAsync()
{
    using var fixture = WorkerFixture.Create();
    var defaults = fixture.Options.Validate();
    Equal(ProviderProtocolConstants.DefaultCaptureMaxDepth, defaults.CaptureMaxDepth);
    Equal(ProviderProtocolConstants.DefaultCaptureMaxElements, defaults.CaptureMaxElements);
    Equal(ProviderProtocolConstants.DefaultCaptureMaxValueLength, defaults.CaptureMaxValueLength);

    var edges = (fixture.Options with
    {
        CaptureMaxDepth = ProviderProtocolConstants.MaximumCaptureMaxDepth,
        CaptureMaxElements = ProviderProtocolConstants.MaximumCaptureMaxElements,
        CaptureMaxValueLength = ProviderProtocolConstants.MinimumCaptureMaxValueLength
    }).Validate();
    Equal(ProviderProtocolConstants.MaximumCaptureMaxDepth, edges.CaptureMaxDepth);
    Equal(ProviderProtocolConstants.MaximumCaptureMaxElements, edges.CaptureMaxElements);
    Equal(ProviderProtocolConstants.MinimumCaptureMaxValueLength, edges.CaptureMaxValueLength);
    return Task.CompletedTask;
}

static Task InvalidCaptureBoundsAsync()
{
    using var fixture = WorkerFixture.Create();
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { CaptureMaxDepth = 0 }).Validate());
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { CaptureMaxDepth = 41 }).Validate());
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { CaptureMaxElements = 9 }).Validate());
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { CaptureMaxElements = 10_001 }).Validate());
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { CaptureMaxValueLength = -1 }).Validate());
    Throws<ArgumentOutOfRangeException>(() =>
        (fixture.Options with { CaptureMaxValueLength = 20_001 }).Validate());
    return Task.CompletedTask;
}

static Task CliCaptureBoundsParsedAsync()
{
    var capture = TargetSelector.Parse(
    [
        "--max-depth", "3",
        "--max-elements", "25",
        "--max-value-length", "7"
    ]);
    Equal(3, capture.MaxDepth);
    Equal(25, capture.MaxElements);
    Equal(7, capture.MaxValueLength);

    var observation = ObservationCliOptions.Parse(
    [
        "--handle", "42",
        "--max-depth", "4",
        "--max-elements", "30",
        "--max-value-length", "8"
    ]);
    Equal(4, observation.MaxDepth);
    Equal(30, observation.MaxElements);
    Equal(8, observation.MaxValueLength);
    return Task.CompletedTask;
}

static Task CliCaptureBoundsRejectedAsync()
{
    Throws<ArgumentOutOfRangeException>(() =>
        TargetSelector.Parse(["--max-depth", "0"]));
    Throws<ArgumentOutOfRangeException>(() =>
        TargetSelector.Parse(["--max-elements", "10001"]));
    Throws<ArgumentOutOfRangeException>(() =>
        TargetSelector.Parse(["--max-value-length", "-1"]));
    Throws<ArgumentOutOfRangeException>(() =>
        ObservationCliOptions.Parse(["--max-depth", "41"]));
    Throws<ArgumentOutOfRangeException>(() =>
        ObservationCliOptions.Parse(["--max-elements", "9"]));
    Throws<ArgumentOutOfRangeException>(() =>
        ObservationCliOptions.Parse(["--max-value-length", "20001"]));
    return Task.CompletedTask;
}

static Task InvalidPackageIdentityAsync()
{
    using var fixture = WorkerFixture.Create();
    var result = new ProviderFilePackageIdentityVerifier().Verify(
        fixture.Options.WorkerExecutablePath);
    False(result.Verified);
    Equal("PROVIDER_PACKAGE_IDENTITY_INVALID", result.FailureCode);
    return Task.CompletedTask;
}

static async Task PackageIdentityFailureStableAsync()
{
    using var fixture = WorkerFixture.Create();
    await using var supervisor = new ProviderSupervisor(
        fixture.Options,
        new RejectingPackageIdentityVerifier());
    await ProviderThrowsAsync(
        "PROVIDER_PACKAGE_IDENTITY_INVALID",
        () => supervisor.ListWindowsAsync());
    var first = supervisor.Health;
    Equal(ProviderSupervisorState.Faulted, first.State);
    Equal(0L, first.Generation);
    Equal(0, first.RestartCount);
    Equal(fixture.Options.MaximumRestarts, first.RestartBudgetRemaining);
    False(first.PackageIdentityVerified);

    await ProviderThrowsAsync(
        "PROVIDER_PACKAGE_IDENTITY_INVALID",
        () => supervisor.ListWindowsAsync());
    Equal(0L, supervisor.Health.Generation);
    Equal(0, supervisor.Health.RestartCount);
}

static async Task PackageIdentityExceptionStableAsync()
{
    using var fixture = WorkerFixture.Create();
    await using var supervisor = new ProviderSupervisor(
        fixture.Options,
        new ThrowingPackageIdentityVerifier());
    await ProviderThrowsAsync(
        "PROVIDER_PACKAGE_IDENTITY_INVALID",
        () => supervisor.ListWindowsAsync());
    var health = supervisor.Health;
    Equal(ProviderSupervisorState.Faulted, health.State);
    Equal(0L, health.Generation);
    Equal(0, health.RestartCount);
    Equal(fixture.Options.MaximumRestarts, health.RestartBudgetRemaining);
    False(health.PackageIdentityVerified);
}

static async Task InitialHealthAsync()
{
    using var fixture = WorkerFixture.Create();
    await using var supervisor = new ProviderSupervisor(fixture.Options);
    Equal(ProviderSupervisorState.Stopped, supervisor.Health.State);
    Equal(0L, supervisor.Health.Generation);
}

static async Task InitialRegistryAsync()
{
    using var fixture = WorkerFixture.Create();
    await using var supervisor = new ProviderSupervisor(fixture.Options);
    Equal<string?>(null, supervisor.CurrentSnapshotId);
    Equal(0, supervisor.Count);
}

static ProviderRestartBudget NewBudget(int maximum) =>
    new(
        maximum,
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(25));

static string TempDirectory()
{
    var path = Path.Combine(
        Path.GetTempPath(),
        "agentaccess-provider-selftest-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(path);
    return path;
}

static void True(bool value)
{
    if (!value) throw new InvalidOperationException("Expected true.");
}

static void False(bool value)
{
    if (value) throw new InvalidOperationException("Expected false.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}

static void Throws<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(
        $"Expected {typeof(TException).Name}.");
}

static async Task ProviderThrowsAsync(
    string expectedCode,
    Func<Task> action)
{
    try
    {
        await action();
    }
    catch (ProviderProtocolException ex)
    {
        Equal(expectedCode, ex.ErrorCode);
        return;
    }

    throw new InvalidOperationException(
        $"Expected provider failure '{expectedCode}'.");
}

internal sealed class RejectingPackageIdentityVerifier :
    IProviderPackageIdentityVerifier
{
    public ProviderPackageIdentityVerification Verify(
        string workerExecutablePath)
    {
        _ = workerExecutablePath;
        return new ProviderPackageIdentityVerification(
            false,
            "PROVIDER_PACKAGE_IDENTITY_INVALID");
    }
}

internal sealed class ThrowingPackageIdentityVerifier :
    IProviderPackageIdentityVerifier
{
    public ProviderPackageIdentityVerification Verify(
        string workerExecutablePath)
    {
        _ = workerExecutablePath;
        throw new InvalidOperationException(
            "Synthetic identity verifier failure.");
    }
}

internal sealed class WorkerFixture : IDisposable
{
    private WorkerFixture(string root, ProviderSupervisorOptions options)
    {
        Root = root;
        Options = options;
    }

    public string Root { get; }
    public ProviderSupervisorOptions Options { get; }

    public static WorkerFixture Create()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "agentaccess-provider-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var worker = Path.Combine(
            root,
            ProviderWorkerLocator.WorkerFileName);
        File.WriteAllBytes(worker, [0]);
        return new WorkerFixture(
            root,
            new ProviderSupervisorOptions(
                worker,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(250),
                TimeSpan.FromSeconds(2),
                ProviderProtocolConstants.DefaultMaxFrameBytes,
                3,
                TimeSpan.FromMinutes(1),
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromMilliseconds(100)).Validate());
    }

    public void Dispose() => Directory.Delete(Root, true);
}
