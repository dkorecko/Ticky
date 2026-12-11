using System.Reflection;
using System.Text.RegularExpressions;

namespace Ticky.Web.Helpers;

/// <summary>
/// Which build of Ticky is running. The version is never written in the code: the Docker build passes it in from the git
/// tag (<c>APP_VERSION</c>, <c>APP_COMMIT</c> in the Dockerfile), and the SDK stores it in the assembly's informational
/// version as <c>2.0.0+&lt;commit&gt;</c>. A build without it (a local <c>dotnet run</c>) is a dev build.
/// </summary>
public static partial class AppInfo
{
    /// <summary>What the csproj sets when no version is passed in.</summary>
    private const string DEV_VERSION = "0.0.0-dev";

    /// <summary>The version alone: <c>2.0.0</c> for a release, <c>2.0.0-5-g2e3240b</c> for a build 5 commits after it.</summary>
    public static string Version { get; }

    /// <summary>The full commit hash the build was made from, if the build knew it.</summary>
    public static string? Commit { get; }

    public static bool IsDevBuild => Version == DEV_VERSION;

    /// <summary>
    /// A release is built from its tag exactly (<c>2.0.0</c>, <c>2.1.0-beta.1</c>); a build from between tags ends in
    /// git describe's <c>-g&lt;commit&gt;</c>.
    /// </summary>
    public static bool IsRelease => !IsDevBuild && !BetweenTags().IsMatch(Version);

    [GeneratedRegex("-g[0-9a-f]+$")]
    private static partial Regex BetweenTags();

    /// <summary>What the menu shows: <c>v2.0.0</c>, <c>v2.0.0-5-g2e3240b</c> or <c>dev build</c>.</summary>
    public static string DisplayVersion => IsDevBuild ? "dev build" : $"v{Version}";

    /// <summary>
    /// Where the version leads: a release's notes, or the commit an in-between build was made from, or the repository
    /// otherwise. A dev build's commit may only exist on this machine, so it isn't linked.
    /// </summary>
    public static string VersionUrl =>
        IsRelease ? $"{Constants.REPOSITORY_URL}/releases/tag/v{Version}"
        : Commit is not null && !IsDevBuild ? $"{Constants.REPOSITORY_URL}/commit/{Commit}"
        : Constants.REPOSITORY_URL;

    static AppInfo()
    {
        var informational =
            typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? DEV_VERSION;

        var plus = informational.IndexOf('+');
        Version = plus < 0 ? informational : informational[..plus];
        Commit = plus < 0 || plus == informational.Length - 1 ? null : informational[(plus + 1)..];
    }
}
