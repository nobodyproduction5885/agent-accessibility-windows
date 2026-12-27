using System.Security.Cryptography;
using System.Text.Json;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;
using AgentAccess.Installation.Windows;

if (args.Length is < 3 or > 5)
{
    Console.Error.WriteLine("RELEASE_TOOL_USAGE_INVALID");
    return 2;
}

try
{
    var command = args[0];
    var inputPath = Path.GetFullPath(args[1]);
    switch (command)
    {
        case "canonicalize-provenance" when args.Length == 3:
            {
                var record = InstallationJson.Deserialize<ReleaseProvenanceRecord>(
                    await ReadBoundedAsync(inputPath));
                var canonical = ReleaseTrustCanonicalizer.Canonicalize(record);
                await WriteAtomicAsync(Path.GetFullPath(args[2]), canonical);
                WriteSummary(
                    command,
                    Convert.ToHexString(SHA256.HashData(canonical))
                        .ToLowerInvariant(),
                    "RELEASE_PROVENANCE_ACCEPTED");
                return 0;
            }
        case "evaluate-promotion" when args.Length == 4:
            {
                var record = InstallationJson.Deserialize<ReleasePromotionRecord>(
                    await ReadBoundedAsync(inputPath));
                var evidence = InstallationJson.Deserialize<ReleasePromotionEvidence>(
                    await ReadBoundedAsync(Path.GetFullPath(args[2])));
                var decision = ReleasePromotionEvaluator.Evaluate(record, evidence);
                var canonical = ReleaseTrustCanonicalizer.Canonicalize(record);
                await WriteAtomicAsync(Path.GetFullPath(args[3]), canonical);
                WriteSummary(
                    command,
                    Convert.ToHexString(SHA256.HashData(canonical))
                        .ToLowerInvariant(),
                    decision.Code);
                return 0;
            }
        case "verify-package" when args.Length == 4:
            {
                var packageRoot = inputPath;
                var policyPath = Path.GetFullPath(args[2]);
                var stateRoot = Path.GetFullPath(args[3]);
                var layout = InstallationLayout.Create(
                    stateRoot + ".product",
                    stateRoot);
                var services = WindowsReleaseTrustProvider
                    .CreatePackageServicesFromDirectory(
                        policyPath,
                        layout);
                var package = await services.Verifier.VerifyAsync(
                    packageRoot,
                    services.Policy);
                Console.WriteLine(JsonSerializer.Serialize(
                    new
                    {
                        command,
                        package.Manifest.ProductVersion,
                        package.Manifest.PackageId,
                        architecture = JsonNamingPolicy.CamelCase.ConvertName(
                            package.Manifest.Architecture.ToString()),
                        package.ManifestSha256,
                        signerProfile = JsonNamingPolicy.CamelCase.ConvertName(
                            services.Policy.Profile.ToString()),
                        package.SignerIdentity,
                        package.TimestampSignerIdentity,
                        package.TrustedSigningTimeUtc,
                        releaseTrust = package.ReleaseTrust
                    },
                    InstallationJson.Options));
                return 0;
            }
        case "initialize-trust-state" when args.Length is 4 or 5:
            {
                var authority = InstallationJson.Deserialize<ReleasePolicyAuthority>(
                    await ReadBoundedAsync(Path.GetFullPath(args[2])));
                var envelope = InstallationJson
                    .Deserialize<AuthenticatedProductionSignerPolicy>(
                        await ReadBoundedAsync(Path.GetFullPath(args[3])));
                var revocation = args.Length == 5
                    ? InstallationJson.Deserialize<SignerRevocationRecord>(
                        await ReadBoundedAsync(Path.GetFullPath(args[4])))
                    : null;
                var store = new JsonReleaseTrustStore(inputPath);
                if (!store.IsEstablished)
                {
                    ReleaseTrustInitializationPolicy
                        .EnsureNoPublishedSnapshotResidue(inputPath);
                }
                var snapshot = store.Initialize(
                    authority,
                    envelope,
                    revocation,
                    DateTimeOffset.UtcNow);
                WriteTrustSummary(command, snapshot.State);
                return 0;
            }
        case "accept-policy" when args.Length == 4:
            {
                var authority = InstallationJson.Deserialize<ReleasePolicyAuthority>(
                    await ReadBoundedAsync(Path.GetFullPath(args[2])));
                var envelope = InstallationJson
                    .Deserialize<AuthenticatedProductionSignerPolicy>(
                        await ReadBoundedAsync(Path.GetFullPath(args[3])));
                var snapshot = new JsonReleaseTrustStore(inputPath).AcceptPolicy(
                    authority,
                    envelope,
                    DateTimeOffset.UtcNow);
                WriteTrustSummary(command, snapshot.State);
                return 0;
            }
        case "accept-revocation" when args.Length == 4:
            {
                var authority = InstallationJson.Deserialize<ReleasePolicyAuthority>(
                    await ReadBoundedAsync(Path.GetFullPath(args[2])));
                var revocation = InstallationJson
                    .Deserialize<SignerRevocationRecord>(
                        await ReadBoundedAsync(Path.GetFullPath(args[3])));
                var snapshot = new JsonReleaseTrustStore(inputPath)
                    .AcceptRevocation(
                        authority,
                        revocation,
                        DateTimeOffset.UtcNow);
                WriteTrustSummary(command, snapshot.State);
                return 0;
            }
        default:
            Console.Error.WriteLine("RELEASE_TOOL_USAGE_INVALID");
            return 2;
    }
}
catch (InstallationContractException ex)
{
    Console.Error.WriteLine(ex.ErrorCode);
    return 1;
}
catch (Exception)
{
    Console.Error.WriteLine("RELEASE_TOOL_FAILED");
    return 1;
}

static async Task<byte[]> ReadBoundedAsync(string path)
{
    var info = new FileInfo(path);
    if (!info.Exists
        || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
        || info.Length is < 1 or > 4 * 1024 * 1024)
    {
        throw new InstallationContractException(
            "RELEASE_TOOL_INPUT_INVALID",
            "The release-tool input is unavailable or outside bounds.");
    }
    return await File.ReadAllBytesAsync(path);
}

static void WriteTrustSummary(string command, ReleaseTrustState state)
{
    Console.WriteLine(JsonSerializer.Serialize(
        new
        {
            command,
            state.ActivePolicyId,
            state.ActivePolicyGeneration,
            state.HighestRevocationRevision,
            code = command switch
            {
                "initialize-trust-state" =>
                    "RELEASE_TRUST_STATE_INITIALIZED",
                "accept-policy" => "RELEASE_POLICY_ACCEPTED",
                _ => "RELEASE_REVOCATION_ACCEPTED"
            }
        },
        InstallationJson.Options));
}

static async Task WriteAtomicAsync(string path, byte[] bytes)
{
    var parent = Path.GetDirectoryName(path)
        ?? throw new InstallationContractException(
            "RELEASE_TOOL_OUTPUT_INVALID",
            "The release-tool output path is invalid.");
    Directory.CreateDirectory(parent);
    var temporary = Path.Combine(
        parent,
        $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
    try
    {
        await File.WriteAllBytesAsync(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }
    finally
    {
        if (File.Exists(temporary))
        {
            File.Delete(temporary);
        }
    }
}

static void WriteSummary(string command, string sha256, string code)
{
    Console.WriteLine(JsonSerializer.Serialize(
        new
        {
            command,
            sha256,
            code
        },
        InstallationJson.Options));
}
