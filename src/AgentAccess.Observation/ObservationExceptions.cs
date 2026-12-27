namespace AgentAccess.Observation;

public sealed class UiObservationValidationException : ArgumentException
{
    public UiObservationValidationException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed class UiObservationConflictException : InvalidOperationException
{
    public UiObservationConflictException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed class UiObservationWindowUnavailableException : InvalidOperationException
{
    public UiObservationWindowUnavailableException(string message)
        : base(message)
    {
    }
}
