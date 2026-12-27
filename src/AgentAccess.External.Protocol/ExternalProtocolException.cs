namespace AgentAccess.External.Protocol;

public sealed class ExternalProtocolException : Exception
{
    public ExternalProtocolException(
        string errorCode,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (!ExternalProtocolValidator.IsBoundedCode(errorCode))
        {
            throw new ArgumentException(
                "External error code is invalid.",
                nameof(errorCode));
        }

        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
