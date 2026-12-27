using System.Diagnostics;
using System.Reflection;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;
using AgentAccess.Installation.Windows;

try
{
    if (args.Length != 2 || !string.Equals(args[0], "launch", StringComparison.Ordinal))
    {
        throw Failure("INSTALLATION_BOOTSTRAP_ARGUMENTS_INVALID");
    }
    var role = args[1] switch
    {
        "control-center" => PackageFileRole.ControlCenter,
        "secure-host" => PackageFileRole.SecureHost,
        "mcp" => PackageFileRole.McpAdapter,
        "cli" => PackageFileRole.ClientCli,
        "admin" => PackageFileRole.AdminCli,
        "agent-view" => PackageFileRole.AgentView,
        "approval-desk" => PackageFileRole.ApprovalDesk,
        _ => throw Failure("INSTALLATION_BOOTSTRAP_ROLE_INVALID")
    };
    var layout = WindowsInstallationRoots.CurrentUser();
    var active = new JsonActiveVersionStore(layout.ActiveRecordPath).Read()
        ?? throw Failure("INSTALLATION_NOT_INSTALLED");
    var verification = WindowsReleaseTrustProvider.CreatePackageServices(
        Assembly.GetExecutingAssembly(),
        layout);
    var package = await verification.Verifier.VerifyAsync(
            layout.VersionRoot(active.ActiveVersion),
            verification.Policy);
    if (!string.Equals(active.ActivePackageId, package.Manifest.PackageId, StringComparison.Ordinal)
        || !string.Equals(active.ActiveManifestSha256, package.ManifestSha256, StringComparison.OrdinalIgnoreCase))
    {
        throw Failure("INSTALLATION_ACTIVE_IDENTITY_MISMATCH");
    }
    var entry = package.Manifest.EntryPoints.SingleOrDefault(value => value.Role == role)
        ?? throw Failure("INSTALLATION_ENTRY_POINT_MISSING");
    var executable = Path.GetFullPath(Path.Combine(
        package.Root,
        InstallationPathPolicy.NormalizeManifestPath(entry.Path)
            .Replace('/', Path.DirectorySeparatorChar)));
    if (!InstallationLayout.IsWithin(executable, package.Root)
        || !File.Exists(executable))
    {
        throw Failure("INSTALLATION_ENTRY_POINT_MISSING");
    }
    var start = new ProcessStartInfo
    {
        FileName = executable,
        WorkingDirectory = package.Root,
        UseShellExecute = false
    };
    foreach (var argument in entry.Arguments ?? Array.Empty<string>())
    {
        start.ArgumentList.Add(argument);
    }
    using var process = Process.Start(start)
        ?? throw Failure("INSTALLATION_PROCESS_START_FAILED");
    await process.WaitForExitAsync();
    return process.ExitCode;
}
catch (InstallationContractException ex)
{
    Console.Error.WriteLine(ex.ErrorCode);
    return 2;
}
catch
{
    Console.Error.WriteLine("INSTALLATION_BOOTSTRAP_FAILED");
    return 3;
}

static InstallationContractException Failure(string code) =>
    new(code, "The AgentAccess bootstrap failed closed.");
