using System.Text.Json.Serialization;

namespace AgentAccess.Installation.Contracts;

public static class AgentAccessInstallationVersion
{
    public const string ProductId = "AgentAccess";
    public const string ProductVersion = "0.9.0-dev";
    public const string ManifestSchema = "1.0";
    public const string SignatureSchema = "1.0";
    public const string ActiveRecordSchema = "1.0";
    public const string InstalledMcpSchema = "1.0";
    public const int MaximumManifestBytes = 4 * 1024 * 1024;
    public const int MaximumManifestFiles = 5_000;
    public const long MaximumPayloadBytes = 8L * 1024 * 1024 * 1024;
    public const int MaximumPathLength = 512;
    public const int MaximumIdentifierLength = 128;
    public const int MaximumVersionLength = 64;
    public const int MaximumSignerCertificateBytes = 64 * 1024;
    public const int MaximumSignatureBytes = 16 * 1024;
}

public enum PackageArchitecture
{
    X64,
    Arm64
}

public enum PackageFileRole
{
    Bootstrap,
    Setup,
    SecureHost,
    ProviderWorker,
    McpAdapter,
    ClientCli,
    AdminCli,
    AgentView,
    ApprovalDesk,
    ControlCenter,
    RuntimeLibrary,
    ConfigurationTemplate,
    Schema,
    Sbom
}

public enum SigningProfile
{
    Development,
    Production
}

public enum ManifestSignatureAlgorithm
{
    RsaSha256
}

public enum SetupOperation
{
    Install,
    Verify,
    Repair,
    Update,
    Rollback,
    Uninstall,
    PurgeUserData
}

public enum SetupStage
{
    Created,
    Locked,
    BundleVerified,
    Staged,
    StagedVerified,
    HealthChecked,
    Activated,
    ShortcutsCreated,
    Completed,
    RolledBack,
    Failed
}

public enum ControlCenterCommand
{
    RefreshHealth,
    StartRuntime,
    StopRuntime,
    RestartRuntime,
    OpenAgentView,
    OpenApprovalDesk,
    EnrollClient,
    RotateClientSecret,
    RevokeClient,
    CopyMcpConfiguration,
    VerifyInstallation,
    RepairInstallation,
    StageLocalUpdate,
    Rollback,
    Uninstall,
    ExportDiagnostics
}

public sealed record ReleaseManifestFile(
    [property: JsonRequired] string Path,
    [property: JsonRequired] PackageFileRole Role,
    [property: JsonRequired] long Size,
    [property: JsonRequired] string Sha256,
    bool AuthenticodeRequired = false);

public sealed record ReleaseEntryPoint(
    [property: JsonRequired] PackageFileRole Role,
    [property: JsonRequired] string Path,
    IReadOnlyList<string>? Arguments = null);

public sealed record ReleaseManifest(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string ProductId,
    [property: JsonRequired] string ProductVersion,
    [property: JsonRequired] string PackageId,
    [property: JsonRequired] PackageArchitecture Architecture,
    [property: JsonRequired] string SignerPolicyId,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    [property: JsonRequired] string MinimumRollbackVersion,
    [property: JsonRequired] int CompatibilityVersion,
    [property: JsonRequired] int StateMigrationVersion,
    [property: JsonRequired] string SbomPath,
    [property: JsonRequired] string SbomSha256,
    [property: JsonRequired] IReadOnlyList<ReleaseManifestFile> Files,
    [property: JsonRequired] IReadOnlyList<ReleaseEntryPoint> EntryPoints);

public sealed record SignerPolicy(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string PolicyId,
    [property: JsonRequired] SigningProfile Profile,
    [property: JsonRequired] string PublisherSubject,
    [property: JsonRequired] IReadOnlyList<string> AllowedCertificateThumbprints,
    [property: JsonRequired] IReadOnlyList<string> AllowedSignatureAlgorithms,
    [property: JsonRequired] IReadOnlyList<PackageFileRole> AuthenticodeRequiredRoles,
    bool RequireTimestamp,
    bool RequireOnlineRevocation,
    [property: JsonRequired] string MinimumProductVersion);

public sealed record ManifestSignatureEnvelope(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string PolicyId,
    [property: JsonRequired] string ManifestSha256,
    [property: JsonRequired] ManifestSignatureAlgorithm Algorithm,
    [property: JsonRequired] string SignerCertificateBase64,
    [property: JsonRequired] string SignatureBase64,
    [property: JsonRequired] DateTimeOffset SignedAtUtc,
    string? TimestampTokenBase64 = null);

public sealed record ActiveVersionRecord(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string ProductId,
    [property: JsonRequired] string ActiveVersion,
    [property: JsonRequired] string ActivePackageId,
    [property: JsonRequired] string ActiveManifestSha256,
    string? RollbackVersion,
    string? RollbackPackageId,
    string? RollbackManifestSha256,
    [property: JsonRequired] DateTimeOffset ActivatedAtUtc,
    [property: JsonRequired] long Generation);

public sealed record InstalledMcpConfiguration(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string BootstrapCommand,
    [property: JsonRequired] IReadOnlyList<string> Arguments,
    [property: JsonRequired] string PipeName,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string CredentialTarget,
    bool EnableActions = false);

public sealed record CredentialDescriptor(
    [property: JsonRequired] string Target,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string Purpose,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    DateTimeOffset? RotatedAtUtc = null);

public sealed record SetupRequest(
    [property: JsonRequired] SetupOperation Operation,
    string? BundlePath = null,
    bool ConfirmPurge = false);

public sealed record SetupResult(
    [property: JsonRequired] SetupOperation Operation,
    [property: JsonRequired] bool Succeeded,
    [property: JsonRequired] SetupStage FinalStage,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Message,
    string? ActiveVersion = null,
    string? RollbackVersion = null);

public sealed record ControlCenterCommandDescriptor(
    [property: JsonRequired] ControlCenterCommand Command,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired] bool RequiresConfirmation,
    [property: JsonRequired] bool RequiresBundle,
    [property: JsonRequired] bool MutatesInstallation);
