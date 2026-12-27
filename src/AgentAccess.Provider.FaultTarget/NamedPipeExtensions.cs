using System.IO.Pipes;

internal static class NamedPipeExtensions
{
    public static Task ConnectAsync(
        this NamedPipeClientStream pipe,
        TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        if (timeout <= TimeSpan.Zero
            || timeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        return pipe.ConnectAsync(
            checked((int)Math.Ceiling(timeout.TotalMilliseconds)));
    }
}
