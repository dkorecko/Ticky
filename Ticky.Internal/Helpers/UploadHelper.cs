namespace Ticky.Internal.Helpers;

public static class UploadHelper
{
    private const string FALLBACK_EXTENSION = ".bin";

    /// <summary>
    /// Returns the extension to store an upload under, including the dot. Only plain ASCII letters and digits are
    /// kept (e.g. ".pdf"); anything else, or no extension at all, becomes ".bin".
    /// </summary>
    public static string GetSafeExtension(string originalName)
    {
        var extension = Path.GetExtension(originalName);

        if (extension.Length <= 1 || !extension[1..].All(char.IsAsciiLetterOrDigit))
            return FALLBACK_EXTENSION;

        return extension;
    }

    /// <summary>
    /// Picks a random file name that is not used yet in the folder, with a safe version of the original extension and
    /// an optional fixed prefix.
    /// </summary>
    public static string CreateStoredFileName(string folderPath, string originalName, string prefix = "")
    {
        var extension = GetSafeExtension(originalName);
        string fileName;

        do
        {
            fileName = prefix + Path.GetFileNameWithoutExtension(Path.GetRandomFileName()) + extension;
        } while (File.Exists(Path.Combine(folderPath, fileName)));

        return fileName;
    }

    /// <summary>
    /// A new, empty temporary file, open for reading and writing, for exports and imports too large to hold in memory.
    /// It's deleted once the stream is closed. It's kept with the staged uploads, so if the server stops first, the
    /// cleanup job deletes it like theirs.
    /// </summary>
    public static FileStream CreateTempFile()
    {
        Directory.CreateDirectory(StagedUploads.FolderPath);

        return new FileStream(
            Path.Combine(StagedUploads.FolderPath, Path.GetRandomFileName()),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous
        );
    }
}
