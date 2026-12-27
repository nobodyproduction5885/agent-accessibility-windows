using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;
using AgentAccess.Evaluation.Matrix.Windows;
using AgentAccess.Evaluation.Matrix;
using AgentAccess.External.Client;
using AgentAccess.External.Protocol;

internal static class EvaluationLiveRunner
{
    private const string EnvironmentClass = "windows-interactive";
    private const int MaximumLiveElements = 10_000;
    private static readonly IReadOnlyDictionary<string, LiveApplication> Applications =
        new Dictionary<string, LiveApplication>(StringComparer.Ordinal)
        {
            ["sample-target"] = new(
                "private-sample",
                ["AgentAccess.SampleTarget"],
                PermitsMutation: true),
            ["notepad"] = new("windows-inbox", ["Notepad"], PermitsMutation: false),
            ["file-explorer"] = new("windows-inbox", ["explorer"], PermitsMutation: false),
            ["windows-settings"] = new("windows-inbox", ["SystemSettings"], PermitsMutation: false),
            ["edge"] = new("installed-stable", ["msedge"], PermitsMutation: false),
            ["vscode"] = new("installed-stable", ["Code"], PermitsMutation: false),
            ["github-desktop"] = new("installed-stable", ["GitHubDesktop"], PermitsMutation: false),
            ["calculator"] = new("windows-inbox", ["CalculatorApp"], PermitsMutation: false)
        };

    public static async Task<EvaluationRunEvidence> RunAsync(
        EvaluationPlan plan,
        string runId,
        CancellationToken cancellationToken = default,
        ExactTargetBinding? exactTarget = null)
    {
        EvaluationValidators.ValidatePlan(plan);
        if (!EvaluationValidators.IsIdentifier(runId))
        {
            throw new EvaluationContractException(
                "EVALUATION_RUN_ID_INVALID",
                "The live evaluation run identity is invalid.");
        }
        if (exactTarget is not null && (plan.Scenarios.Count != 1
            || FixedMatrixRecipeCatalog.GetByAlias(plan.Scenarios[0].ApplicationAlias).Target != exactTarget.Target))
            throw new MatrixContractException("MATRIX_TARGET_RECIPE_INVALID", "The exact target recipe differs.");
        var configuredSource = RequireEnvironment(
            "AGENTACCESS_EVALUATION_SOURCE_SHA");
        if (!EvaluationValidators.IsCommitSha(configuredSource)
            || !string.Equals(
                configuredSource,
                plan.SourceCommitSha,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new EvaluationContractException(
                "EVALUATION_LIVE_SOURCE_MISMATCH",
                "The live evaluator source identity does not match the plan.");
        }

        foreach (var scenario in plan.Scenarios)
        {
            ValidateLiveScenario(scenario);
        }

        var startedAtUtc = DateTimeOffset.UtcNow;
        var scenarios = new List<ScenarioEvaluationEvidence>(plan.Scenarios.Count);
        foreach (var scenario in plan.Scenarios)
        {
            await using var client = CreateClient();
            scenarios.Add(await RunScenarioAsync(
                client,
                runId,
                scenario,
                cancellationToken,
                exactTarget).ConfigureAwait(false));
        }

        var run = new EvaluationRunEvidence(
            AgentAccessEvaluationVersion.Schema,
            runId,
            plan.PlanId,
            plan.WeightProfileId,
            plan.SourceCommitSha,
            plan.SourcePackageId,
            startedAtUtc,
            DateTimeOffset.UtcNow,
            scenarios);
        EvaluationValidators.ValidateRunEvidence(run);
        return run;
    }

    private static async Task<ScenarioEvaluationEvidence> RunScenarioAsync(
        ExternalGatewayClient client,
        string runId,
        EvaluationScenarioPlan plan,
        CancellationToken cancellationToken,
        ExactTargetBinding? exactTarget)
    {
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        deadline.CancelAfter(plan.MaximumDurationMs);
        var health = new ProviderHealthAccumulator();
        var limitations = new HashSet<EvaluationLimitationCode>();
        string? applicationFingerprint = null;
        try
        {
            await TryReadProviderHealthAsync(
                client,
                health,
                limitations,
                deadline.Token).ConfigureAwait(false);
            var application = Applications[plan.ApplicationAlias];
            UiWindowCandidate target;
            if (exactTarget is not null)
            {
                exactTarget.Validate();
                target = new UiWindowCandidate(exactTarget.Handle.ToInt64(), exactTarget.ProcessId,
                    exactTarget.ProcessName, string.Empty);
                if (!MatchesApplication(target, application))
                    throw new MatrixContractException("MATRIX_TARGET_RECIPE_INVALID", "The exact target recipe differs.");
            }
            else
            {
                var windowsResponse = await SendAsync(
                    client,
                    ExternalOperation.WindowsList,
                    new { },
                    deadline.Token).ConfigureAwait(false);
                EnsureStatus(windowsResponse, 200);
                var windows = Deserialize<UiWindowCandidate[]>(windowsResponse.Body);
                var matches = windows
                    .Where(value => MatchesApplication(value, application))
                    .OrderBy(value => value.ZOrder)
                    .ThenBy(value => value.NativeWindowHandle)
                    .ToArray();
                if (matches.Length == 0)
                {
                    limitations.Add(EvaluationLimitationCode.ApplicationUnavailable);
                    return CreateBlocked(
                        plan,
                        application,
                        health.CreateEvidence(),
                        limitations,
                        timer.ElapsedMilliseconds);
                }
                if (matches.Length > 1)
                {
                    limitations.Add(EvaluationLimitationCode.WindowAmbiguous);
                    return CreateBlocked(
                        plan,
                        application,
                        health.CreateEvidence(),
                        limitations,
                        timer.ElapsedMilliseconds);
                }

                target = matches.Single();
            }
            exactTarget?.Validate();
            applicationFingerprint = TryCreateApplicationFingerprint(target);
            if (applicationFingerprint is null)
            {
                limitations.Add(
                    EvaluationLimitationCode.ApplicationIdentityUnavailable);
            }
            var captureResponse = await SendAsync(
                client,
                ExternalOperation.SnapshotCaptureHandle,
                new { nativeWindowHandle = target.NativeWindowHandle },
                deadline.Token).ConfigureAwait(false);
            EnsureStatus(captureResponse, 200);
            if (!captureResponse.Body.TryGetProperty("snapshot", out var snapshotJson))
            {
                throw new LiveEvaluationException(
                    EvaluationLimitationCode.CaptureFailed);
            }
            var snapshot = Deserialize<UiSnapshot>(snapshotJson);
            exactTarget?.Validate();
            if (exactTarget is not null && (snapshot.Window.NativeWindowHandle != exactTarget.Handle.ToInt64()
                || snapshot.Window.ProcessId != exactTarget.ProcessId))
                throw new MatrixContractException("MATRIX_TARGET_CAPTURE_INVALID", "The exact target capture differs.");
            if (snapshot.Elements.Count > plan.MaximumElements
                || snapshot.MaxElements > plan.MaximumElements)
            {
                throw new LiveEvaluationException(
                    EvaluationLimitationCode.CaptureFailed);
            }

            var observation = await TryCollectObservationAsync(
                client,
                runId,
                plan,
                target.NativeWindowHandle,
                snapshot,
                limitations,
                deadline.Token,
                exactTarget).ConfigureAwait(false);
            exactTarget?.Validate();
            await TryReadProviderHealthAsync(
                client,
                health,
                limitations,
                deadline.Token).ConfigureAwait(false);
            limitations.Add(EvaluationLimitationCode.TransportNotEvaluated);
            var evidence = new ScenarioEvaluationEvidence(
                AgentAccessEvaluationVersion.Schema,
                plan.ScenarioId,
                plan.ApplicationAlias,
                applicationFingerprint,
                plan.MutationPolicy,
                EvaluationCollectionStatus.Evaluated,
                application.VersionClass,
                EnvironmentClass,
                plan.RequiredDimensions.Order().ToArray(),
                limitations.Order().ToArray(),
                SnapshotEvidenceExtractor.Extract(snapshot),
                observation.Observation,
                observation.Action,
                health.CreateEvidence(),
                Transport: null,
                DurationMs: BoundedDuration(timer.ElapsedMilliseconds));
            EvaluationValidators.ValidateScenarioEvidence(evidence);
            return evidence;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            limitations.Add(EvaluationLimitationCode.CaptureTimedOut);
        }
        catch (LiveEvaluationException ex)
        {
            limitations.Add(ex.Limitation);
        }
        catch (ExternalProtocolException ex)
        {
            limitations.Add(IsAuthorizationFailure(ex.ErrorCode)
                ? EvaluationLimitationCode.AuthorizationDenied
                : EvaluationLimitationCode.CaptureFailed);
        }
        catch (JsonException)
        {
            limitations.Add(EvaluationLimitationCode.CaptureFailed);
        }
        catch (IOException)
        {
            limitations.Add(EvaluationLimitationCode.CaptureFailed);
        }

        return CreateBlocked(
            plan,
            Applications[plan.ApplicationAlias],
            health.CreateEvidence(),
            limitations,
            timer.ElapsedMilliseconds,
            applicationFingerprint);
    }

    private static async Task<ObservationAndAction> TryCollectObservationAsync(
        ExternalGatewayClient client,
        string runId,
        EvaluationScenarioPlan plan,
        long nativeWindowHandle,
        UiSnapshot snapshot,
        ISet<EvaluationLimitationCode> limitations,
        CancellationToken cancellationToken,
        ExactTargetBinding? exactTarget)
    {
        string? sessionId = null;
        ActionEvaluationEvidence? action = null;
        try
        {
            exactTarget?.Validate();
            var start = await SendAsync(
                client,
                ExternalOperation.ObservationStart,
                new
                {
                    schemaVersion = AgentAccessObservationVersion.Schema,
                    nativeWindowHandle,
                    debounceMs = 50,
                    captureTimeoutMs = 5_000,
                    journalCapacity = 100,
                    snapshotCapacity = 10,
                    signalCapacity = 64,
                    maxConsecutiveFailures = 3,
                    maxDepth = 12,
                    maxElements = Math.Min(plan.MaximumElements, 1_200),
                    maxValueLength = 4_000
                },
                cancellationToken).ConfigureAwait(false);
            EnsureStatus(start, 201);
            var baselineStatus = Deserialize<UiObservationSessionStatus>(
                start.Body);
            sessionId = baselineStatus.SessionId;
            if (!EvaluationValidators.IsIdentifier(sessionId))
            {
                throw new LiveEvaluationException(
                    EvaluationLimitationCode.ObservationNotEvaluated);
            }
            if (baselineStatus.State != UiObservationSessionState.Running
                || baselineStatus.LatestSnapshotId is null
                || baselineStatus.Metrics.CapturesSucceeded < 1)
            {
                throw new LiveEvaluationException(
                    EvaluationLimitationCode.ObservationNotEvaluated);
            }

            var baselineEventsResponse = await SendAsync(
                client,
                ExternalOperation.ObservationEvents,
                new { sessionId, after = 0L, limit = 1_000 },
                cancellationToken).ConfigureAwait(false);
            EnsureStatus(baselineEventsResponse, 200);
            var baselineEvents = Deserialize<UiObservationEventPage>(
                baselineEventsResponse.Body);
            var baselineEvent = baselineEvents.Events.LastOrDefault(value =>
                value.Kind is UiObservationEventKind.SnapshotCaptured
                    or UiObservationEventKind.SnapshotUnchanged
                && value.Signals.Contains(UiObservationSignalKind.InitialCapture)
                && string.Equals(
                    value.SnapshotId,
                    baselineStatus.LatestSnapshotId,
                    StringComparison.Ordinal));
            if (baselineEvent is null)
            {
                throw new LiveEvaluationException(
                    EvaluationLimitationCode.ObservationNotEvaluated);
            }

            DateTimeOffset? actionStartedAtUtc = null;
            if (plan.MutationPolicy == ScenarioMutationPolicy.SampleTargetOnly)
            {
                exactTarget?.Validate();
                var timing = new ActionTiming();
                action = await TryExecuteSampleActionAsync(
                    client,
                    runId,
                    plan,
                    snapshot,
                    limitations,
                    timing,
                    cancellationToken).ConfigureAwait(false);
                actionStartedAtUtc = timing.StartedAtUtc;
            }
            else
            {
                limitations.Add(EvaluationLimitationCode.ActionNotEvaluated);
            }

            exactTarget?.Validate();
            var refresh = await SendAsync(
                client,
                ExternalOperation.ObservationRefresh,
                new { sessionId },
                cancellationToken).ConfigureAwait(false);
            EnsureStatus(refresh, 202);
            var expectedChanges = action?.ActionsVerified ?? 0;
            var observed = await ReadPostBaselineObservationAsync(
                client,
                sessionId,
                baselineEvent.Sequence,
                actionStartedAtUtc,
                expectedChanges > 0,
                cancellationToken).ConfigureAwait(false);
            return new ObservationAndAction(
                ObservationEvidenceExtractor.Extract(
                    observed.Status,
                    observed.Events,
                    expectedChanges),
                action);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ExternalProtocolException
            or LiveEvaluationException
            or JsonException)
        {
            limitations.Add(EvaluationLimitationCode.ObservationNotEvaluated);
            return new ObservationAndAction(null, action);
        }
        finally
        {
            if (sessionId is not null)
            {
                await TryStopObservationAsync(
                    client,
                    sessionId,
                    limitations).ConfigureAwait(false);
            }
        }
    }

    private static async Task<ActionEvaluationEvidence> TryExecuteSampleActionAsync(
        ExternalGatewayClient client,
        string runId,
        EvaluationScenarioPlan plan,
        UiSnapshot snapshot,
        ISet<EvaluationLimitationCode> limitations,
        ActionTiming timing,
        CancellationToken cancellationToken)
    {
        var attempt = await TryExecuteSampleActionAttemptAsync(
            client,
            runId,
            plan,
            snapshot,
            limitations,
            cancellationToken).ConfigureAwait(false);
        timing.StartedAtUtc = attempt.StartedAtUtc;
        return attempt.Evidence;
    }

    private static async Task<ActionAttempt> TryExecuteSampleActionAttemptAsync(
        ExternalGatewayClient client,
        string runId,
        EvaluationScenarioPlan plan,
        UiSnapshot snapshot,
        ISet<EvaluationLimitationCode> limitations,
        CancellationToken cancellationToken)
    {
        var eligible = snapshot.Elements.Count(value =>
            value.SupportedActions.Count > 0);
        var element = snapshot.Elements.FirstOrDefault(value =>
            value.SupportedActions.Contains(UiActionKind.Toggle)
            && value.State.ToggleState is not null);
        if (element is null || client.Ready?.ActionsAvailable != true)
        {
            limitations.Add(EvaluationLimitationCode.ActionNotEvaluated);
            return new ActionAttempt(
                new ActionEvaluationEvidence(eligible, 0, 0, 0, 0, 0),
                null);
        }

        var expected = element.State.ToggleState == UiToggleState.On
            ? UiToggleState.Off
            : UiToggleState.On;
        var request = new SecureUiActionRequest(
            new UiActionRequest(
                snapshot.Id,
                element.Id,
                UiActionKind.Toggle,
                expected == UiToggleState.On ? "on" : "off",
                Confirmed: true),
            new UiActionPostcondition(ExpectedToggleState: expected));
        var preview = await SendAsync(
            client,
            ExternalOperation.ActionPreview,
            request,
            cancellationToken).ConfigureAwait(false);
        if (preview.StatusCode is 401 or 403)
        {
            return new ActionAttempt(
                new ActionEvaluationEvidence(eligible, 1, 0, 0, 0, 1),
                null);
        }
        if (preview.StatusCode != 200)
        {
            return new ActionAttempt(
                new ActionEvaluationEvidence(eligible, 1, 0, 0, 1, 0),
                null);
        }

        try
        {
            var idempotencyKey = IdempotencyKey(runId, plan, request);
            var startedAtUtc = DateTimeOffset.UtcNow;
            var execute = await SendAsync(
                client,
                ExternalOperation.ActionExecute,
                request,
                cancellationToken,
                idempotencyKey).ConfigureAwait(false);
            if (execute.StatusCode is 401 or 403)
            {
                return new ActionAttempt(
                    new ActionEvaluationEvidence(eligible, 1, 0, 0, 0, 1),
                    startedAtUtc);
            }
            if (execute.StatusCode is not 200 and not 422)
            {
                return new ActionAttempt(
                    new ActionEvaluationEvidence(eligible, 1, 0, 0, 1, 0),
                    startedAtUtc);
            }
            var replay = await SendAsync(
                client,
                ExternalOperation.ActionExecute,
                request,
                cancellationToken,
                idempotencyKey).ConfigureAwait(false);
            if (replay.StatusCode != execute.StatusCode
                || !string.Equals(
                    replay.Body.GetRawText(),
                    execute.Body.GetRawText(),
                    StringComparison.Ordinal))
            {
                return new ActionAttempt(
                    new ActionEvaluationEvidence(eligible, 1, 0, 0, 1, 0),
                    startedAtUtc);
            }
            var hasResult = execute.Body.TryGetProperty(
                    "result",
                    out var result)
                && result.ValueKind == JsonValueKind.Object;
            var succeeded = hasResult
                && result.TryGetProperty("succeeded", out var succeededValue)
                && succeededValue.ValueKind == JsonValueKind.True ? 1 : 0;
            var verified = execute.Body.TryGetProperty(
                    "postcondition",
                    out var postcondition)
                && postcondition.ValueKind == JsonValueKind.Object
                && postcondition.TryGetProperty("evaluated", out var evaluated)
                && evaluated.ValueKind == JsonValueKind.True
                && postcondition.TryGetProperty("satisfied", out var satisfied)
                && satisfied.ValueKind == JsonValueKind.True ? 1 : 0;
            var unknown = !hasResult
                || (execute.Body.TryGetProperty(
                        "verificationErrorCode",
                        out var verificationError)
                    && verificationError.ValueKind == JsonValueKind.String
                    && verified == 0)
                ? 1
                : 0;
            return new ActionAttempt(
                new ActionEvaluationEvidence(
                    eligible,
                    1,
                    succeeded,
                    verified,
                    unknown,
                    0),
                startedAtUtc);
        }
        catch (TimeoutException)
        {
            return new ActionAttempt(
                new ActionEvaluationEvidence(eligible, 1, 0, 0, 1, 0),
                null);
        }
        catch (ExternalProtocolException)
        {
            return new ActionAttempt(
                new ActionEvaluationEvidence(eligible, 1, 0, 0, 1, 0),
                null);
        }
    }

    private static async Task<PostBaselineObservation> ReadPostBaselineObservationAsync(
        ExternalGatewayClient client,
        string sessionId,
        long baselineSequence,
        DateTimeOffset? actionStartedAtUtc,
        bool requireSemanticChange,
        CancellationToken cancellationToken)
    {
        var expiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(5);
        UiObservationSessionStatus? status = null;
        UiObservationEvent[] events = [];
        do
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            var statusResponse = await SendAsync(
                client,
                ExternalOperation.ObservationStatus,
                new { sessionId },
                cancellationToken).ConfigureAwait(false);
            EnsureStatus(statusResponse, 200);
            status = Deserialize<UiObservationSessionStatus>(statusResponse.Body);
            var eventsResponse = await SendAsync(
                client,
                ExternalOperation.ObservationEvents,
                new { sessionId, after = baselineSequence, limit = 1_000 },
                cancellationToken).ConfigureAwait(false);
            EnsureStatus(eventsResponse, 200);
            events = Deserialize<UiObservationEventPage>(eventsResponse.Body)
                .Events
                .Where(value => value.Sequence > baselineSequence
                    && (actionStartedAtUtc is null
                        || value.OccurredAtUtc >= actionStartedAtUtc.Value))
                .ToArray();
            if (!requireSemanticChange || events.Any(HasSemanticChange))
            {
                break;
            }
        }
        while (DateTimeOffset.UtcNow < expiresAtUtc);

        return new PostBaselineObservation(
            status ?? throw new LiveEvaluationException(
                EvaluationLimitationCode.ObservationNotEvaluated),
            events);
    }

    private static bool HasSemanticChange(UiObservationEvent value) =>
        value.Kind == UiObservationEventKind.SnapshotCaptured
        && value.Changes is { } changes
        && (changes.AddedElements > 0
            || changes.RemovedElements > 0
            || changes.ChangedElements > 0
            || changes.FocusChanged
            || changes.WindowChanged);

    private static async Task TryStopObservationAsync(
        ExternalGatewayClient client,
        string sessionId,
        ISet<EvaluationLimitationCode> limitations)
    {
        try
        {
            using var deadline = new CancellationTokenSource(
                TimeSpan.FromSeconds(10));
            var response = await SendAsync(
                client,
                ExternalOperation.ObservationStop,
                new { sessionId },
                deadline.Token).ConfigureAwait(false);
            if (response.StatusCode is not 200 and not 204)
            {
                limitations.Add(EvaluationLimitationCode.ObservationNotEvaluated);
            }
        }
        catch
        {
            limitations.Add(EvaluationLimitationCode.ObservationNotEvaluated);
        }
    }

    private static async Task TryReadProviderHealthAsync(
        ExternalGatewayClient client,
        ProviderHealthAccumulator health,
        ISet<EvaluationLimitationCode> limitations,
        CancellationToken cancellationToken)
    {
        health.Attempted++;
        try
        {
            var response = await SendAsync(
                client,
                ExternalOperation.ProviderHealth,
                new { },
                cancellationToken).ConfigureAwait(false);
            EnsureStatus(response, 200);
            health.Values.Add(Deserialize<ProviderHealthSnapshot>(response.Body));
            health.Succeeded++;
        }
        catch (TimeoutException)
        {
            health.Timeouts++;
            limitations.Add(EvaluationLimitationCode.ProviderUnavailable);
        }
        catch
        {
            health.Failures++;
            limitations.Add(EvaluationLimitationCode.ProviderUnavailable);
        }
    }

    private static async Task<ExternalGatewayResponse> SendAsync<T>(
        ExternalGatewayClient client,
        ExternalOperation operation,
        T payload,
        CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        if (!client.IsConnected)
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        return await client.SendAsync(
            operation,
            payload,
            idempotencyKey,
            cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureStatus(
        ExternalGatewayResponse response,
        int expected)
    {
        if (response.StatusCode != expected)
        {
            throw new LiveEvaluationException(
                response.StatusCode is 401 or 403
                    ? EvaluationLimitationCode.AuthorizationDenied
                    : EvaluationLimitationCode.CaptureFailed);
        }
    }

    private static T Deserialize<T>(JsonElement value) =>
        value.Deserialize<T>(ExternalJson.Options)
        ?? throw new JsonException("The live response was null.");

    private static bool MatchesApplication(
        UiWindowCandidate value,
        LiveApplication application)
    {
        if (string.IsNullOrWhiteSpace(value.ProcessName)) return false;
        var normalized = value.ProcessName.EndsWith(
            ".exe",
            StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(value.ProcessName)
            : value.ProcessName;
        return application.ProcessNames.Contains(
            normalized,
            StringComparer.OrdinalIgnoreCase);
    }

    private static string? TryCreateApplicationFingerprint(
        UiWindowCandidate target)
    {
        try
        {
            using var process = Process.GetProcessById(target.ProcessId);
            if (process.HasExited)
            {
                return null;
            }
            var version = process.MainModule?.FileVersionInfo;
            var processName = NormalizeIdentityComponent(target.ProcessName);
            var productVersion = NormalizeIdentityComponent(
                version?.ProductVersion);
            var fileVersion = NormalizeIdentityComponent(version?.FileVersion);
            if (processName is null
                || productVersion is null && fileVersion is null)
            {
                return null;
            }

            return Fingerprint(
                "application-version-v1",
                processName.ToUpperInvariant(),
                productVersion ?? string.Empty,
                fileVersion ?? string.Empty,
                NormalizeIdentityComponent(version?.ProductName) ?? string.Empty,
                NormalizeIdentityComponent(version?.CompanyName) ?? string.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException
            or InvalidOperationException
            or NotSupportedException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? NormalizeIdentityComponent(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var normalized = value.Trim();
        return normalized.Length <= AgentAccessEvaluationVersion.MaximumTextEvidenceLength
            && normalized.All(character => !char.IsControl(character))
            ? normalized
            : null;
    }

    private static ScenarioEvaluationEvidence CreateBlocked(
        EvaluationScenarioPlan plan,
        LiveApplication application,
        ProviderEvaluationEvidence? provider,
        IEnumerable<EvaluationLimitationCode> limitations,
        long durationMs,
        string? applicationFingerprint = null)
    {
        var values = limitations
            .Append(EvaluationLimitationCode.ObservationNotEvaluated)
            .Append(EvaluationLimitationCode.ActionNotEvaluated)
            .Append(EvaluationLimitationCode.TransportNotEvaluated)
            .Concat(applicationFingerprint is null
                ? [EvaluationLimitationCode.ApplicationIdentityUnavailable]
                : [])
            .Distinct()
            .Order()
            .ToArray();
        var result = new ScenarioEvaluationEvidence(
            AgentAccessEvaluationVersion.Schema,
            plan.ScenarioId,
            plan.ApplicationAlias,
            applicationFingerprint,
            plan.MutationPolicy,
            EvaluationCollectionStatus.Blocked,
            application.VersionClass,
            EnvironmentClass,
            plan.RequiredDimensions.Order().ToArray(),
            values,
            EmptySnapshot(),
            Provider: provider,
            DurationMs: BoundedDuration(durationMs));
        EvaluationValidators.ValidateScenarioEvidence(result);
        return result;
    }

    private static SnapshotEvaluationEvidence EmptySnapshot() => new(
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false);

    private static int BoundedDuration(long value) =>
        checked((int)Math.Clamp(value, 0, 86_400_000));

    private static string Fingerprint(params string[] values) =>
        Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(string.Join('|', values))))
            .ToLowerInvariant();

    private static string IdempotencyKey(
        string runId,
        EvaluationScenarioPlan plan,
        SecureUiActionRequest request) =>
        "evaluation-" + Fingerprint(
            "evaluation-action-v1",
            runId,
            plan.ScenarioId,
            request.Action.SnapshotId,
            request.Action.ElementId,
            request.Action.Action.ToString(),
            request.Action.Value ?? string.Empty,
            JsonSerializer.Serialize(
                request.Postcondition,
                AuthorizationJson.CreateOptions()));

    private static bool IsAuthorizationFailure(string value) =>
        value.Contains("AUTH", StringComparison.OrdinalIgnoreCase)
        || value.Contains("DENIED", StringComparison.OrdinalIgnoreCase)
        || value.Contains("SCOPE", StringComparison.OrdinalIgnoreCase);

    private static void ValidateLiveScenario(EvaluationScenarioPlan scenario)
    {
        if (!Applications.TryGetValue(scenario.ApplicationAlias, out var application))
        {
            throw new EvaluationContractException(
                "EVALUATION_LIVE_ALIAS_UNSUPPORTED",
                "The live plan contains an unsupported application alias.");
        }
        if (scenario.MaximumElements > MaximumLiveElements
            || application.PermitsMutation
                != (scenario.MutationPolicy == ScenarioMutationPolicy.SampleTargetOnly))
        {
            throw new EvaluationContractException(
                "EVALUATION_LIVE_PLAN_INVALID",
                "The live plan violates the fixed alias, mutation, or evidence boundary.");
        }
    }

    private static ExternalGatewayClient CreateClient()
    {
        var pipeName = RequireEnvironment("AGENTACCESS_EVALUATION_PIPE_NAME");
        var clientId = RequireEnvironment("AGENTACCESS_EVALUATION_CLIENT_ID");
        var credentialTarget = RequireEnvironment(
            "AGENTACCESS_EVALUATION_CREDENTIAL_TARGET");
        var server = RequireEnvironment(
            "AGENTACCESS_EVALUATION_SERVER_EXECUTABLE");
        var secret = ExternalProtectedCredentialReader.ReadExact(
            clientId,
            credentialTarget);
        var timeout = ReadTimeout();
        return new ExternalGatewayClient(new ExternalClientOptions(
            pipeName,
            clientId,
            secret,
            server,
            OptionalEnvironment("AGENTACCESS_EVALUATION_SERVER_SHA256"),
            "AgentAccess.Evaluation.Cli",
            AgentAccessVersion.Product,
            TimeSpan.FromSeconds(Math.Min(timeout, 60)),
            TimeSpan.FromSeconds(timeout)));
    }

    private static int ReadTimeout()
    {
        var value = OptionalEnvironment(
            "AGENTACCESS_EVALUATION_REQUEST_TIMEOUT_SECONDS");
        if (value is null) return 30;
        return int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed)
            && parsed is >= 1 and <= 300
            ? parsed
            : throw new EvaluationContractException(
                "EVALUATION_LIVE_CONFIGURATION_INVALID",
                "The live evaluator timeout is invalid.");
    }

    private static string RequireEnvironment(string name) =>
        OptionalEnvironment(name)
        ?? throw new EvaluationContractException(
            "EVALUATION_LIVE_CONFIGURATION_MISSING",
            "Required protected live evaluator configuration is missing.");

    private static string? OptionalEnvironment(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private sealed record LiveApplication(
        string VersionClass,
        IReadOnlyList<string> ProcessNames,
        bool PermitsMutation);

    private sealed record ObservationAndAction(
        ObservationEvaluationEvidence? Observation,
        ActionEvaluationEvidence? Action);

    private sealed record ActionAttempt(
        ActionEvaluationEvidence Evidence,
        DateTimeOffset? StartedAtUtc);

    private sealed class ActionTiming
    {
        public DateTimeOffset? StartedAtUtc { get; set; }
    }

    private sealed record PostBaselineObservation(
        UiObservationSessionStatus Status,
        IReadOnlyList<UiObservationEvent> Events);

    private sealed class ProviderHealthAccumulator
    {
        public int Attempted { get; set; }
        public int Succeeded { get; set; }
        public int Failures { get; set; }
        public int Timeouts { get; set; }
        public List<ProviderHealthSnapshot> Values { get; } = [];

        public ProviderEvaluationEvidence? CreateEvidence()
        {
            if (Attempted == 0) return null;
            var first = Values.FirstOrDefault();
            var last = Values.LastOrDefault();
            var restarts = first is null || last is null
                ? 0
                : Math.Min(
                    Attempted,
                    Math.Max(0, last.RestartCount - first.RestartCount));
            var generationLosses = first is null || last is null
                ? 0
                : checked((int)Math.Min(
                    Attempted,
                    Math.Max(0, last.Generation - first.Generation)));
            return new ProviderEvaluationEvidence(
                Attempted,
                Succeeded,
                Failures,
                Timeouts,
                restarts,
                generationLosses,
                last is
                {
                    State: ProviderSupervisorState.Ready,
                    PackageIdentityVerified: true
                });
        }
    }

    private sealed class LiveEvaluationException : Exception
    {
        public LiveEvaluationException(EvaluationLimitationCode limitation)
        {
            Limitation = limitation;
        }

        public EvaluationLimitationCode Limitation { get; }
    }
}
