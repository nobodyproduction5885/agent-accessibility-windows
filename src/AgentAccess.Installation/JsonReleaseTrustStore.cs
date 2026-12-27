using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public sealed record ReleaseTrustSnapshot(
    ReleasePolicyAuthority Authority,
    AuthenticatedProductionSignerPolicy PolicyEnvelope,
    ReleaseTrustState State,
    SignerRevocationRecord? Revocation);

public sealed class JsonReleaseTrustStore
{
    public const string AuthorityFileName = "release-policy-authority.json";
    public const string PolicyFileName =
        "production-signer-policy-envelope.json";
    public const string StateFileName = "state.json";
    public const string RevocationFileName = "signer-revocation.json";

    private const string PointerFileName = "current.json";
    private const string WatermarkFileName = "established.json";
    private const string SnapshotDirectoryName = "snapshots";
    private const int MaximumDocumentBytes = 1024 * 1024;
    private const int MaximumSnapshots = 64;
    private readonly string _root;
    private readonly string _snapshotRoot;
    private readonly string _pointerPath;
    private readonly string _watermarkPath;
    private readonly string _lockPath;

    public JsonReleaseTrustStore(string root)
    {
        _root = InstallationFileSafety.NormalizeAbsoluteRoot(
            root,
            nameof(root));
        if (string.Equals(
                _root,
                Path.GetPathRoot(_root)?.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            throw Failure("RELEASE_TRUST_STATE_PATH_INVALID");
        }

        _snapshotRoot = Path.Combine(_root, SnapshotDirectoryName);
        _pointerPath = Path.Combine(_root, PointerFileName);
        _watermarkPath = Path.Combine(_root, WatermarkFileName);
        _lockPath = Path.Combine(_root, ".trust-state.lock");
    }

    public bool IsEstablished =>
        File.Exists(_pointerPath) || File.Exists(_watermarkPath);

    public ReleaseTrustSnapshot ReadRequired()
    {
        using var lease = AcquireLock();
        return ReadEstablishedSnapshotUnsafe(out _);
    }

    public ReleaseTrustSnapshot Initialize(
        ReleasePolicyAuthority authority,
        AuthenticatedProductionSignerPolicy policyEnvelope,
        SignerRevocationRecord? revocation,
        DateTimeOffset now)
    {
        using var lease = AcquireLock();
        var existingPointer = ReadPointerUnsafe(required: false);
        var existingWatermark = ReadWatermarkUnsafe(required: false);
        if (existingPointer is not null || existingWatermark is not null)
        {
            throw Failure(existingPointer is not null
                    && existingWatermark is not null
                ? "RELEASE_TRUST_STATE_ALREADY_INITIALIZED"
                : "RELEASE_TRUST_STATE_MISSING");
        }

        ReleaseTrustValidators.ValidateReleasePolicyAuthority(authority);
        var state = ReleasePolicyAuthenticator.AcceptPolicy(
            null,
            policyEnvelope,
            authority,
            now);
        if (revocation is not null)
        {
            state = ReleasePolicyAuthenticator.AcceptRevocation(
                state,
                revocation,
                authority,
                now);
        }
        else if (authority.MinimumRevocationRevision > 0)
        {
            throw Failure("RELEASE_REVOCATION_RECORD_REQUIRED");
        }

        var snapshot = new ReleaseTrustSnapshot(
            authority,
            policyEnvelope,
            state,
            revocation);
        ValidateSnapshot(snapshot);
        PublishUnsafe(snapshot, expectedSnapshotId: null);
        return snapshot;
    }

    public ReleaseTrustSnapshot AcceptPolicy(
        ReleasePolicyAuthority authority,
        AuthenticatedProductionSignerPolicy policyEnvelope,
        DateTimeOffset now)
    {
        using var lease = AcquireLock();
        var current = ReadEstablishedSnapshotUnsafe(out var pointer);
        EnsureSameAuthority(current.Authority, authority);
        var state = ReleasePolicyAuthenticator.AcceptPolicy(
            current.State,
            policyEnvelope,
            current.Authority,
            now);
        var snapshot = current with
        {
            PolicyEnvelope = policyEnvelope,
            State = state
        };
        ValidateSnapshot(snapshot);
        PublishUnsafe(snapshot, pointer.SnapshotId);
        return snapshot;
    }

    public ReleaseTrustSnapshot AcceptRevocation(
        ReleasePolicyAuthority authority,
        SignerRevocationRecord revocation,
        DateTimeOffset now)
    {
        using var lease = AcquireLock();
        var current = ReadEstablishedSnapshotUnsafe(out var pointer);
        EnsureSameAuthority(current.Authority, authority);
        var state = ReleasePolicyAuthenticator.AcceptRevocation(
            current.State,
            revocation,
            current.Authority,
            now);
        var snapshot = current with
        {
            State = state,
            Revocation = revocation
        };
        ValidateSnapshot(snapshot);
        PublishUnsafe(snapshot, pointer.SnapshotId);
        return snapshot;
    }

    public static bool SameAuthority(
        ReleasePolicyAuthority left,
        ReleasePolicyAuthority right) =>
        string.Equals(left.SchemaVersion, right.SchemaVersion, StringComparison.Ordinal)
        && string.Equals(left.AuthorityId, right.AuthorityId, StringComparison.Ordinal)
        && string.Equals(left.AuthoritySubject, right.AuthoritySubject, StringComparison.OrdinalIgnoreCase)
        && left.MinimumRsaKeySizeBits == right.MinimumRsaKeySizeBits
        && left.MinimumPolicyGeneration == right.MinimumPolicyGeneration
        && left.MinimumRevocationRevision == right.MinimumRevocationRevision
        && SameSet(left.AllowedCertificateThumbprints, right.AllowedCertificateThumbprints)
        && SameSet(left.AllowedSignatureAlgorithms, right.AllowedSignatureAlgorithms);

    private void PublishUnsafe(
        ReleaseTrustSnapshot snapshot,
        string? expectedSnapshotId)
    {
        var snapshotCount = Directory.Exists(_snapshotRoot)
            ? Directory.EnumerateDirectories(_snapshotRoot).Take(
                MaximumSnapshots + 1).Count()
            : 0;
        if (snapshotCount >= MaximumSnapshots)
        {
            throw Failure("RELEASE_TRUST_STATE_HISTORY_LIMIT");
        }

        Directory.CreateDirectory(_snapshotRoot);
        EnsureSafeDirectory(_root);
        EnsureSafeDirectory(_snapshotRoot);
        var snapshotId = $"g{snapshot.State.ActivePolicyGeneration:D8}-r{snapshot.State.HighestRevocationRevision:D20}-{Guid.NewGuid():N}";
        var staging = Path.Combine(_snapshotRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        var published = Path.Combine(_snapshotRoot, snapshotId);
        try
        {
            Directory.CreateDirectory(staging);
            WriteDocument(Path.Combine(staging, AuthorityFileName), snapshot.Authority);
            WriteDocument(Path.Combine(staging, PolicyFileName), snapshot.PolicyEnvelope);
            WriteDocument(Path.Combine(staging, StateFileName), snapshot.State);
            if (snapshot.Revocation is not null)
            {
                WriteDocument(
                    Path.Combine(staging, RevocationFileName),
                    snapshot.Revocation);
            }

            Directory.Move(staging, published);
            var current = ReadPointerUnsafe(required: false);
            var watermark = ReadWatermarkUnsafe(required: false);
            if (!string.Equals(
                    current?.SnapshotId,
                    expectedSnapshotId,
                    StringComparison.Ordinal)
                || expectedSnapshotId is null && watermark is not null
                || expectedSnapshotId is not null
                    && (watermark is null
                        || current is null
                        || watermark.PolicyGeneration
                            != current.PolicyGeneration
                        || watermark.RevocationRevision
                            != current.RevocationRevision))
            {
                throw Failure("RELEASE_TRUST_STATE_CONFLICT");
            }

            var nextPointer = new TrustPointer(
                AgentAccessReleaseTrustVersion.Schema,
                snapshotId,
                snapshot.State.ActivePolicyGeneration,
                snapshot.State.HighestRevocationRevision);
            WriteWatermarkAtomic(new TrustWatermark(
                nextPointer.SchemaVersion,
                nextPointer.PolicyGeneration,
                nextPointer.RevocationRevision));
            WritePointerAtomic(nextPointer);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private ReleaseTrustSnapshot ReadSnapshotUnsafe(TrustPointer pointer)
    {
        ValidatePointer(pointer);
        var directory = Path.GetFullPath(Path.Combine(
            _snapshotRoot,
            pointer.SnapshotId));
        if (!InstallationLayout.IsWithin(directory, _snapshotRoot)
            || !Directory.Exists(directory))
        {
            throw Failure("RELEASE_TRUST_STATE_MISSING");
        }
        EnsureSafeDirectory(directory);
        if (!File.Exists(Path.Combine(directory, StateFileName)))
        {
            throw Failure("RELEASE_TRUST_STATE_MISSING");
        }
        if (!File.Exists(Path.Combine(directory, AuthorityFileName))
            || !File.Exists(Path.Combine(directory, PolicyFileName)))
        {
            throw Failure("RELEASE_TRUST_RESOURCE_MISSING");
        }
        var authority = ReadDocument<ReleasePolicyAuthority>(
            Path.Combine(directory, AuthorityFileName));
        var envelope = ReadDocument<AuthenticatedProductionSignerPolicy>(
            Path.Combine(directory, PolicyFileName));
        var state = ReadDocument<ReleaseTrustState>(
            Path.Combine(directory, StateFileName));
        var revocationPath = Path.Combine(directory, RevocationFileName);
        if (state.HighestRevocationRevision > 0
            && !File.Exists(revocationPath))
        {
            throw Failure("RELEASE_REVOCATION_RECORD_REQUIRED");
        }
        var revocation = File.Exists(revocationPath)
            ? ReadDocument<SignerRevocationRecord>(revocationPath)
            : null;
        var snapshot = new ReleaseTrustSnapshot(
            authority,
            envelope,
            state,
            revocation);
        ValidateSnapshot(snapshot);
        if (pointer.PolicyGeneration != state.ActivePolicyGeneration
            || pointer.RevocationRevision != state.HighestRevocationRevision)
        {
            throw Failure("RELEASE_TRUST_STATE_ROLLBACK");
        }
        return snapshot;
    }

    private ReleaseTrustSnapshot ReadEstablishedSnapshotUnsafe(
        out TrustPointer pointer)
    {
        var watermark = ReadWatermarkUnsafe(required: true)!;
        pointer = ReadPointerUnsafe(required: true)!;
        if (watermark.PolicyGeneration != pointer.PolicyGeneration
            || watermark.RevocationRevision != pointer.RevocationRevision)
        {
            throw Failure("RELEASE_TRUST_STATE_ROLLBACK");
        }
        return ReadSnapshotUnsafe(pointer);
    }

    private TrustPointer? ReadPointerUnsafe(bool required)
    {
        if (!File.Exists(_pointerPath))
        {
            if (required)
            {
                throw Failure("RELEASE_TRUST_STATE_MISSING");
            }
            return null;
        }
        return ReadDocument<TrustPointer>(_pointerPath);
    }

    private TrustWatermark? ReadWatermarkUnsafe(bool required)
    {
        if (!File.Exists(_watermarkPath))
        {
            if (required)
            {
                throw Failure("RELEASE_TRUST_STATE_MISSING");
            }
            return null;
        }
        var watermark = ReadDocument<TrustWatermark>(_watermarkPath);
        if (!string.Equals(
                watermark.SchemaVersion,
                AgentAccessReleaseTrustVersion.Schema,
                StringComparison.Ordinal)
            || watermark.PolicyGeneration < 1
            || watermark.RevocationRevision < 0)
        {
            throw Failure("RELEASE_TRUST_STATE_INVALID");
        }
        return watermark;
    }

    private void WritePointerAtomic(TrustPointer pointer)
    {
        WriteAtomic(_pointerPath, PointerFileName, pointer);
    }

    private void WriteWatermarkAtomic(TrustWatermark watermark)
    {
        WriteAtomic(_watermarkPath, WatermarkFileName, watermark);
    }

    private void WriteAtomic<T>(string path, string name, T value)
    {
        var temporary = Path.Combine(
            _root,
            $".{name}.{Guid.NewGuid():N}.tmp");
        try
        {
            WriteDocument(temporary, value);
            if (File.Exists(path))
            {
                File.Replace(temporary, path, null);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private T ReadDocument<T>(string path)
    {
        InstallationFileSafety.EnsurePathWithoutReparsePoints(
            path,
            _root,
            requireExists: true);
        var info = new FileInfo(path);
        if (info.Length is < 1 or > MaximumDocumentBytes)
        {
            throw Failure("RELEASE_TRUST_STATE_INVALID");
        }
        try
        {
            return InstallationJson.Deserialize<T>(File.ReadAllBytes(path));
        }
        catch (InstallationContractException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            throw new InstallationContractException(
                "RELEASE_TRUST_STATE_INVALID",
                "The release trust snapshot failed closed.",
                ex);
        }
    }

    private static void WriteDocument<T>(string path, T value)
    {
        var json = JsonSerializer.Serialize(
            value,
            InstallationJson.CreateOptions(writeIndented: true));
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            16 * 1024,
            FileOptions.WriteThrough);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(json);
        writer.Write(Environment.NewLine);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static void ValidateSnapshot(ReleaseTrustSnapshot snapshot)
    {
        ReleaseTrustValidators.ValidateReleasePolicyAuthority(
            snapshot.Authority);
        ReleaseTrustValidators.ValidateAuthenticatedProductionSignerPolicy(
            snapshot.PolicyEnvelope);
        ReleaseTrustValidators.ValidateReleaseTrustState(snapshot.State);
        var policy = ReleasePolicyAuthenticator.VerifyPolicySignature(
            snapshot.PolicyEnvelope,
            snapshot.Authority);
        if (!policy.Trusted)
        {
            throw Failure(policy.Code);
        }
        if (snapshot.State.ActivePolicyGeneration
                != snapshot.PolicyEnvelope.Policy.Generation
            || !string.Equals(
                snapshot.State.ActivePolicyId,
                snapshot.PolicyEnvelope.Policy.PolicyId,
                StringComparison.Ordinal))
        {
            throw Failure("RELEASE_TRUST_STATE_ROLLBACK");
        }
        if (snapshot.State.HighestRevocationRevision > 0)
        {
            if (snapshot.Revocation is null)
            {
                throw Failure("RELEASE_REVOCATION_RECORD_REQUIRED");
            }
            var revocation = ReleasePolicyAuthenticator
                .VerifyRevocationSignature(
                    snapshot.Revocation,
                    snapshot.Authority);
            if (!revocation.Trusted)
            {
                throw Failure(revocation.Code);
            }
            if (snapshot.Revocation.Revision
                != snapshot.State.HighestRevocationRevision)
            {
                throw Failure("RELEASE_REVOCATION_STATE_MISMATCH");
            }
        }
        else if (snapshot.Revocation is not null)
        {
            throw Failure("RELEASE_REVOCATION_STATE_MISMATCH");
        }
        if (snapshot.State.HighestRevocationRevision
            < snapshot.Authority.MinimumRevocationRevision)
        {
            throw Failure("RELEASE_TRUST_STATE_ROLLBACK");
        }
    }

    private static void ValidatePointer(TrustPointer pointer)
    {
        if (!string.Equals(
                pointer.SchemaVersion,
                AgentAccessReleaseTrustVersion.Schema,
                StringComparison.Ordinal)
            || pointer.SnapshotId is not { Length: >= 1 and <= 128 }
            || pointer.SnapshotId.Any(value =>
                !char.IsAsciiLetterOrDigit(value) && value is not '-' and not '_')
            || pointer.PolicyGeneration < 1
            || pointer.RevocationRevision < 0)
        {
            throw Failure("RELEASE_TRUST_STATE_INVALID");
        }
    }

    private static void EnsureSameAuthority(
        ReleasePolicyAuthority current,
        ReleasePolicyAuthority supplied)
    {
        ReleaseTrustValidators.ValidateReleasePolicyAuthority(supplied);
        if (!SameAuthority(current, supplied))
        {
            throw Failure("RELEASE_POLICY_AUTHORITY_REJECTED");
        }
    }

    private static bool SameSet(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right) =>
        left.Count == right.Count
        && left.All(value => right.Contains(
            value,
            StringComparer.OrdinalIgnoreCase));

    private void EnsureSafeDirectory(string path) =>
        InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
            path,
            _root,
            requireExists: true);

    private FileStream AcquireLock()
    {
        Directory.CreateDirectory(_root);
        EnsureSafeDirectory(_root);
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            try
            {
                return new FileStream(
                    _lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.WriteThrough);
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException)
            {
                throw new InstallationContractException(
                    "RELEASE_TRUST_STATE_LOCK_FAILED",
                    "The release trust state lock failed closed.",
                    ex);
            }
        }
    }

    private static InstallationContractException Failure(string code) =>
        new(code, "The persistent release trust state failed closed.");

    private sealed record TrustPointer(
        [property: JsonRequired] string SchemaVersion,
        [property: JsonRequired] string SnapshotId,
        [property: JsonRequired] int PolicyGeneration,
        [property: JsonRequired] long RevocationRevision);

    private sealed record TrustWatermark(
        [property: JsonRequired] string SchemaVersion,
        [property: JsonRequired] int PolicyGeneration,
        [property: JsonRequired] long RevocationRevision);
}
