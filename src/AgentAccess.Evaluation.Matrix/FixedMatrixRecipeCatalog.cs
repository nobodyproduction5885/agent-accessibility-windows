using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class FixedMatrixRecipeCatalog
{
    public static IReadOnlyList<MatrixApplicationRecipe> Create() =>
    [
        Recipe(
            "sample-target-v1",
            "sample-target",
            MatrixApplicationTarget.SampleTarget,
            MatrixActivationMode.FixedExecutable,
            MatrixOwnershipPolicy.OwnLaunchedProcessOnly,
            allowAttach: false,
            allowLaunch: true,
            allowMutation: true),
        Recipe(
            "notepad-v1",
            "notepad",
            MatrixApplicationTarget.Notepad,
            MatrixActivationMode.FixedExecutable,
            MatrixOwnershipPolicy.OwnLaunchedProcessOnly,
            allowAttach: false,
            allowLaunch: true),
        Recipe(
            "file-explorer-v1",
            "file-explorer",
            MatrixApplicationTarget.FileExplorer,
            MatrixActivationMode.FixedShellTarget,
            MatrixOwnershipPolicy.NeverOwnExisting,
            allowAttach: false,
            allowLaunch: true),
        Recipe(
            "windows-settings-v1",
            "windows-settings",
            MatrixApplicationTarget.WindowsSettings,
            MatrixActivationMode.FixedPackagedApplication,
            MatrixOwnershipPolicy.NeverOwnExisting,
            allowAttach: false,
            allowLaunch: true,
            shutdownTimeoutMs: 20_000),
        Recipe(
            "edge-v1",
            "edge",
            MatrixApplicationTarget.Edge,
            MatrixActivationMode.FixedExecutable,
            MatrixOwnershipPolicy.OwnLaunchedProcessOnly,
            allowAttach: false,
            allowLaunch: true),
        Recipe(
            "vscode-v1",
            "vscode",
            MatrixApplicationTarget.VsCode,
            MatrixActivationMode.FixedExecutable,
            MatrixOwnershipPolicy.OwnLaunchedProcessOnly,
            allowAttach: false,
            allowLaunch: true),
        Recipe(
            "github-desktop-v1",
            "github-desktop",
            MatrixApplicationTarget.GitHubDesktop,
            MatrixActivationMode.FixedExecutable,
            MatrixOwnershipPolicy.OwnLaunchedProcessOnly,
            allowAttach: false,
            allowLaunch: true),
        Recipe(
            "calculator-v1",
            "calculator",
            MatrixApplicationTarget.Calculator,
            MatrixActivationMode.FixedPackagedApplication,
            MatrixOwnershipPolicy.NeverOwnExisting,
            allowAttach: false,
            allowLaunch: true)
    ];

    public static MatrixApplicationRecipe GetByAlias(string applicationAlias)
    {
        var recipes = Create();
        MatrixValidators.ValidateRecipeCatalog(recipes);
        return recipes.Single(value => string.Equals(
            value.ApplicationAlias,
            applicationAlias,
            StringComparison.Ordinal));
    }

    private static MatrixApplicationRecipe Recipe(
        string recipeId,
        string alias,
        MatrixApplicationTarget target,
        MatrixActivationMode activation,
        MatrixOwnershipPolicy ownership,
        bool allowAttach,
        bool allowLaunch,
        bool allowMutation = false,
        int shutdownTimeoutMs = 10_000) => new(
            AgentAccessMatrixVersion.Schema,
            AgentAccessMatrixVersion.RecipeCatalog,
            recipeId,
            alias,
            target,
            activation,
            ownership,
            allowAttach,
            allowLaunch,
            allowMutation,
            ShutdownTimeoutMs: shutdownTimeoutMs);
}

public static class DefaultMatrixSufficiencyProfile
{
    public const string ProfileId = "agentaccess-matrix-sufficiency-1";

    public static MatrixSufficiencyProfile Create() => new(
        AgentAccessMatrixVersion.SufficiencyProfile,
        ProfileId,
        MinimumMeasuredAttempts: 3,
        MinimumEvaluatedAttempts: 2,
        MinimumMedianCoverage: 60,
        MinimumConfidence: 40,
        MaximumScoreRange: 15,
        MaximumDimensionRange: 20,
        RequireStableFingerprint: true,
        AllowCriticalFindings: false,
        MaximumCleanupFailures: 0);
}
