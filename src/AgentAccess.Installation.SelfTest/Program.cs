var tests = new List<TestCase>();
ManifestContractTests.Add(tests);
ReleaseTrustContractTests.Add(tests);
ReleasePromotionEvaluatorTests.Add(tests);
WindowsReleaseTrustTests.Add(tests);
ReleaseTrustInitializationTests.Add(tests);
ActiveVersionStoreTests.Add(tests);
PackageVerifierTests.Add(tests);
InstallationEngineTests.Add(tests);
ControlCatalogTests.Add(tests);

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine("PASS " + test.Name);
    }
    catch (Exception ex)
    {
        failures.Add(test.Name + ": " + ex.Message);
        Console.Error.WriteLine("FAIL " + test.Name + ": " + ex.Message);
    }
}

Console.WriteLine($"Installation self-tests: {tests.Count - failures.Count}/{tests.Count} passed");
return failures.Count == 0 ? 0 : 1;

internal sealed record TestCase(string Name, Func<Task> Run);
