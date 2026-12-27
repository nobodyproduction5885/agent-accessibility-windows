using System.Security.Cryptography;
using System.Text;
using AgentAccess.Credentials;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Onboarding;

public sealed class AgentAccessOnboardingService
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);
    private readonly IAgentAccessEnrollmentAuthority _authority;
    private readonly ICredentialVault _credentials;
    private readonly AgentAccessInstalledMcpConfigurationStore
        _configurationStore;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AgentAccessOnboardingService(
        IAgentAccessEnrollmentAuthority authority,
        ICredentialVault credentials,
        AgentAccessInstalledMcpConfigurationStore configurationStore)
    {
        _authority = authority
            ?? throw new ArgumentNullException(nameof(authority));
        _credentials = credentials
            ?? throw new ArgumentNullException(nameof(credentials));
        _configurationStore = configurationStore
            ?? throw new ArgumentNullException(nameof(configurationStore));
    }

    public async Task<AgentAccessOnboardingResult> EnrollAsync(
        AgentAccessOnboardingRequest request,
        CancellationToken cancellationToken = default)
    {
        var validated = AgentAccessOnboardingValidation.ValidateRequest(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? clientId = null;
        string? credentialTarget = null;
        string? bindingId = null;
        var grantIds = new List<string>();
        var clientCreated = false;
        var credentialWritten = false;
        var configurationWritten = false;
        try
        {
            var issued = _authority.CreateClient(
                validated.DisplayName,
                validated.ExpiresAtUtc);
            clientId = AgentAccessCredentialTargetPolicy.NormalizeClientId(
                issued.ClientId);
            if (!AgentAccessCredentialTargetPolicy.IsSecret(issued.Secret))
            {
                throw Failure("ONBOARDING_ISSUED_CLIENT_INVALID");
            }
            clientCreated = true;

            bindingId = _authority.CreateWindowsIdentityBinding(
                clientId,
                validated.ClientExecutablePath,
                validated.ClientExecutableSha256,
                "AgentAccess installed onboarding",
                validated.ExpiresAtUtc);
            if (!IsAuthorityId(bindingId, "binding_"))
            {
                throw Failure("ONBOARDING_BINDING_INVALID");
            }

            var createdGrants = _authority.CreateProfileGrants(
                clientId,
                validated.Profile)
                ?? throw Failure("ONBOARDING_GRANTS_INVALID");
            foreach (var grantId in createdGrants)
            {
                if (!IsAuthorityId(grantId, "grant_")
                    || grantIds.Contains(grantId, StringComparer.Ordinal))
                {
                    throw Failure("ONBOARDING_GRANTS_INVALID");
                }
                grantIds.Add(grantId);
            }
            if (grantIds.Count is < 1 or > 16)
            {
                throw Failure("ONBOARDING_GRANTS_INVALID");
            }

            credentialTarget = AgentAccessCredentialTargetPolicy
                .TargetForClient(clientId);
            var descriptor = new CredentialDescriptor(
                credentialTarget,
                clientId,
                "Installed AgentAccess MCP client",
                DateTimeOffset.UtcNow);
            var secretBytes = StrictUtf8.GetBytes(issued.Secret);
            try
            {
                await _credentials.WriteAsync(
                    descriptor,
                    secretBytes,
                    cancellationToken).ConfigureAwait(false);
                credentialWritten = true;
                using var stored = await _credentials.ReadAsync(
                    credentialTarget,
                    cancellationToken).ConfigureAwait(false)
                    ?? throw Failure("ONBOARDING_CREDENTIAL_MISSING");
                var storedSecret = StrictUtf8.GetString(stored.Bytes.Span);
                if (!_authority.Authenticate(clientId, storedSecret))
                {
                    throw Failure("ONBOARDING_AUTHENTICATION_FAILED");
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }

            var configuration = McpInstalledConfigurationBuilder.Create(
                validated.BootstrapCommand,
                validated.PipeName,
                clientId,
                credentialTarget,
                validated.EnableActions);
            var configurationPath = await _configurationStore.WriteAsync(
                configuration,
                cancellationToken).ConfigureAwait(false);
            configurationWritten = true;

            return new AgentAccessOnboardingResult(
                clientId,
                bindingId,
                grantIds.ToArray(),
                credentialTarget,
                configurationPath,
                validated.Profile,
                validated.EnableActions,
                _authority.CurrentRevision);
        }
        catch (OperationCanceledException)
        {
            if (!await RollbackAsync(
                    clientId,
                    credentialTarget,
                    clientCreated,
                    bindingId,
                    grantIds,
                    credentialWritten,
                    configurationWritten).ConfigureAwait(false))
            {
                throw Failure("ONBOARDING_RECOVERY_REQUIRED");
            }
            throw;
        }
        catch (Exception ex)
        {
            var rollback = await RollbackAsync(
                clientId,
                credentialTarget,
                clientCreated,
                bindingId,
                grantIds,
                credentialWritten,
                configurationWritten).ConfigureAwait(false);
            if (!rollback)
            {
                throw new AgentAccessOnboardingException(
                    "ONBOARDING_RECOVERY_REQUIRED",
                    "Enrollment failed and requires explicit recovery.",
                    ex);
            }
            if (ex is AgentAccessOnboardingException onboarding)
            {
                throw new AgentAccessOnboardingException(
                    onboarding.ErrorCode,
                    onboarding.Message,
                    onboarding);
            }
            throw new AgentAccessOnboardingException(
                "ONBOARDING_FAILED",
                "AgentAccess client enrollment failed closed.",
                ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentAccessRotationResult> RotateAsync(
        string clientId,
        CancellationToken cancellationToken = default)
    {
        var normalized = AgentAccessCredentialTargetPolicy
            .NormalizeClientId(clientId);
        var target = AgentAccessCredentialTargetPolicy.TargetForClient(normalized);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secret = _authority.RotateClientSecret(normalized);
            if (!AgentAccessCredentialTargetPolicy.IsSecret(secret))
            {
                throw Failure("ONBOARDING_ROTATION_INVALID");
            }

            var bytes = StrictUtf8.GetBytes(secret);
            try
            {
                var descriptor = new CredentialDescriptor(
                    target,
                    normalized,
                    "Installed AgentAccess MCP client",
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow);
                await _credentials.WriteAsync(
                    descriptor,
                    bytes,
                    cancellationToken).ConfigureAwait(false);
                using var stored = await _credentials.ReadAsync(
                    target,
                    cancellationToken).ConfigureAwait(false)
                    ?? throw Failure("ONBOARDING_ROTATION_REQUIRED");
                var storedSecret = StrictUtf8.GetString(stored.Bytes.Span);
                if (!_authority.Authenticate(normalized, storedSecret))
                {
                    throw Failure("ONBOARDING_ROTATION_REQUIRED");
                }
            }
            catch (Exception ex)
            {
                _authority.DisableClient(normalized);
                await _credentials.DeleteAsync(target, CancellationToken.None)
                    .ConfigureAwait(false);
                throw new AgentAccessOnboardingException(
                    "ONBOARDING_ROTATION_REQUIRED",
                    "Credential rotation requires explicit recovery.",
                    ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            return new AgentAccessRotationResult(
                normalized,
                target,
                _authority.CurrentRevision);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisableAsync(
        string clientId,
        CancellationToken cancellationToken = default)
    {
        var normalized = AgentAccessCredentialTargetPolicy
            .NormalizeClientId(clientId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _authority.DisableClient(normalized);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(
        string clientId,
        bool deleteProtectedCredential,
        CancellationToken cancellationToken = default)
    {
        var normalized = AgentAccessCredentialTargetPolicy
            .NormalizeClientId(clientId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _authority.DisableClient(normalized);
            _authority.DeleteClient(normalized);
            _ = _configurationStore.Delete(normalized);
            if (deleteProtectedCredential)
            {
                await _credentials.DeleteAsync(
                    AgentAccessCredentialTargetPolicy.TargetForClient(normalized),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> RollbackAsync(
        string? clientId,
        string? credentialTarget,
        bool clientCreated,
        string? bindingId,
        IReadOnlyList<string> grantIds,
        bool credentialWritten,
        bool configurationWritten)
    {
        var succeeded = true;
        if (configurationWritten && clientId is not null)
        {
            try
            {
                _ = _configurationStore.Delete(clientId);
            }
            catch
            {
                succeeded = false;
            }
        }
        if (credentialWritten && credentialTarget is not null)
        {
            try
            {
                await _credentials.DeleteAsync(
                    credentialTarget,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                succeeded = false;
            }
        }
        foreach (var grantId in grantIds.Reverse())
        {
            try
            {
                _authority.DeleteGrant(grantId);
            }
            catch
            {
                succeeded = false;
            }
        }
        if (bindingId is not null)
        {
            try
            {
                _authority.DeleteWindowsIdentityBinding(bindingId);
            }
            catch
            {
                succeeded = false;
            }
        }
        if (clientCreated && clientId is not null)
        {
            try
            {
                _authority.DisableClient(clientId);
                _authority.DeleteClient(clientId);
            }
            catch
            {
                succeeded = false;
            }
        }
        return succeeded;
    }

    private static bool IsAuthorityId(string? value, string prefix) =>
        value is { Length: >= 34 and <= 96 }
        && value.StartsWith(prefix, StringComparison.Ordinal)
        && value[prefix.Length..].All(char.IsAsciiHexDigit);

    private static AgentAccessOnboardingException Failure(string code) =>
        new(code, "AgentAccess onboarding failed closed.");
}
