namespace Ticky.Internal.Helpers;

/// <summary>
/// Checks on startup that uploaded files can be kept, so a setup that would lose them, or fail on the first upload,
/// stops with a clear message instead.
/// </summary>
public static class UploadsFolderCheck
{
    /// <summary>
    /// Why uploads can't be kept, or null if they can: files are still in the folder used before Ticky 2.0, or the
    /// uploads folder can't be written to. Creates the uploads folders if they're missing.
    /// </summary>
    public static string? FindProblem(string uploadsPath, string legacyUploadsPath)
    {
        uploadsPath = Path.GetFullPath(uploadsPath);
        legacyUploadsPath = Path.GetFullPath(legacyUploadsPath);

        const string howToMove =
            "Move them there, keeping the images and files folders. With Docker, change the volume from "
            + "/app/wwwroot/uploaded to /app/data/uploads. See \"Upgrading to 2.0\" in the README.";

        // Listed straight away rather than asking Directory.Exists first, which also says no when it isn't allowed to look.
        try
        {
            if (Directory.EnumerateFiles(legacyUploadsPath, "*", SearchOption.AllDirectories).Any())
                return $"Uploaded files were found in {legacyUploadsPath}, where Ticky kept them before 2.0. Ticky now keeps "
                    + $"them in {uploadsPath}. {howToMove}";
        }
        catch (DirectoryNotFoundException)
        {
            // Not there at all: a new install, or an upgrade that moved it away.
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Unreadable, so it may still hold uploads: treating it as empty could start Ticky without them.
            return $"Ticky can't read {legacyUploadsPath}, where it kept uploaded files before 2.0 ({e.Message}), so it "
                + $"can't tell whether files are still there. Ticky now keeps them in {uploadsPath}. {howToMove}";
        }

        try
        {
            foreach (var folder in new[] { Path.Combine(uploadsPath, "images"), Path.Combine(uploadsPath, "files") })
            {
                Directory.CreateDirectory(folder);

                var probe = Path.Combine(folder, $".write-check-{Path.GetRandomFileName()}");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return $"Ticky can't write to {uploadsPath} ({e.Message}). The Docker image runs as user 1654 since 2.0, so "
                + "the folder mounted there has to belong to it, for example: sudo chown -R 1654:1654 ./data/app/uploads";
        }

        return null;
    }
}
