using System.Diagnostics;
using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.Evaluation.Matrix;
using AgentAccess.Evaluation.Matrix.Windows;

var failures = new List<string>();
await Run("matrix evaluation is bound to activated window", ExactActivatedWindowAsync);
await Run("shared-host cleanup preserves concurrent unrelated window", SharedConcurrentWindowAsync);
await Run("owned process termination settlement is bounded", BoundedTerminationAsync);
await Run("matrix fixed activation catalog", FixedActivationCatalogAsync);
await Run("matrix owns only launched targets", OwnedTargetCleanupAsync);
await Run("matrix preserves preexisting targets", PreexistingTargetAsync);
await Run("matrix three-attempt SampleTarget", ThreeAttemptSampleTargetAsync);
await Run("matrix read-only application matrix", ReadOnlyMatrixAsync);
await Run("matrix zero runtime residue", ZeroRuntimeResidueAsync);
Console.WriteLine(
    $"Matrix Windows self-tests: {9 - failures.Count}/9 passed");
return failures.Count == 0 ? 0 : 1;

async Task Run(string name, Func<Task> test)
{
    try
    {
        await test();
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        failures.Add(name);
        Console.Error.WriteLine("FAIL " + name + ": " + SafeCode(ex));
    }
}

static async Task ExactActivatedWindowAsync()
{
    var activation = await new FixedMatrixTargetActivator().ActivateAsync(MatrixApplicationTarget.SampleTarget);
    var session = activation.Session ?? throw new InvalidOperationException("EXACT_ACTIVATION_FAILED");
    Process? concurrent = null;
    try
    {
        var selected = session.TargetBinding;
        selected.Validate();
        concurrent = StartSampleTarget();
        await WaitForAsync(() => concurrent.MainWindowHandle != 0, 15_000);
        Require(concurrent.MainWindowHandle != selected.Handle, "EXACT_DIFFERENT_WINDOW");
        selected.Validate();
        var plan = new MatrixPlan(AgentAccessMatrixVersion.Schema, "exact-native", new string('a', 40), null,
            AgentAccessEvaluationVersion.Schema, DefaultEvaluationWeights.Create().ProfileId,
            AgentAccessMatrixVersion.RecipeCatalog, DefaultMatrixSufficiencyProfile.ProfileId, DateTimeOffset.UtcNow,
            [new MatrixApplicationPlan("sample-target-v1", "sample-target", 0, 1, 1)]);
        // The same delegate signature used by the protected CLI carries this capability.
        MatrixAttemptEvaluator evaluate = (recipe, binding, _, _) =>
        {
            binding.Validate();
            Require(ReferenceEquals(binding, selected), "EXACT_BINDING_REPLACED");
            Require(binding.Handle != concurrent.MainWindowHandle, "EXACT_ALIAS_REDISCOVERED");
            return Task.FromResult(Evaluation(recipe.ApplicationAlias));
        };
        var activations = 0;
        var orchestrator = new MatrixRunOrchestrator((target, _) =>
        {
            Require(target == MatrixApplicationTarget.SampleTarget && ++activations == 1, "EXACT_ACTIVATION_REPEATED");
            return Task.FromResult(activation);
        });
        _ = await orchestrator.RunAsync("exact-run", plan, DefaultMatrixSufficiencyProfile.Create(),
            DefaultEvaluationWeights.Create(), [], evaluate);
        Require(activations == 1, "EXACT_ACTIVATION_NOT_USED");
        var serializationRejected = false;
        try { _ = EvaluationJson.Serialize(selected); }
        catch (System.Text.Json.JsonException) { serializationRejected = true; }
        Require(serializationRejected, "EXACT_BINDING_SERIALIZED");
        Require(await session.CleanupAsync(), "EXACT_TARGET_CLEANUP");
        Require(!concurrent.HasExited && concurrent.MainWindowHandle != 0, "EXACT_UNRELATED_TERMINATED");
        Require(!selected.IsCurrent, "EXACT_DISAPPEARED_TARGET_ACCEPTED");
        _ = plan;
    }
    finally
    {
        await session.CleanupAsync();
        if (concurrent is not null) { StopFixture(concurrent); concurrent.Dispose(); }
    }
}

static async Task SharedConcurrentWindowAsync()
{
    using var lifetime = new WindowLifetimeMonitor();
    var identity = Guid.NewGuid().ToString("N");
    using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\AgentAccess.Matrix.Fixture." + identity);
    var start = new ProcessStartInfo { FileName = ResolveSampleTarget(), UseShellExecute = false };
    start.ArgumentList.Add("--matrix-shared-fixture");
    start.ArgumentList.Add(identity);
    using var fixture = Process.Start(start) ?? throw new InvalidOperationException("SHARED_FIXTURE_START");
    try
    {
        await WaitForAsync(() => fixture.MainWindowHandle != 0, 15_000);
        var owned = fixture.MainWindowHandle;
        var correlation = SharedWindowCorrelation.ForSampleFixture(owned, fixture.Id);
        var binding = new ExactTargetBinding(owned, MatrixApplicationTarget.SampleTarget, lifetime, correlation);
        signal.Set();
        await WaitForAsync(() => NativeMatrixFixture.Windows(fixture.Id).Count == 2, 15_000);
        var unrelated = NativeMatrixFixture.Windows(fixture.Id).Single(handle => handle != owned);
        Require(await FixedMatrixTargetActivator.CleanupCorrelatedWindowAsync(binding, 5_000), "SHARED_OWNED_CLOSE_FAILED");
        Require(!fixture.HasExited && NativeMatrixFixture.Windows(fixture.Id).Contains(unrelated), "SHARED_UNRELATED_CLOSED");
        Require(!binding.IsCurrent, "SHARED_OLD_BINDING_REUSED");
        foreach (var target in new[] { MatrixApplicationTarget.FileExplorer, MatrixApplicationTarget.WindowsSettings, MatrixApplicationTarget.Calculator })
        {
            Require(!SharedWindowCorrelation.CanActivate(target), "SHARED_CORRELATION_GUESSED");
            var blocked = await new FixedMatrixTargetActivator().ActivateAsync(target);
            Require(!blocked.Activated && blocked.Session is null && blocked.CleanupSucceeded
                && blocked.Failures.Contains(MatrixFailureCode.EnvironmentBlocked), "SHARED_UNPROVEN_ACTIVATION");
            Require(NativeMatrixFixture.Windows(fixture.Id).Contains(unrelated), "SHARED_BLOCKED_TOUCHED_WINDOW");
        }
    }
    finally { StopFixture(fixture); }
}

static async Task BoundedTerminationAsync()
{
    var timer = Stopwatch.StartNew();
    var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Require(!await FixedMatrixTargetActivator.WaitForTerminationAsync(_ => never.Task, 100), "UNBOUNDED_SETTLEMENT_ACCEPTED");
    Require(timer.Elapsed < TimeSpan.FromSeconds(2), "SETTLEMENT_DEADLINE_EXCEEDED");
    using var process = StartSampleTarget();
    try
    {
        await WaitForAsync(() => process.MainWindowHandle != 0, 15_000);
        Require(await FixedMatrixTargetActivator.SettleAfterKillAsync(process, 5_000), "FORCED_SETTLEMENT_FAILED");
        Require(process.HasExited, "FORCED_PROCESS_REMAINS");
    }
    finally { StopFixture(process); }
}

static Task FixedActivationCatalogAsync()
{
    var recipes = FixedMatrixRecipeCatalog.Create();
    MatrixValidators.ValidateRecipeCatalog(recipes);
    Require(recipes.Count == 8, "CATALOG_COUNT");
    Require(recipes.Count(value => value.AllowMutation) == 1,
        "MUTATION_COUNT");
    Require(recipes.Single(value => value.AllowMutation).Target
        == MatrixApplicationTarget.SampleTarget, "MUTATION_TARGET");
    var method = typeof(FixedMatrixTargetActivator).GetMethod("ActivateAsync")
        ?? throw new InvalidOperationException("ACTIVATION_API_MISSING");
    var parameters = method.GetParameters();
    Require(parameters.Length == 2, "ACTIVATION_API_SHAPE");
    Require(parameters[0].ParameterType == typeof(MatrixApplicationTarget),
        "ACTIVATION_API_TARGET");
    Require(parameters[1].ParameterType == typeof(CancellationToken),
        "ACTIVATION_API_CANCELLATION");
    var settings = recipes.Single(value =>
        value.Target == MatrixApplicationTarget.WindowsSettings);
    Require(settings.ShutdownTimeoutMs == 20_000,
        "SETTINGS_BOUNDED_SETTLEMENT");
    return Task.CompletedTask;
}

static async Task OwnedTargetCleanupAsync()
{
    var baseline = CountSampleTargets();
    var recipe = FixedMatrixRecipeCatalog.GetByAlias("sample-target");
    var outcome = await new FixedMatrixTargetActivator().ActivateAsync(recipe.Target);
    Require(outcome.Activated && outcome.Session is not null,
        "OWNED_ACTIVATION_FAILED");
    var session = outcome.Session
        ?? throw new InvalidOperationException("OWNED_SESSION_MISSING");
    Require(session.OwnsTarget, "OWNERSHIP_NOT_PROVEN");
    Require(await session.CleanupAsync(), "OWNED_CLEANUP_FAILED");
    await WaitForAsync(() => CountSampleTargets() == baseline, 10_000);
}

static async Task PreexistingTargetAsync()
{
    using var fixture = StartSampleTarget();
    try
    {
        await WaitForAsync(() => fixture.MainWindowHandle != nint.Zero, 15_000);
        var recipe = FixedMatrixRecipeCatalog.GetByAlias("sample-target");
        var outcome = await new FixedMatrixTargetActivator().ActivateAsync(recipe.Target);
        Require(!outcome.Activated, "PREEXISTING_ACTIVATED");
        Require(outcome.Failures.Contains(
            MatrixFailureCode.ExistingTargetForbidden),
            "PREEXISTING_FAILURE_CODE");
        Require(!fixture.HasExited, "PREEXISTING_TERMINATED");
    }
    finally
    {
        StopFixture(fixture);
    }
}

static async Task ThreeAttemptSampleTargetAsync()
{
    var plan = new MatrixPlan(
        AgentAccessMatrixVersion.Schema,
        "matrix-windows-native",
        new string('a', 40),
        null,
        AgentAccessEvaluationVersion.Schema,
        DefaultEvaluationWeights.Create().ProfileId,
        AgentAccessMatrixVersion.RecipeCatalog,
        DefaultMatrixSufficiencyProfile.ProfileId,
        DateTimeOffset.UtcNow,
        [new MatrixApplicationPlan(
            "sample-target-v1",
            "sample-target",
            WarmupAttempts: 1,
            MeasuredAttempts: 3,
            MaximumAttempts: 3,
            PerAttemptTimeoutMs: 30_000)]);
    var result = await new MatrixRunOrchestrator().RunAsync(
        "matrix-windows-native-run",
        plan,
        DefaultMatrixSufficiencyProfile.Create(),
        DefaultEvaluationWeights.Create(),
        [],
        (recipe, targetBinding, runId, cancellationToken) =>
        {
            _ = runId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Evaluation(recipe.ApplicationAlias));
        });
    var application = result.Summary.Applications.Single();
    Require(application.WarmupAttempts == 1, "WARMUP_COUNT");
    Require(application.MeasuredAttempts == 3, "MEASURED_COUNT");
    Require(application.EvaluatedAttempts == 3, "EVALUATED_COUNT");
    Require(application.Sufficiency == MatrixEvidenceSufficiency.Sufficient,
        "SUFFICIENCY");
    var ledger = MatrixAttemptIntegrity.CreateLedger(
        result.Summary.MatrixRunId,
        plan,
        DefaultMatrixSufficiencyProfile.Create(),
        result.Attempts);
    MatrixAttemptIntegrity.ValidateLedger(ledger, plan, DefaultMatrixSufficiencyProfile.Create());
}

static async Task ReadOnlyMatrixAsync()
{
    var activator = new FixedMatrixTargetActivator();
    foreach (var recipe in FixedMatrixRecipeCatalog.Create()
        .Where(value => !value.AllowMutation))
    {
        var outcome = await activator.ActivateAsync(recipe.Target);
        if (outcome.Session is not null)
        {
            Require(await outcome.Session.CleanupAsync(),
                "READ_ONLY_CLEANUP_FAILED_" + recipe.ApplicationAlias);
        }
        Require(!recipe.AllowMutation, "READ_ONLY_MUTATION");
    }
}

static async Task ZeroRuntimeResidueAsync()
{
    await WaitForAsync(() => CountSampleTargets() == 0, 10_000);
    var residue = Directory.GetDirectories(
        Path.GetTempPath(),
        "agentaccess-matrix-*",
        SearchOption.TopDirectoryOnly);
    Require(residue.Length == 0, "TEMP_RESIDUE");
}

static MatrixAttemptEvaluation Evaluation(string alias)
{
    var profile = DefaultEvaluationWeights.Create();
    var dimensions = profile.Dimensions
        .OrderBy(value => value.Dimension)
        .Select(value => new DimensionScorecard(
            value.Dimension,
            EvaluationStatus.Evaluated,
            90,
            100,
            70,
            value.Weight,
            100,
            90,
            "MATRIX_NATIVE_EVIDENCE"))
        .ToArray();
    var application = new ApplicationScorecard(
        AgentAccessEvaluationVersion.Schema,
        profile.ProfileId,
        alias,
        new string('b', 64),
        EvaluationCollectionStatus.Evaluated,
        "native-test",
        "windows-interactive",
        [],
        EvaluationStatus.Evaluated,
        90,
        100,
        70,
        false,
        [alias + "-scenario"],
        dimensions,
        []);
    var recommendation = new AdapterRecommendation(
        EvaluationValidators.HashIdentity(
            alias,
            AdapterRecommendationKind.None,
            string.Empty),
        alias,
        AdapterRecommendationKind.None,
        0,
        null,
        false,
        []);
    return new MatrixAttemptEvaluation(application, recommendation);
}

static Process StartSampleTarget()
{
    var path = ResolveSampleTarget();
    return Process.Start(new ProcessStartInfo
    {
        FileName = path,
        UseShellExecute = false
    }) ?? throw new InvalidOperationException("FIXTURE_START_FAILED");
}

static string ResolveSampleTarget()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(
            directory.FullName,
            "src",
            "AgentAccess.SampleTarget",
            "bin",
            "Release",
            "net10.0-windows",
            "AgentAccess.SampleTarget.exe");
        if (File.Exists(candidate)) return candidate;
        directory = directory.Parent;
    }
    throw new InvalidOperationException("SAMPLE_TARGET_UNAVAILABLE");
}

static int CountSampleTargets()
{
    var processes = Process.GetProcessesByName("AgentAccess.SampleTarget");
    var running = 0;
    foreach (var process in processes)
    {
        using (process)
        {
            // Windows can enumerate an exited fixture while another handle settles.
            if (!process.HasExited) running++;
        }
    }
    return running;
}

static void StopFixture(Process fixture)
{
    try
    {
        if (fixture.HasExited) return;
        fixture.CloseMainWindow();
        if (!fixture.WaitForExit(5_000))
        {
            fixture.Kill(entireProcessTree: true);
            fixture.WaitForExit(5_000);
        }
    }
    catch (InvalidOperationException)
    {
        // Exact fixture already exited.
    }
}

static async Task WaitForAsync(Func<bool> condition, int timeoutMs)
{
    var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
    while (DateTimeOffset.UtcNow < deadline)
    {
        if (condition()) return;
        await Task.Delay(100);
    }
    throw new InvalidOperationException("BOUNDED_WAIT_TIMEOUT");
}

static void Require(bool condition, string code)
{
    if (!condition) throw new InvalidOperationException(code);
}

static string SafeCode(Exception exception) => exception switch
{
    MatrixContractException matrix => matrix.ErrorCode,
    EvaluationContractException evaluation => evaluation.ErrorCode,
    InvalidOperationException invalid => invalid.Message is { Length: > 0 and <= 64 }
        ? invalid.Message
        : "INVALID_OPERATION",
    _ => "NATIVE_TEST_FAILED"
};

internal static class NativeMatrixFixture
{
    internal static IReadOnlyList<nint> Windows(int process)
    {
        var result = new List<nint>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == process && IsWindowVisible(window)) result.Add(window);
            return true;
        }, 0);
        return result;
    }
    private delegate bool Callback(nint window, nint parameter);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool EnumWindows(Callback callback, nint parameter);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint owner);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
}
