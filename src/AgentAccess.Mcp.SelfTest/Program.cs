using System.ComponentModel;
using System.Reflection;
using AgentAccess.Core;
using AgentAccess.Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Server;

var tests = new (string Name, Func<Task> Run)[]
{
    ("exact tool inventory", ExactToolInventoryAsync),
    ("exact resource inventory", ExactResourceInventoryAsync),
    ("read-only annotations", ReadOnlyAnnotationsAsync),
    ("action execute metadata", ActionMetadataAsync),
    ("tool descriptions present", ToolDescriptionsAsync),
    ("resource descriptions present", ResourceDescriptionsAsync),
    ("forbidden surface absent", ForbiddenSurfaceAbsentAsync),
    ("observation cursor is 64-bit", ObservationCursorAsync),
    ("adapter dependency boundary", DependencyBoundaryAsync),
    ("actions disabled by default", ActionsDisabledByDefaultAsync),
    ("actions enabled explicitly", ActionsEnabledExplicitlyAsync),
    ("missing configuration fails closed", MissingConfigurationAsync),
    ("bounded timeout validation", TimeoutValidationAsync),
    ("disabled action rejects before gateway", DisabledActionRejectsAsync),
    ("non-finite action postcondition rejected", NonFinitePostconditionAsync),
    ("observation bounds reject before gateway", ObservationBoundsAsync),
    ("stdio package assembly referenced", SdkAssemblyReferencedAsync)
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

Console.WriteLine(
    $"MCP adapter self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    Environment.ExitCode = 1;
}

static Task ExactToolInventoryAsync()
{
    var actual = ToolMethods()
        .Select(method => method.GetCustomAttribute<
            McpServerToolAttribute>()!.Name ?? method.Name)
        .Order(StringComparer.Ordinal)
        .ToArray();
    var expected = new[]
    {
        "agent_action_execute",
        "agent_action_preview",
        "agent_approval_status",
        "agent_elements_search",
        "agent_gateway_health",
        "agent_observation_events",
        "agent_observation_refresh",
        "agent_observation_start",
        "agent_observation_status",
        "agent_observation_stop",
        "agent_provider_health",
        "agent_snapshot_capture",
        "agent_snapshot_capture_match",
        "agent_snapshot_element",
        "agent_snapshot_get",
        "agent_snapshot_latest",
        "agent_snapshots_list",
        "agent_windows_list"
    };
    SequenceEqual(expected, actual);
    return Task.CompletedTask;
}

static Task ExactResourceInventoryAsync()
{
    var actual = ResourceMethods()
        .Select(method => method.GetCustomAttribute<
            McpServerResourceAttribute>()!.UriTemplate)
        .Order(StringComparer.Ordinal)
        .ToArray();
    var expected = new[]
    {
        "agentaccess://approvals/{approvalId}",
        "agentaccess://gateway/health",
        "agentaccess://observations/{sessionId}",
        "agentaccess://observations/{sessionId}/events",
        "agentaccess://provider/health",
        "agentaccess://service",
        "agentaccess://snapshots",
        "agentaccess://snapshots/latest",
        "agentaccess://snapshots/{snapshotId}",
        "agentaccess://snapshots/{snapshotId}/elements/{elementId}",
        "agentaccess://snapshots/{snapshotId}/tree",
        "agentaccess://windows"
    };
    SequenceEqual(expected, actual);
    return Task.CompletedTask;
}

static Task ReadOnlyAnnotationsAsync()
{
    foreach (var method in ToolMethods().Where(method =>
        !string.Equals(
            method.GetCustomAttribute<McpServerToolAttribute>()!.Name,
            "agent_action_execute",
            StringComparison.Ordinal)))
    {
        var attribute = method.GetCustomAttribute<
            McpServerToolAttribute>()!;
        True(attribute.ReadOnly, method.Name + " must be read-only.");
        False(attribute.OpenWorld, method.Name + " must be closed-world.");
    }

    return Task.CompletedTask;
}

static Task ActionMetadataAsync()
{
    var action = ToolMethods().Single(method =>
        string.Equals(
            method.GetCustomAttribute<McpServerToolAttribute>()!.Name,
            "agent_action_execute",
            StringComparison.Ordinal));
    var attribute = action.GetCustomAttribute<McpServerToolAttribute>()!;
    False(attribute.ReadOnly, "Action execute cannot be read-only.");
    True(attribute.Destructive, "Action execute must disclose mutation risk.");
    True(attribute.Idempotent, "Action execute requires idempotency.");
    False(attribute.OpenWorld, "Action execute remains closed-world.");
    return Task.CompletedTask;
}

static Task ToolDescriptionsAsync()
{
    foreach (var method in ToolMethods())
    {
        var description = method.GetCustomAttribute<
            DescriptionAttribute>()?.Description;
        True(!string.IsNullOrWhiteSpace(description),
            method.Name + " requires a description.");
    }

    return Task.CompletedTask;
}

static Task ResourceDescriptionsAsync()
{
    foreach (var method in ResourceMethods())
    {
        var resource = method.GetCustomAttribute<
            McpServerResourceAttribute>()!;
        True(resource.MimeType == "application/json",
            method.Name + " must expose JSON.");
        True(!string.IsNullOrWhiteSpace(
            method.GetCustomAttribute<DescriptionAttribute>()?.Description),
            method.Name + " requires a description.");
    }

    return Task.CompletedTask;
}

static Task ForbiddenSurfaceAbsentAsync()
{
    var advertised = ToolMethods()
        .Select(method =>
            (method.GetCustomAttribute<McpServerToolAttribute>()!.Name
                ?? method.Name)
            + " "
            + (method.GetCustomAttribute<DescriptionAttribute>()?.Description
                ?? string.Empty))
        .Concat(ResourceMethods().Select(method =>
            method.GetCustomAttribute<McpServerResourceAttribute>()!
                .UriTemplate
            + " "
            + (method.GetCustomAttribute<DescriptionAttribute>()?.Description
                ?? string.Empty)))
        .ToArray();
    foreach (var forbidden in new[]
    {
        "shell", "powershell", "cmd.exe", "filesystem", "file system",
        "registry edit", "generic network", "screenshot", "screen recording",
        "ocr", "coordinate", "raw uia", "remote desktop", "cloud control"
    })
    {
        False(advertised.Any(value => value.Contains(
            forbidden,
            StringComparison.OrdinalIgnoreCase)),
            "Forbidden MCP surface advertised: " + forbidden);
    }

    return Task.CompletedTask;
}

static Task ObservationCursorAsync()
{
    var method = ToolMethods().Single(item =>
        string.Equals(
            item.GetCustomAttribute<McpServerToolAttribute>()!.Name,
            "agent_observation_events",
            StringComparison.Ordinal));
    Equal(typeof(long), method.GetParameters().Single(parameter =>
        parameter.Name == "after").ParameterType);
    return Task.CompletedTask;
}

static Task DependencyBoundaryAsync()
{
    var names = typeof(AgentAccessTools).Assembly
        .GetReferencedAssemblies()
        .Select(reference => reference.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var forbidden in new[]
    {
        "AgentAccess.Windows",
        "AgentAccess.Provider.Protocol",
        "AgentAccess.Provider.Client",
        "AgentAccess.Provider.Supervisor",
        "AgentAccess.Provider.Worker",
        "AgentAccess.SecureApi",
        "AgentAccess.Api"
    })
    {
        False(names.Contains(forbidden),
            "MCP references forbidden assembly " + forbidden);
    }

    True(names.Contains("AgentAccess.External.Client"));
    True(names.Contains("AgentAccess.External.Protocol"));
    return Task.CompletedTask;
}

static Task ActionsDisabledByDefaultAsync()
{
    using var environment = McpEnvironment.Create(
        enableActions: null);
    False(AgentAccessMcpOptions.FromEnvironment().EnableActions);
    return Task.CompletedTask;
}

static Task ActionsEnabledExplicitlyAsync()
{
    using var environment = McpEnvironment.Create(
        enableActions: "1");
    True(AgentAccessMcpOptions.FromEnvironment().EnableActions);
    return Task.CompletedTask;
}

static Task MissingConfigurationAsync()
{
    using var environment = McpEnvironment.Create(
        enableActions: null,
        includeCredentials: false);
    Throws<InvalidOperationException>(
        () => _ = AgentAccessMcpOptions.FromEnvironment());
    return Task.CompletedTask;
}

static Task TimeoutValidationAsync()
{
    using var environment = McpEnvironment.Create(
        enableActions: null);
    Environment.SetEnvironmentVariable(
        "AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS",
        "0");
    Throws<InvalidOperationException>(
        () => _ = AgentAccessMcpOptions.FromEnvironment());
    return Task.CompletedTask;
}

static Task DisabledActionRejectsAsync()
{
    var gateway = Gateway(actionsEnabled: false);
    try
    {
        Throws<McpException>(() =>
        {
            _ = AgentAccessTools.ActionExecute(
                gateway,
                "snapshot_1",
                "element_1",
                UiActionKind.Invoke,
                value: null,
                confirmed: true,
                idempotencyKey: "idem_1");
        });
    }
    finally
    {
        gateway.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    return Task.CompletedTask;
}

static Task NonFinitePostconditionAsync()
{
    var gateway = Gateway(actionsEnabled: true);
    try
    {
        Throws<McpException>(() =>
        {
            _ = AgentAccessTools.ActionExecute(
                gateway,
                "snapshot_1",
                "element_1",
                UiActionKind.SetRangeValue,
                value: "1",
                confirmed: true,
                idempotencyKey: "idem_1",
                expectedRangeValue: double.NaN);
        });
    }
    finally
    {
        gateway.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    return Task.CompletedTask;
}

static Task ObservationBoundsAsync()
{
    var gateway = Gateway(actionsEnabled: false);
    try
    {
        Throws<McpException>(() =>
        {
            _ = AgentAccessTools.ObservationStart(
                gateway,
                nativeWindowHandle: 1,
                maxDepth: 0);
        });
        Throws<McpException>(() =>
        {
            _ = AgentAccessTools.ObservationEvents(
                gateway,
                "session_1",
                after: -1);
        });
    }
    finally
    {
        gateway.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    return Task.CompletedTask;
}

static AgentAccessMcpGateway Gateway(bool actionsEnabled) =>
    new(new AgentAccessMcpOptions(
        "agentaccess-test",
        "client_0123456789abcdef",
        new string('s', 48),
        Environment.ProcessPath!,
        null,
        actionsEnabled,
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(1)));

static Task SdkAssemblyReferencedAsync()
{
    var names = typeof(AgentAccessTools).Assembly
        .GetReferencedAssemblies()
        .Select(reference => reference.Name)
        .ToArray();
    True(names.Any(name =>
        name is not null
        && name.StartsWith(
            "ModelContextProtocol",
            StringComparison.Ordinal)));
    return Task.CompletedTask;
}

static MethodInfo[] ToolMethods() =>
    typeof(AgentAccessTools).GetMethods(
            BindingFlags.Public
            | BindingFlags.Static)
        .Where(method => method.GetCustomAttribute<
            McpServerToolAttribute>() is not null)
        .ToArray();

static MethodInfo[] ResourceMethods() =>
    typeof(AgentAccessResources).GetMethods(
            BindingFlags.Public
            | BindingFlags.Static)
        .Where(method => method.GetCustomAttribute<
            McpServerResourceAttribute>() is not null)
        .ToArray();

static void Throws<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
    }
    catch (TException)
    {
    }
}

static void True(bool value, string? message = null)
{
    if (!value)
    {
        throw new InvalidOperationException(
            message ?? "Expected true.");
    }
}

static void False(bool value, string? message = null)
{
    if (value)
    {
        throw new InvalidOperationException(
            message ?? "Expected false.");
    }
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}

static void SequenceEqual<T>(
    IReadOnlyList<T> expected,
    IReadOnlyList<T> actual)
{
    if (!expected.SequenceEqual(actual))
    {
        throw new InvalidOperationException(
            "Expected ["
            + string.Join(", ", expected)
            + "], received ["
            + string.Join(", ", actual)
            + "].");
    }
}

sealed class McpEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> _previous;

    private McpEnvironment(Dictionary<string, string?> previous)
    {
        _previous = previous;
    }

    public static McpEnvironment Create(
        string? enableActions,
        bool includeCredentials = true)
    {
        var names = new[]
        {
            "AGENTACCESS_MCP_PIPE_NAME",
            "AGENTACCESS_MCP_CLIENT_ID",
            "AGENTACCESS_MCP_CLIENT_SECRET",
            "AGENTACCESS_MCP_SERVER_EXECUTABLE",
            "AGENTACCESS_MCP_SERVER_SHA256",
            "AGENTACCESS_MCP_ENABLE_ACTIONS",
            "AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS"
        };
        var previous = names.ToDictionary(
            name => name,
            Environment.GetEnvironmentVariable,
            StringComparer.Ordinal);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_PIPE_NAME",
            includeCredentials ? "agentaccess-test" : null);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_CLIENT_ID",
            includeCredentials
                ? "client_0123456789abcdef"
                : null);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_CLIENT_SECRET",
            includeCredentials ? new string('s', 48) : null);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_SERVER_EXECUTABLE",
            includeCredentials ? Environment.ProcessPath : null);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_SERVER_SHA256",
            null);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_ENABLE_ACTIONS",
            enableActions);
        Environment.SetEnvironmentVariable(
            "AGENTACCESS_MCP_REQUEST_TIMEOUT_SECONDS",
            null);
        return new McpEnvironment(previous);
    }

    public void Dispose()
    {
        foreach (var pair in _previous)
        {
            Environment.SetEnvironmentVariable(
                pair.Key,
                pair.Value);
        }
    }
}
