namespace Ticky.Internal.Helpers;

/// <summary>
/// Files picked for a comment that isn't posted yet. Each is copied to a temporary file right away, because the
/// browser only lets a picked file be read until the next pick, and a pasted one only while the paste is handled.
/// <see cref="Discard"/> deletes the copies; copies left behind by a server that stopped are deleted by the cleanup job
/// after <see cref="MaxAge"/>.
/// </summary>
public sealed class StagedUploads
{
    /// <summary>
    /// Where the copies are kept, shared by every draft (and every Ticky on the machine), along with other temporary
    /// files (see <see cref="UploadHelper.CreateTempFile"/>).
    /// </summary>
    public static string FolderPath { get; } = Path.Combine(Path.GetTempPath(), "ticky-staged-uploads");

    /// <summary>How long a copy may be kept before the cleanup job takes it for a leftover.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    /// <summary>A file in the draft: its name and size as picked, and where the copy is.</summary>
    public sealed record StagedFile(string Name, long Length, string Path);

    private readonly List<StagedFile> _files = [];

    /// <summary>Files still being copied, which count towards the limit already.</summary>
    private int _adding;

    /// <summary>Set by <see cref="Discard"/>: files still on their way are thrown away.</summary>
    private bool _discarded;

    public IReadOnlyList<StagedFile> Files => _files;

    /// <summary>Whether a file is still being copied. The draft shouldn't be posted until it's done.</summary>
    public bool IsAdding => _adding > 0;

    /// <summary>
    /// Copies a file into the draft, or says why it's refused: too large, unnamed, or more than a comment can have.
    /// <paramref name="open"/> is only called for a file that is accepted. A discarded draft ignores files.
    /// </summary>
    public async Task<OperationResult> AddAsync(string name, long length, Func<Task<Stream>> open)
    {
        if (_discarded)
            return OperationResult.Success;

        if ((AttachmentService.CheckFile(name, length) ?? AttachmentService.CheckFileCount(_files.Count + _adding + 1)) is { } refused)
            return refused;

        var path = Path.Combine(FolderPath, Path.GetRandomFileName());
        _adding++;

        try
        {
            Directory.CreateDirectory(FolderPath);

            await using (var content = await open())
            await using (var copy = new FileStream(path, FileMode.CreateNew))
                await content.CopyToAsync(copy);

            // Discarded while copying: the file isn't wanted any more.
            if (_discarded)
            {
                File.Delete(path);
                return OperationResult.Success;
            }

            _files.Add(new StagedFile(Path.GetFileName(name), length, path));
            return OperationResult.Success;
        }
        catch
        {
            if (File.Exists(path))
                File.Delete(path);

            throw;
        }
        finally
        {
            _adding--;
        }
    }

    /// <summary>Takes a file out of the draft and deletes its copy.</summary>
    public void Remove(StagedFile file)
    {
        if (_files.Remove(file))
            Delete(file.Path);
    }

    /// <summary>
    /// Opens the given files of the draft as uploads for <paramref name="use"/>, e.g. to post them with
    /// <see cref="AttachmentService.PostCommentAsync"/>, and closes them afterwards.
    /// </summary>
    public async Task<T> UseAsync<T>(IReadOnlyList<StagedFile> files, Func<IReadOnlyList<AttachmentService.Upload>, Task<T>> use)
    {
        var streams = new List<FileStream>();

        try
        {
            var uploads = new List<AttachmentService.Upload>();

            foreach (var file in files)
            {
                var stream = File.OpenRead(file.Path);
                streams.Add(stream);
                uploads.Add(new AttachmentService.Upload(stream, file.Name, file.Length));
            }

            return await use(uploads);
        }
        finally
        {
            foreach (var stream in streams)
                await stream.DisposeAsync();
        }
    }

    /// <summary>
    /// Ends the draft and deletes every copy. Files still being copied, or still to come from the same pick, are thrown
    /// away too, so they can't end up in another draft.
    /// </summary>
    public void Discard()
    {
        _discarded = true;

        foreach (var file in _files)
            Delete(file.Path);

        _files.Clear();
    }

    /// <summary>Deletes copies older than <see cref="MaxAge"/>, left behind by a server that stopped. Returns how many.</summary>
    public static int DeleteLeftovers()
    {
        if (!Directory.Exists(FolderPath))
            return 0;

        var deleted = 0;

        foreach (var path in Directory.GetFiles(FolderPath))
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) <= MaxAge)
                continue;

            Delete(path);
            deleted++;
        }

        return deleted;
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Still open elsewhere; the cleanup job gets it later.
        }
    }
}
