using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

[SuppressMessage("CodeQuality", "IDE0051:Remove unused private members",
    Justification = "These methods are used by Jenkins to automatically build ChroMapper.")]
[InitializeOnLoad]
public static class SimpleEditorUtils
{
    static SimpleEditorUtils()
    {

    }

    private static string[] GetEnabledScenes() =>
    (
        from scene in EditorBuildSettings.scenes
        where scene.enabled
        where !string.IsNullOrEmpty(scene.path)
        select scene.path
    ).ToArray();

    private static void SetBuildNumber()
    {
        var buildNumber = Environment.GetEnvironmentVariable("BUILD_NUMBER");
        if (string.IsNullOrEmpty(buildNumber))
            buildNumber = "1";

        PlayerSettings.bundleVersion = PlayerSettings.bundleVersion.Replace(".0", "." + buildNumber);
    }

    private const BuildOptions buildOptions = BuildOptions.CompressWithLz4 | BuildOptions.Development;

    public static void BuildWindowsForDeployment()
    {
        var arguments = Environment.GetCommandLineArgs();
        var outputIndex = Array.IndexOf(arguments, "-chroMapperBuildOutput");
        if (outputIndex < 0 || outputIndex + 1 >= arguments.Length)
            throw new ArgumentException("Expected -chroMapperBuildOutput followed by the player output path.");

        // Addressables are built by the deploy script before this entry point runs.
        var report = BuildPipeline.BuildPlayer(
            GetEnabledScenes(),
            arguments[outputIndex + 1],
            BuildTarget.StandaloneWindows64,
            buildOptions | BuildOptions.AllowDebugging);
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException($"ChroMapper Development build failed: {report.summary.result}");
    }

    private static void PrepareJenkinsBuild()
    {
        AddressableAssetSettings.BuildPlayerContent(out var result);
        if (!string.IsNullOrEmpty(result.Error))
            throw new BuildFailedException($"Addressables build failed: {result.Error}");

        SetBuildNumber();
    }

    private static void BuildJenkinsPlayer(string outputPath, BuildTarget target)
    {
        // Unity can report a successful build despite graphics API shader errors without StrictMode.
        var report = BuildPipeline.BuildPlayer(GetEnabledScenes(), outputPath, target, buildOptions | BuildOptions.StrictMode);
        if (report.summary.result != BuildResult.Succeeded)
            throw new BuildFailedException($"ChroMapper {target} build ended with {report.summary.result}.");
    }

    private static void BuildWindows()
    {
        PrepareJenkinsBuild();
        BuildJenkinsPlayer("/root/project/checkout/build/Win64/chromapper/ChroMapper.exe", BuildTarget.StandaloneWindows64);
    }

    private static void BuildOSX()
    {
        PrepareJenkinsBuild();
        PlayerSettings.SetArchitecture(NamedBuildTarget.Standalone, 1); // ARM64
        BuildJenkinsPlayer("/root/project/checkout/build/MacOS/ChroMapper", BuildTarget.StandaloneOSX);
    }

    private static void BuildLinux()
    {
        PrepareJenkinsBuild();
        BuildJenkinsPlayer("/root/project/checkout/build/Linux64/ChroMapper", BuildTarget.StandaloneLinux64);
    }

    [InitializeOnLoadMethod]
    private static void Initialize() => BuildPlayerWindow.RegisterBuildPlayerHandler(BuildPlayerHandler);

    private static void BuildPlayerHandler(BuildPlayerOptions options)
    {
        AddressableAssetSettings.BuildPlayerContent();
        BuildPlayerWindow.DefaultBuildMethods.BuildPlayer(options);
    }
}
