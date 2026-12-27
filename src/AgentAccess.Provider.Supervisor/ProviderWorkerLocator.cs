namespace AgentAccess.Provider.Supervisor;

public static class ProviderWorkerLocator
{
    public const string WorkerFileName = "AgentAccess.Provider.Worker.exe";

    public static string ResolveDefault()
    {
        var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory);
        return Validate(
            Path.Combine(baseDirectory, WorkerFileName),
            requireApplicationDirectory: true);
    }

    public static string Validate(
        string path,
        bool requireApplicationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (requireApplicationDirectory)
        {
            var baseDirectory = Path.GetFullPath(AppContext.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(
                    baseDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The provider worker must resolve from the trusted application directory.");
            }
        }

        if (Directory.Exists(fullPath))
        {
            throw new InvalidOperationException(
                "The provider worker path resolves to a directory.");
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                "The expected provider worker executable is missing.",
                fullPath);
        }

        if (!string.Equals(
                Path.GetFileName(fullPath),
                WorkerFileName,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                Path.GetExtension(fullPath),
                ".exe",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The provider worker path does not identify the expected executable.");
        }

        return fullPath;
    }
}
