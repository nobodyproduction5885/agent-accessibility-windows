namespace AgentAccess.Installation.Contracts;

public sealed class InstallationContractException : Exception
{
    public InstallationContractException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public InstallationContractException(
        string errorCode,
        string message,
        Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
