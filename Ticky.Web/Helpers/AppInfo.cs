using System.Reflection;

namespace Ticky.Web.Helpers;

/// <summary>
/// Which build of Ticky is running. Nothing here is written in the code: the image workflows pass it to the Docker build
/// (<c>APP_VERSION</c>, <c>APP_COMMIT</c>, <c>APP_RELEASE_TAG</c>, <c>APP_REPOSITORY</c> in the Dockerfile), which stores
/// it in the assembly. A build without it (a local <c>dotnet run</c>) is a dev build.
/// </summary>
public static class AppInfo
{
    /// <summary>What the csproj sets when no version is passed in.</summary>
    private const string DEV_VERSION = "0.0.0-dev";

    /// <summary>The version alone: <c>2.0.0</c> for a release, <c>2.0.0-5-g2e3240b</c> for a build 5 commits after it.</summary>
    public static string Version { get; }

    /// <summary>The full commit hash the build was made from, if the build knew it.</summary>
    public static string? Commit { get; }

    /// <summary>The tag of the release this image was built for, exactly as it is on GitHub; only release images have one.</summary>
    public static string? ReleaseTag { get; }

    /// <summary>
    /// The repository the image was built from, which for a fork's image is the fork. Only images built by the workflows
    /// know it.
    /// </summary>
    public static string? SourceRepository { get; }

    public static bool IsDevBuild => Version == DEV_VERSION;

    public static bool IsRelease => ReleaseTag is not null;

    /// <summary>What the menu shows: <c>v2.0.0</c>, <c>v2.0.0-5-g2e3240b</c> or <c>dev build</c>.</summary>
    public static string DisplayVersion => IsDevBuild ? "dev build" : $"v{Version}";

    /// <summary>
    /// Where the version leads: a release's notes, or the commit an in-between build was made from, or the repository
    /// otherwise. A commit is only linked when the image says which repository it is in: a local build's commit may
    /// exist only on that machine, and a fork's only in the fork.
    /// </summary>
    public static string VersionUrl =>
        IsRelease ? $"{SourceRepository ?? Constants.REPOSITORY_URL}/releases/tag/{Uri.EscapeDataString(ReleaseTag!)}"
        : Commit is not null && SourceRepository is not null ? $"{SourceRepository}/commit/{Commit}"
        : SourceRepository ?? Constants.REPOSITORY_URL;

    static AppInfo()
    {
        var assembly = typeof(AppInfo).Assembly;
        var informational =
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? DEV_VERSION;

        var plus = informational.IndexOf('+');
        Version = plus < 0 ? informational : informational[..plus];
        Commit = plus < 0 || plus == informational.Length - 1 ? null : informational[(plus + 1)..];

        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .ToDictionary(x => x.Key, x => x.Value!);
        ReleaseTag = metadata.GetValueOrDefault("ReleaseTag");
        SourceRepository = metadata.GetValueOrDefault("SourceRepository")?.TrimEnd('/');
    }
}
