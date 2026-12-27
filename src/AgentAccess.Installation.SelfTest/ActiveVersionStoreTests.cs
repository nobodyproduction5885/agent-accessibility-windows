using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

internal static class ActiveVersionStoreTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("active store initially empty", InitiallyEmpty),
            new("active store write and read", WriteRead),
            new("active store revision conflict", RevisionConflict),
            new("active store rejects corrupt JSON", Corrupt),
            new("active store delete", Delete),
            new("active store missing rollback tuple rejected", RollbackTuple)
        ]);
    }

    private static Task InitiallyEmpty()
    {
        using var temp = new TemporaryDirectory();
        TestAssert.True(new JsonActiveVersionStore(Path.Combine(temp.Path, "active.json")).Read() is null);
        return Task.CompletedTask;
    }

    private static Task WriteRead()
    {
        using var temp = new TemporaryDirectory();
        var store = new JsonActiveVersionStore(Path.Combine(temp.Path, "active.json"));
        var record = Record(1);
        store.Write(record, 0);
        TestAssert.Equal(record, store.Read());
        return Task.CompletedTask;
    }

    private static Task RevisionConflict()
    {
        using var temp = new TemporaryDirectory();
        var store = new JsonActiveVersionStore(Path.Combine(temp.Path, "active.json"));
        store.Write(Record(1), 0);
        TestAssert.Code("INSTALLATION_ACTIVE_REVISION_CONFLICT", () => store.Write(Record(2), 0));
        return Task.CompletedTask;
    }

    private static Task Corrupt()
    {
        using var temp = new TemporaryDirectory();
        var path = Path.Combine(temp.Path, "active.json");
        File.WriteAllText(path, "{");
        TestAssert.Code("INSTALLATION_JSON_INVALID", () => new JsonActiveVersionStore(path).Read());
        return Task.CompletedTask;
    }

    private static Task Delete()
    {
        using var temp = new TemporaryDirectory();
        var store = new JsonActiveVersionStore(Path.Combine(temp.Path, "active.json"));
        store.Write(Record(1), 0);
        store.Delete(1);
        TestAssert.True(store.Read() is null);
        return Task.CompletedTask;
    }

    private static Task RollbackTuple()
    {
        var record = Record(1) with { RollbackVersion = "0.5.0" };
        TestAssert.Code("INSTALLATION_ACTIVE_RECORD_INVALID", () => InstallationValidators.ValidateActiveRecord(record));
        return Task.CompletedTask;
    }

    private static ActiveVersionRecord Record(long generation) =>
        new("1.0", "AgentAccess", "0.6.0", "package", new string('a', 64), null, null, null, DateTimeOffset.UtcNow, generation);
}
