using System.Diagnostics;
using AgentAccess.Core;

namespace AgentAccess.Provider.Supervisor;

public sealed record ProviderPackageIdentityVerification(
    bool Verified,
    string FailureCode);

public interface IProviderPackageIdentityVerifier
{
    ProviderPackageIdentityVerification Verify(string workerExecutablePath);
}

public sealed class ProviderFilePackageIdentityVerifier :
    IProviderPackageIdentityVerifier
{
    public ProviderPackageIdentityVerification Verify(
        string workerExecutablePath)
    {
        try
        {
            var fullPath = ProviderWorkerLocator.Validate(
                workerExecutablePath,
                requireApplicationDirectory: false);
            var version = FileVersionInfo.GetVersionInfo(fullPath);
            var verified = string.Equals(
                    version.ProductName,
                    "AgentAccess.Provider.Worker",
                    StringComparison.Ordinal)
                && version.ProductVersion?.StartsWith(
                    AgentAccessVersion.Product,
                    StringComparison.Ordinal) == true;
            return new ProviderPackageIdentityVerification(
                verified,
                verified
                    ? string.Empty
                    : "PROVIDER_PACKAGE_IDENTITY_INVALID");
        }
        catch
        {
            return new ProviderPackageIdentityVerification(
                false,
                "PROVIDER_PACKAGE_IDENTITY_INVALID");
        }
    }
}
