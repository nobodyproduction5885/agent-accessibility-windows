using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using AgentAccess.Authorization;

try
{
    var command = args.FirstOrDefault()?.Trim().ToLowerInvariant() ?? "help";
    var options = CommandOptions.Parse(args.Skip(1).ToArray());
    options.ValidateAllowed(AllowedOptionsFor(command));
    if (command is "help" or "--help" or "-h")
    {
        PrintHelp();
        return;
    }

    var storePath = options.Get(
        "--store",
        DefaultStorePath());
    var store = new JsonAuthorizationStore(storePath);
    var service = new AgentAccessAuthorizationService(store);
    var json = AuthorizationJson.CreateOptions(writeIndented: true);

    switch (command)
    {
        case "bootstrap":
            {
                var issued = service.BootstrapOwner(
                    options.Require("--name"),
                    new AgentAccessClientLimits(
                        options.GetInt("--rpm", 600, 1, 100_000),
                        options.GetInt("--concurrency", 16, 1, 1_000)));
                PrintCredential(issued, store.Path, json);
                break;
            }

        case "client-create":
            {
                var issued = service.CreateClient(
                    new CreateAgentAccessClientRequest(
                        options.Require("--name"),
                        new AgentAccessClientLimits(
                            options.GetInt("--rpm", 120, 1, 100_000),
                            options.GetInt("--concurrency", 4, 1, 1_000)),
                        options.GetDateTimeOffset("--expires")));
                PrintCredential(issued, store.Path, json);
                break;
            }

        case "client-disable":
            Console.WriteLine(JsonSerializer.Serialize(
                service.DisableClient(
                    options.Require("--client"),
                    DateTimeOffset.UtcNow),
                json));
            break;

        case "client-rotate":
            PrintCredential(
                service.RotateClientSecret(options.Require("--client")),
                store.Path,
                json);
            break;

        case "grant":
            {
                var grant = service.CreateGrant(
                    new CreateAgentAccessGrantRequest(
                        options.Require("--client"),
                        options.GetEnum(
                            "--effect",
                            AuthorizationEffect.Allow),
                        ParseCapabilities(
                            options.Require("--capabilities")),
                        new AgentAccessScope(
                            ProcessNames: options.GetCsv("--process"),
                            WindowTitlePatterns: options.GetCsv("--title"),
                            NativeWindowHandles: options.GetLongCsv("--handle"),
                            Roles: options.GetCsv("--role"),
                            AutomationIds: options.GetCsv("--automation-id"),
                            ClassNames: options.GetCsv("--class")),
                        options.GetEnum(
                            "--approval",
                            ApprovalRequirement.None),
                        options.GetDateTimeOffset("--expires"),
                        options.Get("--description")));
                Console.WriteLine(JsonSerializer.Serialize(grant, json));
                break;
            }

        case "grant-delete":
            SetNotFoundExitCode(
                service.DeleteGrant(options.Require("--grant")),
                "Grant was not found.");
            break;

        case "binding-create":
            {
                var sid = CurrentUserSid();
                var executable = options.Get("--executable");
                var hashExecutable = options.GetBool(
                    "--hash-executable",
                    fallback: false);
                if (hashExecutable && string.IsNullOrWhiteSpace(executable))
                {
                    throw new ArgumentException(
                        "--hash-executable requires --executable.");
                }

                string? hash = null;
                if (hashExecutable)
                {
                    var path = Path.GetFullPath(executable!);
                    using var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read);
                    hash = Convert.ToHexString(
                        SHA256.HashData(stream)).ToLowerInvariant();
                }

                var binding = service.CreateWindowsIdentityBinding(
                    new CreateAgentAccessWindowsIdentityBindingRequest(
                        options.Require("--client"),
                        sid,
                        executable,
                        hash,
                        options.GetDateTimeOffset("--expires"),
                        options.Get("--description")));
                Console.WriteLine(JsonSerializer.Serialize(binding, json));
                break;
            }

        case "binding-disable":
            Console.WriteLine(JsonSerializer.Serialize(
                service.DisableWindowsIdentityBinding(
                    options.Require("--binding"),
                    DateTimeOffset.UtcNow),
                json));
            break;

        case "binding-delete":
            SetNotFoundExitCode(
                service.DeleteWindowsIdentityBinding(
                    options.Require("--binding")),
                "Windows identity binding was not found.");
            break;

        case "binding-list":
            Console.WriteLine(JsonSerializer.Serialize(
                service.ListWindowsIdentityBindings(
                    options.Get("--client")),
                json));
            break;

        case "list":
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                store = store.Path,
                clients = service.ListClients(),
                grants = service.ListGrants(),
                windowsIdentityBindings =
                    service.ListWindowsIdentityBindings(),
                revision = service.Snapshot().Revision,
                schemaVersion = service.Snapshot().SchemaVersion
            }, json));
            break;

        case "path":
            Console.WriteLine(store.Path);
            break;

        default:
            throw new ArgumentException(
                $"Unknown command '{command}'. Run 'help'.");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"AgentAccess admin error: {ex.Message}");
    Environment.ExitCode = 1;
}

static IReadOnlySet<string> AllowedOptionsFor(string command)
{
    var names = command switch
    {
        "bootstrap" => new[]
        {
            "--name", "--store", "--rpm", "--concurrency"
        },
        "client-create" => new[]
        {
            "--name", "--store", "--rpm", "--concurrency", "--expires"
        },
        "client-disable" => new[] { "--client", "--store" },
        "client-rotate" => new[] { "--client", "--store" },
        "grant" => new[]
        {
            "--client", "--store", "--effect", "--capabilities",
            "--process", "--title", "--handle", "--role",
            "--automation-id", "--class", "--approval", "--expires",
            "--description"
        },
        "grant-delete" => new[] { "--grant", "--store" },
        "binding-create" => new[]
        {
            "--client", "--store", "--executable", "--hash-executable",
            "--expires", "--description"
        },
        "binding-disable" or "binding-delete" =>
            new[] { "--binding", "--store" },
        "binding-list" => new[] { "--client", "--store" },
        "list" or "path" => new[] { "--store" },
        "help" or "--help" or "-h" => Array.Empty<string>(),
        _ => throw new ArgumentException(
            $"Unknown command '{command}'. Run 'help'.")
    };

    return names.ToHashSet(StringComparer.OrdinalIgnoreCase);
}

static string CurrentUserSid()
{
    using var identity = WindowsIdentity.GetCurrent(
        TokenAccessLevels.Query);
    return identity.User?.Value
        ?? throw new InvalidOperationException(
            "The current Windows user SID is unavailable.");
}

static void SetNotFoundExitCode(bool found, string message)
{
    if (!found)
    {
        Console.Error.WriteLine(message);
        Environment.ExitCode = 1;
    }
}

static void PrintCredential(
    AgentAccessIssuedCredential issued,
    string storePath,
    JsonSerializerOptions json)
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        issued.ClientId,
        issued.DisplayName,
        issued.Secret,
        issued.CreatedAtUtc,
        authorizationStore = storePath,
        warning =
            "This secret is shown once. Store it outside the repository and never put it in logs or issue comments."
    }, json));
}

static AgentAccessCapability ParseCapabilities(string raw)
{
    var result = AgentAccessCapability.None;
    foreach (var token in raw.Split(
        ',',
        StringSplitOptions.TrimEntries
            | StringSplitOptions.RemoveEmptyEntries))
    {
        if (token.Any(char.IsDigit)
            || !Enum.TryParse<AgentAccessCapability>(
                token,
                ignoreCase: true,
                out var capability)
            || capability == AgentAccessCapability.None
            || (capability & ~AgentAccessCapability.All) != 0)
        {
            throw new ArgumentException(
                $"Unknown capability '{token}'.");
        }

        result |= capability;
    }

    return result == AgentAccessCapability.None
        ? throw new ArgumentException(
            "At least one capability is required.")
        : result;
}

static string DefaultStorePath()
{
    var local = Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(local))
    {
        throw new InvalidOperationException(
            "LocalApplicationData is unavailable.");
    }

    return Path.Combine(local, "AgentAccess", "authorization.json");
}

static void PrintHelp()
{
    Console.WriteLine(
        "AgentAccess.Admin - local authorization-store administration");
    Console.WriteLine();
    Console.WriteLine("Commands:");
    Console.WriteLine(
        "  bootstrap --name <owner> [--store <path>] [--rpm N] [--concurrency N]");
    Console.WriteLine(
        "  client-create --name <name> [--store <path>] [--expires ISO-8601]");
    Console.WriteLine(
        "  client-disable --client <id> [--store <path>]");
    Console.WriteLine(
        "  client-rotate --client <id> [--store <path>]");
    Console.WriteLine(
        "  grant --client <id> --capabilities <csv> [scope/options]");
    Console.WriteLine(
        "  grant-delete --grant <id> [--store <path>]");
    Console.WriteLine(
        "  binding-create --client <id> [--executable <path>] [--hash-executable true]");
    Console.WriteLine(
        "  binding-disable --binding <id> [--store <path>]");
    Console.WriteLine(
        "  binding-delete --binding <id> [--store <path>]");
    Console.WriteLine(
        "  binding-list [--client <id>] [--store <path>]");
    Console.WriteLine("  list [--store <path>]");
    Console.WriteLine("  path [--store <path>]");
    Console.WriteLine();
    Console.WriteLine(
        "binding-create captures the current Windows SID itself; no --sid option exists.");
}

sealed class CommandOptions
{
    private readonly Dictionary<string, string> _values =
        new(StringComparer.OrdinalIgnoreCase);

    private CommandOptions()
    {
    }

    public static CommandOptions Parse(string[] args)
    {
        var result = new CommandOptions();
        for (var index = 0; index < args.Length; index++)
        {
            var name = args[index];
            if (!name.StartsWith("--", StringComparison.Ordinal)
                || index + 1 >= args.Length)
            {
                throw new ArgumentException(
                    $"Expected --name value pair near '{name}'.");
            }

            if (!result._values.TryAdd(name, args[++index]))
            {
                throw new ArgumentException(
                    $"Option '{name}' was supplied more than once.");
            }
        }

        return result;
    }

    public string Require(string name) =>
        Get(name)
        ?? throw new ArgumentException(
            $"Required option '{name}' is missing.");

    public string? Get(string name) =>
        _values.GetValueOrDefault(name);

    public string Get(string name, string fallback) =>
        Get(name) ?? fallback;

    public void ValidateAllowed(IReadOnlySet<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var unknown = _values.Keys.FirstOrDefault(name =>
            !allowed.Contains(name));
        if (unknown is not null)
        {
            throw new ArgumentException(
                $"Option '{unknown}' is not valid for this command.");
        }
    }

    public bool GetBool(string name, bool fallback)
    {
        var raw = Get(name);
        if (raw is null)
        {
            return fallback;
        }

        return bool.TryParse(raw, out var value)
            ? value
            : throw new ArgumentException(
                $"{name} must be true or false.");
    }

    public int GetInt(
        string name,
        int fallback,
        int minimum,
        int maximum)
    {
        var raw = Get(name);
        if (raw is null)
        {
            return fallback;
        }

        if (!int.TryParse(
                raw,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var value)
            || value < minimum
            || value > maximum)
        {
            throw new ArgumentOutOfRangeException(
                name,
                $"{name} must be from {minimum} through {maximum}.");
        }

        return value;
    }

    public TEnum GetEnum<TEnum>(string name, TEnum fallback)
        where TEnum : struct, Enum
    {
        var raw = Get(name);
        if (raw is null)
        {
            return fallback;
        }

        if (raw.Any(char.IsDigit)
            || !Enum.TryParse<TEnum>(
                raw,
                ignoreCase: true,
                out var value)
            || !Enum.IsDefined(value))
        {
            throw new ArgumentException(
                $"Invalid {name} value '{raw}'.");
        }

        return value;
    }

    public IReadOnlyList<string>? GetCsv(string name)
    {
        var raw = Get(name);
        if (raw is null)
        {
            return null;
        }

        var values = raw.Split(',', StringSplitOptions.TrimEntries);
        if (values.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException(
                $"{name} must not contain empty entries.");
        }

        return values;
    }

    public IReadOnlyList<long>? GetLongCsv(string name)
    {
        var values = GetCsv(name);
        if (values is null)
        {
            return null;
        }

        var result = new List<long>();
        foreach (var raw in values)
        {
            if (!long.TryParse(
                    raw,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var value)
                || value <= 0)
            {
                throw new ArgumentException(
                    $"{name} contains invalid handle '{raw}'.");
            }

            result.Add(value);
        }

        return result;
    }

    public DateTimeOffset? GetDateTimeOffset(string name)
    {
        var raw = Get(name);
        if (raw is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var value)
                ? value
                : throw new ArgumentException(
                    $"{name} must be ISO-8601.");
    }
}
