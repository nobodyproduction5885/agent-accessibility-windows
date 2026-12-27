using AgentAccess.Evaluation;
using AgentAccess.Evaluation.Contracts;

if (args.Length > 0
    && args[0].StartsWith("matrix-", StringComparison.Ordinal))
{
    return await MatrixCli.RunAsync(args);
}

if (args.Length is < 4 or > 6)
{
    Console.Error.WriteLine("EVALUATION_CLI_USAGE_INVALID");
    return 2;
}

try
{
    var command = args[0];
    switch (command)
    {
        case "live" when args.Length == 4:
            {
                var plan = EvaluationJson.Deserialize<EvaluationPlan>(
                    await EvaluationCliFiles.ReadBoundedAsync(args[1]));
                var evidence = await EvaluationLiveRunner.RunAsync(
                    plan,
                    args[2]);
                await EvaluationCliFiles.WriteAtomicAsync(
                    args[3],
                    EvaluationJson.Serialize(evidence, writeIndented: true));
                Console.WriteLine("EVALUATION_LIVE_OK");
                return 0;
            }
        case "score" when args.Length is 4 or 5:
            {
                var evidence = EvaluationJson.Deserialize<EvaluationRunEvidence>(
                    await EvaluationCliFiles.ReadBoundedAsync(args[1]));
                var profile = EvaluationJson.Deserialize<EvaluationWeightProfile>(
                    await EvaluationCliFiles.ReadBoundedAsync(args[2]));
                var report = AccessibilityScorer.ScoreRun(evidence, profile);
                await EvaluationCliFiles.WriteAtomicAsync(
                    args[3],
                    EvaluationJson.Serialize(report, writeIndented: true));
                if (args.Length == 5)
                {
                    await EvaluationCliFiles.WriteAtomicTextAsync(
                        args[4],
                        EvaluationReportFormatter.ToMarkdown(report));
                }
                Console.WriteLine("EVALUATION_SCORE_OK");
                return 0;
            }
        case "compare" when args.Length is 5 or 6:
            {
                var baseline = EvaluationJson.Deserialize<EvaluationRunReport>(
                    await EvaluationCliFiles.ReadBoundedAsync(args[1]));
                var candidate = EvaluationJson.Deserialize<EvaluationRunReport>(
                    await EvaluationCliFiles.ReadBoundedAsync(args[2]));
                var profile = EvaluationJson.Deserialize<EvaluationWeightProfile>(
                    await EvaluationCliFiles.ReadBoundedAsync(args[3]));
                var comparison = EvaluationComparer.Compare(
                    baseline,
                    candidate,
                    profile);
                await EvaluationCliFiles.WriteAtomicAsync(
                    args[4],
                    EvaluationJson.Serialize(comparison, writeIndented: true));
                if (args.Length == 6)
                {
                    await EvaluationCliFiles.WriteAtomicTextAsync(
                        args[5],
                        EvaluationReportFormatter.ToMarkdown(comparison));
                }
                Console.WriteLine("EVALUATION_COMPARE_OK");
                return comparison.Classification
                    == ScoreComparisonKind.NotComparable ? 1 : 0;
            }
        default:
            Console.Error.WriteLine("EVALUATION_CLI_USAGE_INVALID");
            return 2;
    }
}
catch (EvaluationContractException ex)
{
    Console.Error.WriteLine(ex.ErrorCode);
    return 1;
}
catch (Exception ex) when (ex is IOException
    or UnauthorizedAccessException
    or ArgumentException)
{
    Console.Error.WriteLine("EVALUATION_CLI_IO_FAILED");
    return 1;
}
catch
{
    Console.Error.WriteLine("EVALUATION_CLI_FAILED");
    return 1;
}
