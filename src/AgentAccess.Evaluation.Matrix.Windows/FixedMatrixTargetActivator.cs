using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix.Windows;

public sealed class FixedMatrixTargetActivator
{
    private const uint WmClose = 0x0010;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public async Task<MatrixActivationOutcome> ActivateAsync(
        MatrixApplicationTarget target,
        CancellationToken cancellationToken = default)
    {
        var recipe = FixedMatrixRecipeCatalog.Create().Single(value =>
            value.Target == target);
        // Never activate a shared host without a recipe-specific acknowledgement.
        if (!SharedWindowCorrelation.CanActivate(target))
            return MatrixActivationOutcome.Blocked(MatrixAttemptStage.Availability, MatrixFailureCode.EnvironmentBlocked);
        var spec = FixedActivationSpec.Create(target);
        if (!spec.Available)
        {
            spec.DisposeOwnedRoot();
            return MatrixActivationOutcome.Blocked(
                MatrixAttemptStage.Availability,
                spec.UnavailableFailure);
        }

        var before = TargetInventory.Capture(spec.ProcessNames);
        if (before.Windows.Count != 0)
        {
            spec.DisposeOwnedRoot();
            return MatrixActivationOutcome.Blocked(
                MatrixAttemptStage.Availability,
                MatrixFailureCode.ExistingTargetForbidden,
                spec.OwnedRootRemoved);
        }

        WindowLifetimeMonitor? lifetime = null;
        Process? launcher = null;
        ProcessIdentity? launchedIdentity = null;
        try
        {
            lifetime = new WindowLifetimeMonitor();
            launcher = spec.Start();
            // Capture identity from the returned process handle, never rediscover a PID.
            launchedIdentity = launcher is null || launcher.HasExited ? null
                : new ProcessIdentity(launcher.Id, launcher.StartTime.ToUniversalTime());
            var deadline = DateTimeOffset.UtcNow.AddMilliseconds(
                recipe.ReadyTimeoutMs);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(PollInterval, cancellationToken)
                    .ConfigureAwait(false);
                var after = TargetInventory.Capture(spec.ProcessNames);
                var newWindows = after.Windows
                    .Where(value => !before.WindowHandles.Contains(value.Handle))
                    .OrderBy(value => value.ProcessId)
                    .ThenBy(value => value.Handle)
                    .ToArray();
                if (newWindows.Length == 0)
                {
                    continue;
                }
                if (newWindows.Length != 1)
                {
                    var cleanupSucceeded = await CleanupFailedActivationAsync(
                        launcher,
                        spec,
                        recipe,
                        newWindows)
                        .ConfigureAwait(false);
                    return MatrixActivationOutcome.Blocked(
                        MatrixAttemptStage.TargetSelection,
                        MatrixFailureCode.WindowAmbiguous,
                        cleanupSucceeded);
                }

                var selected = newWindows[0];
                if (recipe.OwnershipPolicy
                        == MatrixOwnershipPolicy.OwnLaunchedProcessOnly
                    && before.ProcessIds.Contains(selected.ProcessId))
                {
                    var cleanupSucceeded = await CleanupFailedActivationAsync(
                        launcher,
                        spec,
                        recipe,
                        newWindows)
                        .ConfigureAwait(false);
                    return MatrixActivationOutcome.Blocked(
                        MatrixAttemptStage.TargetSelection,
                        MatrixFailureCode.ExistingTargetForbidden,
                        cleanupSucceeded);
                }

                ProcessIdentity? ownedProcess = null;
                if (recipe.OwnershipPolicy
                    == MatrixOwnershipPolicy.OwnLaunchedProcessOnly)
                {
                    if (launcher is null || launcher.HasExited || launchedIdentity is null
                        || selected.ProcessId != launchedIdentity.Id
                        || launcher.StartTime.ToUniversalTime() != launchedIdentity.StartTimeUtc)
                    {
                        var cleanupSucceeded = await CleanupFailedActivationAsync(
                            launcher,
                            spec,
                            recipe,
                            newWindows)
                            .ConfigureAwait(false);
                        return MatrixActivationOutcome.Blocked(
                            MatrixAttemptStage.TargetSelection,
                            MatrixFailureCode.WindowAmbiguous,
                            cleanupSucceeded);
                    }
                    ownedProcess = launchedIdentity;
                    if (ownedProcess is null)
                    {
                        var cleanupSucceeded = await CleanupFailedActivationAsync(
                            launcher,
                            spec,
                            recipe,
                            newWindows)
                            .ConfigureAwait(false);
                        return MatrixActivationOutcome.Blocked(
                            MatrixAttemptStage.TargetSelection,
                            MatrixFailureCode.ActivationFailed,
                            cleanupSucceeded);
                    }
                }

                var launcherIdentity = launchedIdentity;
                var binding = new ExactTargetBinding(selected.Handle, target, lifetime);
                var session = new MatrixTargetSession(
                    binding,
                    lifetime,
                    ownedProcess,
                    launcherIdentity,
                    recipe.OwnershipPolicy
                        == MatrixOwnershipPolicy.OwnLaunchedProcessOnly,
                    spec,
                    recipe.ShutdownTimeoutMs);
                launcher?.Dispose();
                launcher = null;
                lifetime = null;
                return MatrixActivationOutcome.Success(session);
            }

            var afterTimeout = TargetInventory.Capture(spec.ProcessNames);
            var timeoutCleanupSucceeded = await CleanupFailedActivationAsync(
                launcher,
                spec,
                recipe,
                afterTimeout.Windows
                    .Where(value => !before.WindowHandles.Contains(value.Handle))
                    .ToArray())
                .ConfigureAwait(false);
            launcher = null;
            return MatrixActivationOutcome.Blocked(
                MatrixAttemptStage.Activation,
                MatrixFailureCode.ActivationTimedOut,
                timeoutCleanupSucceeded);
        }
        catch (OperationCanceledException)
        {
            var cleanupSucceeded = await CleanupFailedActivationAsync(launcher, spec, recipe, [])
                .ConfigureAwait(false);
            launcher = null;
            return MatrixActivationOutcome.Blocked(MatrixAttemptStage.Activation,
                MatrixFailureCode.ActivationTimedOut, cleanupSucceeded);
        }
        catch (Exception ex) when (ex is Win32Exception
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException or MatrixContractException)
        {
            var failureCleanupSucceeded = await CleanupFailedActivationAsync(
                launcher,
                spec,
                recipe,
                [])
                .ConfigureAwait(false);
            launcher = null;
            return MatrixActivationOutcome.Blocked(
                MatrixAttemptStage.Activation,
                MatrixFailureCode.ActivationFailed,
                failureCleanupSucceeded);
        }
        finally
        {
            launcher?.Dispose();
            lifetime?.Dispose();
        }
    }

    private static async Task<bool> CleanupFailedActivationAsync(
        Process? launcher,
        FixedActivationSpec spec,
        MatrixApplicationRecipe recipe,
        IReadOnlyList<WindowIdentity> createdWindows)
    {
        if (recipe.OwnershipPolicy == MatrixOwnershipPolicy.NeverOwnExisting)
        {
            // No correlation capability was established. Newly visible handles confer
            // no ownership and must never receive WM_CLOSE, including failure cleanup.
            launcher?.Dispose();
            spec.DisposeOwnedRoot();
            return createdWindows.Count == 0 && spec.OwnedRootRemoved;
        }

        var settled = true;
        if (launcher is not null)
        {
            using (launcher)
            {
                try
                {
                    if (!launcher.HasExited)
                    {
                        // Only the exact launched process can confer ownership. A second
                        // window in that process is ambiguous and is never closed/killed.
                        var windows = TargetInventory.Capture(spec.ProcessNames).Windows
                            .Where(value => value.ProcessId == launcher.Id).ToArray();
                        if (windows.Length > 1) return false;
                        using var lifetime = new WindowLifetimeMonitor();
                        var binding = windows.Length == 1
                            ? new ExactTargetBinding(windows[0].Handle, recipe.Target, lifetime) : null;
                        if (binding is not null)
                        {
                            binding.Validate();
                            _ = NativeMethods.PostMessage(binding.Handle, WmClose, 0, 0);
                        }
                        settled = await WaitForTerminationAsync(token => launcher.WaitForExitAsync(token),
                            recipe.ShutdownTimeoutMs).ConfigureAwait(false);
                        if (!settled && !HasOtherTreeWindows(launcher, binding?.IsCurrent == true ? binding.Handle : 0))
                            settled = await SettleAfterKillAsync(launcher, recipe.ShutdownTimeoutMs).ConfigureAwait(false);
                    }
                }
                catch (InvalidOperationException) { settled = launcher.HasExited; }
            }
        }
        spec.DisposeOwnedRoot();
        return settled && spec.OwnedRootRemoved;
    }

    private static bool HasOtherTreeWindows(Process root, nint selected)
    {
        if (root.HasExited) return false;
        var other = false;
        NativeMethods.EnumWindows((window, _) =>
        {
            if (window == selected || !NativeMethods.IsWindowVisible(window)) return true;
            NativeMethods.GetWindowThreadProcessId(window, out var owner);
            if (ProcessTree.IsProcessOrDescendant(checked((int)owner), root.Id)) other = true;
            return !other;
        }, 0);
        return other;
    }

    internal static async Task<bool> CleanupCorrelatedWindowAsync(ExactTargetBinding binding, int timeoutMs)
    {
        if (!binding.HasSharedCorrelation) return false;
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < timeoutMs)
        {
            if (!NativeMethods.IsWindow(binding.Handle)) return true;
            if (!binding.IsCurrent) return false;
            binding.Validate();
            if (!NativeMethods.PostMessage(binding.Handle, WmClose, 0, 0)) return false;
            await Task.Delay(PollInterval).ConfigureAwait(false);
        }
        return !NativeMethods.IsWindow(binding.Handle);
    }

    internal static async Task<bool> SettleAfterKillAsync(Process process, int timeoutMs)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { return true; }
        return await WaitForTerminationAsync(token => process.WaitForExitAsync(token), timeoutMs).ConfigureAwait(false);
    }

    internal static async Task<bool> WaitForTerminationAsync(Func<CancellationToken, Task> wait, int timeoutMs)
    {
        if (timeoutMs is < 1 or > 30_000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        using var timeout = new CancellationTokenSource(timeoutMs);
        try { await wait(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private static async Task<bool> WaitForWindowsClosedAsync(
        IReadOnlyList<WindowIdentity> windows,
        int timeoutMs)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (windows.All(value => !NativeMethods.IsWindow(value.Handle)))
            {
                return true;
            }
            await Task.Delay(PollInterval).ConfigureAwait(false);
        }
        return windows.All(value => !NativeMethods.IsWindow(value.Handle));
    }

    internal sealed record WindowIdentity(nint Handle, int ProcessId);

    private sealed record TargetInventory(
        IReadOnlySet<int> ProcessIds,
        IReadOnlySet<nint> WindowHandles,
        IReadOnlyList<WindowIdentity> Windows)
    {
        public static TargetInventory Capture(IReadOnlySet<string> processNames)
        {
            var ids = new HashSet<int>();
            foreach (var name in processNames)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        ids.Add(process.Id);
                    }
                }
            }

            var windows = new List<WindowIdentity>();
            NativeMethods.EnumWindows((handle, ignored) =>
            {
                _ = ignored;
                if (!NativeMethods.IsWindowVisible(handle))
                {
                    return true;
                }
                _ = NativeMethods.GetWindowThreadProcessId(handle, out var id);
                if (id == 0 || !ids.Contains(checked((int)id)))
                {
                    return true;
                }
                windows.Add(new WindowIdentity(handle, checked((int)id)));
                return true;
            }, nint.Zero);
            return new TargetInventory(
                ids,
                windows.Select(value => value.Handle).ToHashSet(),
                windows);
        }
    }

    internal sealed record ProcessIdentity(int Id, DateTime StartTimeUtc)
    {
        public static ProcessIdentity? TryCreate(int id)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return new ProcessIdentity(id, process.StartTime.ToUniversalTime());
            }
            catch (Exception ex) when (ex is ArgumentException
                or InvalidOperationException
                or Win32Exception)
            {
                return null;
            }
        }

        public Process? OpenExact()
        {
            try
            {
                var process = Process.GetProcessById(Id);
                if (process.HasExited || process.StartTime.ToUniversalTime() != StartTimeUtc)
                {
                    process.Dispose();
                    return null;
                }
                return process;
            }
            catch (Exception ex) when (ex is ArgumentException
                or InvalidOperationException
                or Win32Exception)
            {
                return null;
            }
        }
    }

    internal static class ProcessTree
    {
        public static bool IsProcessOrDescendant(int candidate, int root)
        {
            if (candidate == root) return true;
            var parents = SnapshotParents();
            var current = candidate;
            var visited = new HashSet<int>();
            while (parents.TryGetValue(current, out var parent)
                && parent != 0
                && visited.Add(current))
            {
                if (parent == root) return true;
                current = parent;
            }
            return false;
        }

        private static IReadOnlyDictionary<int, int> SnapshotParents()
        {
            var result = new Dictionary<int, int>();
            var snapshot = NativeMethods.CreateToolhelp32Snapshot(
                NativeMethods.Th32csSnapProcess,
                0);
            if (snapshot == NativeMethods.InvalidHandleValue)
            {
                return result;
            }
            try
            {
                var entry = new NativeMethods.ProcessEntry32
                {
                    Size = checked((uint)Marshal.SizeOf<NativeMethods.ProcessEntry32>())
                };
                if (!NativeMethods.Process32First(snapshot, ref entry))
                {
                    return result;
                }
                do
                {
                    result[checked((int)entry.ProcessId)] =
                        checked((int)entry.ParentProcessId);
                }
                while (NativeMethods.Process32Next(snapshot, ref entry));
                return result;
            }
            finally
            {
                NativeMethods.CloseHandle(snapshot);
            }
        }
    }

    internal sealed class FixedActivationSpec
    {
        private const string MarkerName = ".agentaccess-matrix-owned";
        private readonly string? _fileName;
        private readonly string? _arguments;
        private readonly bool _useShellExecute;
        private readonly string? _ownedRoot;
        private readonly IReadOnlyDictionary<string, string> _environment;

        private FixedActivationSpec(
            IReadOnlySet<string> processNames,
            string? fileName,
            string? arguments,
            bool useShellExecute,
            string? ownedRoot,
            MatrixFailureCode unavailableFailure,
            IReadOnlyDictionary<string, string>? environment = null)
        {
            ProcessNames = processNames;
            _fileName = fileName;
            _arguments = arguments;
            _useShellExecute = useShellExecute;
            _ownedRoot = ownedRoot;
            UnavailableFailure = unavailableFailure;
            _environment = environment
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public IReadOnlySet<string> ProcessNames { get; }
        public bool Available => _fileName is not null;
        public MatrixFailureCode UnavailableFailure { get; }

        public static FixedActivationSpec Create(MatrixApplicationTarget target)
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return target switch
            {
                MatrixApplicationTarget.SampleTarget => Executable(
                    Names("AgentAccess.SampleTarget"),
                    ResolveSampleTarget()),
                MatrixApplicationTarget.Notepad => Executable(
                    Names("Notepad"),
                    ExistingFile(Path.Combine(windows, "System32", "notepad.exe"))),
                MatrixApplicationTarget.FileExplorer => ShellWithOwnedRoot(
                    Names("explorer"),
                    ExistingFile(Path.Combine(windows, "explorer.exe")),
                    "explorer"),
                MatrixApplicationTarget.WindowsSettings => Shell(
                    Names("SystemSettings"),
                    "ms-settings:about"),
                MatrixApplicationTarget.Edge => Edge(),
                MatrixApplicationTarget.VsCode => VsCode(),
                MatrixApplicationTarget.GitHubDesktop => Unavailable(
                    Names("GitHubDesktop"),
                    MatrixFailureCode.EnvironmentBlocked),
                MatrixApplicationTarget.Calculator => Shell(
                    Names("CalculatorApp"),
                    ExistingFile(Path.Combine(windows, "System32", "calc.exe"))),
                _ => throw new ArgumentOutOfRangeException(nameof(target))
            };
        }

        public Process? Start()
        {
            if (_fileName is null)
            {
                throw new InvalidOperationException("The fixed target is unavailable.");
            }
            var info = new ProcessStartInfo
            {
                FileName = _fileName,
                UseShellExecute = _useShellExecute
            };
            if (_arguments is not null)
            {
                info.Arguments = _arguments;
            }
            foreach (var variable in _environment)
            {
                info.Environment[variable.Key] = variable.Value;
            }
            if (!info.UseShellExecute)
            {
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
            }
            var process = Process.Start(info);
            if (process is not null && !info.UseShellExecute)
            {
                process.OutputDataReceived += static (_, _) => { };
                process.ErrorDataReceived += static (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            return process;
        }

        public void DisposeOwnedRoot()
        {
            if (_ownedRoot is null) return;
            var root = Path.GetFullPath(_ownedRoot);
            var temp = Path.GetFullPath(Path.GetTempPath());
            var marker = Path.Combine(root, MarkerName);
            if (!root.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(root).StartsWith(
                    "agentaccess-matrix-",
                    StringComparison.Ordinal)
                || !File.Exists(marker))
            {
                return;
            }
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(root)
                        .Where(value => !string.Equals(
                            value,
                            marker,
                            StringComparison.OrdinalIgnoreCase)))
                    {
                        if (Directory.Exists(entry))
                        {
                            Directory.Delete(entry, recursive: true);
                        }
                        else
                        {
                            File.SetAttributes(entry, FileAttributes.Normal);
                            File.Delete(entry);
                        }
                    }
                    if (Directory.EnumerateFileSystemEntries(root)
                        .Any(value => !string.Equals(
                            value,
                            marker,
                            StringComparison.OrdinalIgnoreCase)))
                    {
                        Thread.Sleep(100);
                        continue;
                    }
                    File.Delete(marker);
                    try
                    {
                        Directory.Delete(root);
                    }
                    catch
                    {
                        if (Directory.Exists(root) && !File.Exists(marker))
                        {
                            File.WriteAllText(marker, "owned");
                        }
                        throw;
                    }
                    return;
                }
                catch (IOException)
                {
                    // Process shutdown can release profile files asynchronously.
                }
                catch (UnauthorizedAccessException)
                {
                    // The bounded retry ends in the caller's cleanup postcondition.
                }
                Thread.Sleep(100);
            }
        }

        public bool OwnedRootRemoved => _ownedRoot is null
            || !Directory.Exists(_ownedRoot);

        private static FixedActivationSpec Executable(
            IReadOnlySet<string> names,
            string? file) => file is null
            ? Unavailable(names, MatrixFailureCode.ApplicationUnavailable)
            : new(names, file, null, false, null,
                MatrixFailureCode.ApplicationUnavailable);

        private static FixedActivationSpec Shell(
            IReadOnlySet<string> names,
            string? target) => target is null
            ? Unavailable(names, MatrixFailureCode.ApplicationUnavailable)
            : new(names, target, null, true, null,
                MatrixFailureCode.ApplicationUnavailable);

        private static FixedActivationSpec ShellWithOwnedRoot(
            IReadOnlySet<string> names,
            string? file,
            string suffix)
        {
            if (file is null)
            {
                return Unavailable(names, MatrixFailureCode.ApplicationUnavailable);
            }
            var root = CreateOwnedRoot(suffix);
            return new(names, file, Quote(root), true, root,
                MatrixFailureCode.ApplicationUnavailable);
        }

        private static FixedActivationSpec Edge()
        {
            var names = (IReadOnlySet<string>)new HashSet<string>(
                ["msedge"],
                StringComparer.OrdinalIgnoreCase);
            var file = FirstExisting(
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFilesX86),
                    "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFiles),
                    "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "Edge", "Application", "msedge.exe"));
            if (file is null)
            {
                return Unavailable(names, MatrixFailureCode.ApplicationUnavailable);
            }
            var root = CreateOwnedRoot("edge");
            var arguments = $"--user-data-dir={Quote(root)} --no-first-run "
                + "--disable-sync --new-window about:blank";
            return new(names, file, arguments, false, root,
                MatrixFailureCode.ApplicationUnavailable);
        }

        private static FixedActivationSpec VsCode()
        {
            var names = (IReadOnlySet<string>)new HashSet<string>(
                ["Code"],
                StringComparer.OrdinalIgnoreCase);
            var file = FirstExisting(
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "Microsoft VS Code", "Code.exe"),
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFiles),
                    "Microsoft VS Code", "Code.exe"),
                Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.ProgramFilesX86),
                    "Microsoft VS Code", "Code.exe"));
            if (file is null)
            {
                return Unavailable(names, MatrixFailureCode.ApplicationUnavailable);
            }
            var root = CreateOwnedRoot("vscode");
            var userData = Path.Combine(root, "user-data");
            var extensions = Path.Combine(root, "extensions");
            var workspace = Path.Combine(root, "workspace");
            var portable = Path.Combine(root, "portable");
            Directory.CreateDirectory(userData);
            Directory.CreateDirectory(extensions);
            Directory.CreateDirectory(workspace);
            Directory.CreateDirectory(portable);
            var arguments = $"--new-window --disable-extensions "
                + $"--user-data-dir {Quote(userData)} "
                + $"--extensions-dir {Quote(extensions)} {Quote(workspace)}";
            return new(
                names,
                file,
                arguments,
                false,
                root,
                MatrixFailureCode.ApplicationUnavailable,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["VSCODE_PORTABLE"] = portable
                });
        }

        private static FixedActivationSpec Unavailable(
            IReadOnlySet<string> names,
            MatrixFailureCode failure) => new(
                names,
                null,
                null,
                false,
                null,
                failure);

        private static string CreateOwnedRoot(string suffix)
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                $"agentaccess-matrix-{suffix}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, MarkerName), "owned");
            return root;
        }

        private static string? ResolveSampleTarget()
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
            return null;
        }

        private static string? ExistingFile(string path) =>
            File.Exists(path) ? path : null;

        private static string? FirstExisting(params string[] paths) =>
            paths.FirstOrDefault(File.Exists);

        private static IReadOnlySet<string> Names(params string[] values) =>
            new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);

        private static string Quote(string value) => $"\"{value}\"";
    }

    public sealed class MatrixTargetSession
    {
        private readonly ExactTargetBinding _binding;
        private readonly WindowLifetimeMonitor _lifetime;
        private nint _windowHandle => _binding.Handle;
        internal ExactTargetBinding TargetBinding => _binding;
        private readonly ProcessIdentity? _ownedProcess;
        private readonly ProcessIdentity? _launcherProcess;
        private readonly FixedActivationSpec _spec;
        private readonly int _shutdownTimeoutMs;
        private readonly object _cleanupSync = new();
        private Task<bool>? _cleanupTask;

        internal MatrixTargetSession(
            ExactTargetBinding binding,
            WindowLifetimeMonitor lifetime,
            ProcessIdentity? ownedProcess,
            ProcessIdentity? launcherProcess,
            bool ownsTarget,
            FixedActivationSpec spec,
            int shutdownTimeoutMs)
        {
            _binding = binding;
            _lifetime = lifetime;
            _ownedProcess = ownedProcess;
            _launcherProcess = launcherProcess;
            _spec = spec;
            _shutdownTimeoutMs = shutdownTimeoutMs;
            OwnsTarget = ownsTarget;
        }

        public bool AttachedToExisting => false;
        public bool OwnsTarget { get; }

        public Task<bool> CleanupAsync()
        {
            lock (_cleanupSync)
            {
                return _cleanupTask ??= CleanupCoreAsync();
            }
        }

        private async Task<bool> CleanupCoreAsync()
        {
            try
            {
                var processCleanup = OwnsTarget
                    ? await CleanupOwnedProcessAsync().ConfigureAwait(false)
                    : await CleanupOwnedWindowAsync().ConfigureAwait(false);
                _spec.DisposeOwnedRoot();
                return processCleanup && _spec.OwnedRootRemoved && !_binding.IsCurrent;
            }
            finally { _lifetime.Dispose(); }
        }

        private Task<bool> CleanupOwnedWindowAsync() =>
            CleanupCorrelatedWindowAsync(_binding, _shutdownTimeoutMs);

        private async Task<bool> CleanupOwnedProcessAsync()
        {
            var identities = new[] { _ownedProcess, _launcherProcess }
                .Where(value => value is not null)
                .Select(value => value!)
                .Distinct()
                .ToArray();
            foreach (var identity in identities)
            {
                using var process = identity.OpenExact();
                if (process is null) continue;
                try
                {
                    if (HasOtherTreeWindows(process, _windowHandle)) return false;
                    if (_binding.IsCurrent)
                    {
                        _binding.Validate();
                        _ = NativeMethods.PostMessage(_windowHandle, WmClose, 0, 0);
                    }
                    using var timeout = new CancellationTokenSource(
                        _shutdownTimeoutMs);
                    try
                    {
                        await process.WaitForExitAsync(timeout.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (HasOtherTreeWindows(process, _binding.IsCurrent ? _windowHandle : 0)
                            || !await SettleAfterKillAsync(process, _shutdownTimeoutMs).ConfigureAwait(false))
                            return false;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The exact process already exited.
                }
            }
            return identities.All(IsExited)
                && WindowClosed(_windowHandle);
        }

        private static bool WindowClosed(nint handle) =>
            !NativeMethods.IsWindow(handle)
            || !NativeMethods.IsWindowVisible(handle);

        private static bool IsExited(ProcessIdentity identity)
        {
            using var process = identity.OpenExact();
            return process is null;
        }
    }

    public sealed record MatrixActivationOutcome(
        bool Activated,
        MatrixAttemptStage FinalStage,
        IReadOnlyList<MatrixFailureCode> Failures,
        bool CleanupSucceeded,
        MatrixTargetSession? Session)
    {
        internal static MatrixActivationOutcome Success(
            MatrixTargetSession session) => new(
                true,
                MatrixAttemptStage.Evaluation,
                [],
                true,
                session);

        internal static MatrixActivationOutcome Blocked(
            MatrixAttemptStage stage,
            MatrixFailureCode failure,
            bool cleanupSucceeded = true) => new(
                false,
                stage,
                cleanupSucceeded
                    ? new[] { failure }
                    : new[] { failure, MatrixFailureCode.CleanupFailed }
                        .Distinct()
                        .Order()
                        .ToArray(),
                cleanupSucceeded,
                null);
    }

    private static class NativeMethods
    {
        public const uint Th32csSnapProcess = 0x00000002;
        public static readonly nint InvalidHandleValue = new(-1);

        public delegate bool EnumWindowsProc(nint window, nint parameter);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ProcessEntry32
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public nint DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int PriorityClassBase;
            public uint Flags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExecutableFile;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(
            EnumWindowsProc callback,
            nint parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(nint window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(nint window);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(
            nint window,
            out uint processId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessage(
            nint window,
            uint message,
            nint wParam,
            nint lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint CreateToolhelp32Snapshot(uint flags, uint id);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Process32First(
            nint snapshot,
            ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Process32Next(
            nint snapshot,
            ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(nint handle);
    }
}
