namespace AgentAccess.Provider.Protocol;

public sealed class ProviderProtocolException : Exception
{
    public ProviderProtocolException(string errorCode, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    public ProviderProtocolException(
        string errorCode,
        string message,
        Exception innerException)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed class ProviderRequestTimeoutException : TimeoutException
{
    public ProviderRequestTimeoutException(
        string requestId,
        ProviderOperation operation,
        TimeSpan timeout)
        : base(
            $"Provider request '{requestId}' for '{operation}' exceeded "
            + $"the {timeout.TotalMilliseconds:0} ms deadline.")
    {
        RequestId = requestId;
        Operation = operation;
        Timeout = timeout;
    }

    public string RequestId { get; }
    public ProviderOperation Operation { get; }
    public TimeSpan Timeout { get; }
}
