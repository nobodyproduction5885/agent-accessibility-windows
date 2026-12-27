using System.Runtime.InteropServices;
using System.Windows.Automation;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.Windows;

public sealed class UiaObservationSignalSource : IUiObservationSignalSource
{
    private static readonly AutomationProperty[] ObservedProperties =
    [
        AutomationElement.HasKeyboardFocusProperty,
        AutomationElement.NameProperty,
        AutomationElement.IsEnabledProperty,
        AutomationElement.IsOffscreenProperty,
        ValuePattern.ValueProperty,
        TogglePattern.ToggleStateProperty,
        ExpandCollapsePattern.ExpandCollapseStateProperty,
        SelectionItemPattern.IsSelectedProperty,
        RangeValuePattern.ValueProperty
    ];

    private readonly object _gate = new();
    private readonly UiaOperationExecutor _executor;
    private Task? _startTask;
    private Task? _stopTask;
    private Subscription? _subscription;
    private bool _stopRequested;

    public UiaObservationSignalSource(UiaOperationExecutor executor)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    }

    public Task StartAsync(
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signalSink);
        if (nativeWindowHandle <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(nativeWindowHandle));
        }

        lock (_gate)
        {
            if (_startTask is not null)
            {
                throw new InvalidOperationException("The observation signal source is already started.");
            }

            if (_stopRequested)
            {
                throw new InvalidOperationException("The observation signal source is stopping.");
            }

            _startTask = StartCoreAsync(nativeWindowHandle, signalSink, cancellationToken);
            return _startTask;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _stopRequested = true;
            _stopTask ??= StopCoreAsync(cancellationToken);
            return _stopTask;
        }
    }

    private async Task StartCoreAsync(
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken)
    {
        var subscription = await _executor.ExecuteAsync(
            () => Register(nativeWindowHandle, signalSink, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            // Keep every successfully registered exact-handler subscription
            // reachable by StopCoreAsync, including when StopAsync races this
            // startup completion. Otherwise a disposal failure here could be
            // mistaken for a registration failure and release the target-handle
            // reservation while callbacks remain registered.
            _subscription = subscription;
        }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        Task? start;
        lock (_gate)
        {
            start = _startTask;
        }

        if (start is not null)
        {
            try
            {
                await start.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Registration faults are observed by the starter. Successful
                // registrations are stored before this task completes, so their
                // exact-handler teardown is never hidden by this catch.
            }
        }

        Subscription? subscription;
        lock (_gate)
        {
            subscription = _subscription;
            _subscription = null;
        }

        if (subscription is not null)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }
    }

    private Subscription Register(
        long nativeWindowHandle,
        Func<UiObservationSignal, ValueTask> signalSink,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!NativeMethods.IsValidWindowHandle(nativeWindowHandle))
        {
            throw new UiObservationWindowUnavailableException(
                "The target window is not available.");
        }

        var root = AutomationElement.FromHandle((nint)nativeWindowHandle)
            ?? throw new UiObservationWindowUnavailableException(
                "Windows UI Automation did not return an element for the target window.");

        void Emit(UiObservationSignalKind kind, string? propertyName = null)
        {
            try
            {
                var pending = signalSink(new UiObservationSignal(
                    kind,
                    DateTimeOffset.UtcNow,
                    propertyName));
                if (!pending.IsCompletedSuccessfully)
                {
                    _ = ObserveCallbackAsync(pending);
                }
            }
            catch
            {
                // Provider callback threads must never receive consumer exceptions.
            }
        }

        AutomationPropertyChangedEventHandler propertyHandler = (_, args) =>
            Emit(
                args.Property == AutomationElement.HasKeyboardFocusProperty
                    ? UiObservationSignalKind.FocusChanged
                    : UiObservationSignalKind.PropertyChanged,
                args.Property.ProgrammaticName);
        StructureChangedEventHandler structureHandler = (_, _) =>
            Emit(UiObservationSignalKind.StructureChanged);
        AutomationEventHandler windowClosedHandler = (_, _) =>
            Emit(UiObservationSignalKind.WindowClosed);

        var propertyRegistered = false;
        var structureRegistered = false;
        var closedRegistered = false;
        try
        {
            propertyRegistered = TryRegister(() =>
                Automation.AddAutomationPropertyChangedEventHandler(
                    root,
                    TreeScope.Subtree,
                    propertyHandler,
                    ObservedProperties));
            structureRegistered = TryRegister(() =>
                Automation.AddStructureChangedEventHandler(
                    root,
                    TreeScope.Subtree,
                    structureHandler));
            closedRegistered = TryRegister(() =>
                Automation.AddAutomationEventHandler(
                    WindowPattern.WindowClosedEvent,
                    root,
                    TreeScope.Element,
                    windowClosedHandler));

            if (!propertyRegistered && !structureRegistered && !closedRegistered)
            {
                throw new InvalidOperationException(
                    "The UI Automation provider did not accept any supported observation event registrations.");
            }

            return new Subscription(
                root,
                propertyHandler,
                structureHandler,
                windowClosedHandler,
                propertyRegistered,
                structureRegistered,
                closedRegistered,
                _executor);
        }
        catch
        {
            RemoveRegisteredHandlers(
                root,
                propertyHandler,
                structureHandler,
                windowClosedHandler,
                propertyRegistered,
                structureRegistered,
                closedRegistered);
            throw;
        }
    }

    private static bool TryRegister(Action register)
    {
        try
        {
            register();
            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static async Task ObserveCallbackAsync(ValueTask callback)
    {
        try
        {
            await callback.ConfigureAwait(false);
        }
        catch
        {
            // Async consumer faults are deliberately contained away from UIA.
        }
    }

    private sealed class Subscription : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly AutomationElement _root;
        private readonly AutomationPropertyChangedEventHandler _propertyHandler;
        private readonly StructureChangedEventHandler _structureHandler;
        private readonly AutomationEventHandler _windowClosedHandler;
        private readonly bool _propertyRegistered;
        private readonly bool _structureRegistered;
        private readonly bool _closedRegistered;
        private readonly UiaOperationExecutor _executor;
        private Task? _disposeTask;

        public Subscription(
            AutomationElement root,
            AutomationPropertyChangedEventHandler propertyHandler,
            StructureChangedEventHandler structureHandler,
            AutomationEventHandler windowClosedHandler,
            bool propertyRegistered,
            bool structureRegistered,
            bool closedRegistered,
            UiaOperationExecutor executor)
        {
            _root = root;
            _propertyHandler = propertyHandler;
            _structureHandler = structureHandler;
            _windowClosedHandler = windowClosedHandler;
            _propertyRegistered = propertyRegistered;
            _structureRegistered = structureRegistered;
            _closedRegistered = closedRegistered;
            _executor = executor;
        }

        public ValueTask DisposeAsync()
        {
            Task task;
            lock (_gate)
            {
                _disposeTask ??= DisposeCoreAsync();
                task = _disposeTask;
            }

            return new ValueTask(task);
        }

        private async Task DisposeCoreAsync()
        {
            try
            {
                await _executor.ExecuteAsync(RemoveHandlers).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Application shutdown can dispose the shared serialized UIA executor first.
            }
        }

        private void RemoveHandlers() => RemoveRegisteredHandlers(
            _root,
            _propertyHandler,
            _structureHandler,
            _windowClosedHandler,
            _propertyRegistered,
            _structureRegistered,
            _closedRegistered);
    }

    private static void RemoveRegisteredHandlers(
        AutomationElement root,
        AutomationPropertyChangedEventHandler propertyHandler,
        StructureChangedEventHandler structureHandler,
        AutomationEventHandler windowClosedHandler,
        bool propertyRegistered,
        bool structureRegistered,
        bool closedRegistered)
    {
        if (closedRegistered)
        {
            TryRemove(() => Automation.RemoveAutomationEventHandler(
                WindowPattern.WindowClosedEvent,
                root,
                windowClosedHandler));
        }

        if (structureRegistered)
        {
            TryRemove(() => Automation.RemoveStructureChangedEventHandler(
                root,
                structureHandler));
        }

        if (propertyRegistered)
        {
            TryRemove(() => Automation.RemoveAutomationPropertyChangedEventHandler(
                root,
                propertyHandler));
        }
    }

    private static void TryRemove(Action remove)
    {
        try
        {
            remove();
        }
        catch (ElementNotAvailableException)
        {
            // The provider disappeared during exact-handler teardown.
        }
        catch (InvalidOperationException)
        {
            // The provider already invalidated this exact registration.
        }
        catch (COMException)
        {
            // Provider teardown can race a COM disconnect.
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));
}

public sealed class UiaObservationSignalSourceFactory : IUiObservationSignalSourceFactory
{
    private readonly UiaOperationExecutor _executor;

    public UiaObservationSignalSourceFactory(UiaOperationExecutor executor)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    }

    public IUiObservationSignalSource Create() => new UiaObservationSignalSource(_executor);
}
