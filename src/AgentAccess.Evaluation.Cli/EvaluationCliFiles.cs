using AgentAccess.Evaluation.Contracts;

internal static class EvaluationCliFiles
{
    private const int MaximumFileBytes = 16 * 1024 * 1024;

    public static async Task<byte[]> ReadBoundedAsync(string path)
    {
        var fullPath = Path.GetFullPath(path);
        EnsureNoReparseAncestors(fullPath);
        var info = new FileInfo(fullPath);
        if (!info.Exists
            || info.Attributes.HasFlag(FileAttributes.Directory)
            || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || info.Length is < 1 or > MaximumFileBytes)
        {
            throw Failure("EVALUATION_CLI_INPUT_INVALID");
        }
        return await File.ReadAllBytesAsync(fullPath).ConfigureAwait(false);
    }

    public static Task WriteAtomicTextAsync(string path, string content) =>
        WriteAtomicAsync(
            path,
            new System.Text.UTF8Encoding(false).GetBytes(content));

    public static async Task WriteAtomicAsync(string path, byte[] content)
    {
        if (content.Length is < 1 or > MaximumFileBytes)
        {
            throw Failure("EVALUATION_CLI_OUTPUT_INVALID");
        }
        var fullPath = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(fullPath)
            ?? throw Failure("EVALUATION_CLI_OUTPUT_INVALID");
        EnsureNoReparseAncestors(parent);
        Directory.CreateDirectory(parent);
        EnsureNoReparseAncestors(parent);
        var output = new FileInfo(fullPath);
        if (output.Exists
            && (output.Attributes.HasFlag(FileAttributes.Directory)
                || output.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw Failure("EVALUATION_CLI_OUTPUT_INVALID");
        }

        var temporary = Path.Combine(
            parent,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                65_536,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static bool ExistsRegular(string path)
    {
        var fullPath = Path.GetFullPath(path);
        EnsureNoReparseAncestors(fullPath);
        var info = new FileInfo(fullPath);
        return info.Exists
            && !info.Attributes.HasFlag(FileAttributes.Directory)
            && !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    public static void RequireDistinctPaths(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)
                || !unique.Add(Path.GetFullPath(path)))
            {
                throw Failure("EVALUATION_CLI_PATH_INVALID");
            }
        }
    }

    private static void EnsureNoReparseAncestors(string path)
    {
        var current = File.Exists(path)
            ? new FileInfo(path).Directory
            : Directory.Exists(path)
                ? new DirectoryInfo(path)
                : new DirectoryInfo(Path.GetDirectoryName(path)
                    ?? throw Failure("EVALUATION_CLI_PATH_INVALID"));
        while (current is not null)
        {
            if (current.Exists
                && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw Failure("EVALUATION_CLI_PATH_INVALID");
            }
            current = current.Parent;
        }
    }

    private static EvaluationContractException Failure(string code) => new(
        code,
        "The evaluation CLI file boundary is invalid.");
}
