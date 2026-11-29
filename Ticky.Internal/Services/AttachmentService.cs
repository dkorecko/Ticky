namespace Ticky.Internal.Services;

/// <summary>
/// Attachments as files: saving uploads (from the card dialog, pasting, comments and the API) and finding a stored file
/// for someone allowed to download it. The attachment records themselves are kept by <see cref="CardService"/>.
/// </summary>
public class AttachmentService(CardService cardService, IDbContextFactory<DataContext> dbContextFactory, ILogger<AttachmentService> logger)
{
    /// <summary>A stored attachment and where its file is.</summary>
    public record StoredFile(Attachment Attachment, string Path);

    /// <summary>An uploaded file to save.</summary>
    /// <param name="Length">The file's size in bytes, as the upload states it.</param>
    public record Upload(Stream Content, string Name, long Length);

    /// <summary>
    /// Saves an uploaded file under a new random name and attaches it to the card. Files larger than
    /// <see cref="Constants.Limits.MAX_FILE_SIZE"/> are refused.
    /// </summary>
    public Task<OperationResult<Attachment>> AddAsync(int cardId, int userId, Upload upload) =>
        SaveAndRecordAsync(cardId, userId, [upload], saved =>
            cardService.AddAttachmentAsync(cardId, userId, saved[0].FileName, saved[0].OriginalName));

    /// <summary>
    /// Saves an uploaded file like <see cref="AddAsync"/>, as one of the comment's files. Only the comment's author can
    /// add files to it, up to <see cref="Constants.Limits.MAX_FILES"/> in all.
    /// </summary>
    public Task<OperationResult<Attachment>> AddToCommentAsync(int cardId, int userId, int commentId, Upload upload) =>
        SaveAndRecordAsync(cardId, userId, [upload], saved =>
            cardService.AddAttachmentAsync(cardId, userId, saved[0].FileName, saved[0].OriginalName, commentId));

    /// <summary>
    /// Posts a comment with text, files or both. Every file is checked before any is saved, and if the comment can't be
    /// posted, none is kept. At most <see cref="Constants.Limits.MAX_FILES"/> files, each up to
    /// <see cref="Constants.Limits.MAX_FILE_SIZE"/>.
    /// </summary>
    public async Task<OperationResult<Comment>> PostCommentAsync(int cardId, int userId, string text, IReadOnlyList<Upload> files)
    {
        if (CheckFileCount(files.Count) is { } tooMany)
            return tooMany;

        return await SaveAndRecordAsync(cardId, userId, files, saved => cardService.AddCommentAsync(cardId, userId, text, saved));
    }

    /// <summary>The attachment stored under this file name, if the user can open its card and the file exists.</summary>
    public Task<StoredFile?> FindByFileNameAsync(string fileName, int userId) =>
        FindAsync(x => x.FileName == fileName, userId);

    /// <summary>The card's attachment, if the user can open the card and the file exists.</summary>
    public Task<StoredFile?> FindAsync(int cardId, int attachmentId, int userId) =>
        FindAsync(x => x.Id == attachmentId && x.CardId == cardId, userId);

    /// <summary>
    /// Checks every upload, saves each under a new random name and has <paramref name="record"/> attach them. The files
    /// are deleted again if that fails.
    /// </summary>
    private async Task<OperationResult<T>> SaveAndRecordAsync<T>(
        int cardId,
        int userId,
        IReadOnlyList<Upload> uploads,
        Func<IReadOnlyList<CardService.SavedFile>, Task<OperationResult<T>>> record
    )
    {
        foreach (var upload in uploads)
        {
            if (CheckFile(upload.Name, upload.Length) is { } invalid)
                return invalid;
        }

        // Checked before writing, so no file is stored for a card the user can't open.
        if (!await cardService.CanAccessCardAsync(cardId, userId))
            return OperationResult.NotFound(CardService.CARD_NOT_FOUND);

        var paths = new List<string>();

        try
        {
            var saved = new List<CardService.SavedFile>();

            foreach (var upload in uploads)
                saved.Add(await WriteAsync(upload, paths));

            var result = await record(saved);

            // The card was deleted meanwhile, or the change was refused: drop the orphaned files.
            if (!result.Succeeded)
                DeleteFiles(paths);

            return result;
        }
        catch
        {
            DeleteFiles(paths);
            throw;
        }
    }

    /// <summary>Why a file with this name and size would be refused, or null if it can be uploaded.</summary>
    public static OperationResult? CheckFile(string name, long length)
    {
        name = Path.GetFileName(name ?? string.Empty);

        if (name.Length == 0)
            return OperationResult.Invalid("File", "The file needs a name.");

        if (length > Constants.Limits.MAX_FILE_SIZE)
            return OperationResult.Invalid("File", $"The file {name} is larger than {Constants.Limits.MAX_FILE_SIZE.ToHumanReadableSize()}.");

        return null;
    }

    /// <summary>Why a comment with this many files would be refused, or null if it can have them.</summary>
    public static OperationResult? CheckFileCount(int count) =>
        count > Constants.Limits.MAX_FILES
            ? OperationResult.Invalid("Files", $"A comment can have at most {Constants.Limits.MAX_FILES} files.")
            : null;

    /// <summary>
    /// Writes the upload to a new file in the uploads folder. Its path is added to <paramref name="paths"/> before
    /// writing, so a file left half written is deleted too.
    /// </summary>
    internal static async Task<CardService.SavedFile> WriteAsync(Upload upload, List<string> paths)
    {
        var folderPath = Constants.SAVE_UPLOADED_FILES_PATH;
        Directory.CreateDirectory(folderPath);

        var originalName = Path.GetFileName(upload.Name);
        var fileName = UploadHelper.CreateStoredFileName(folderPath, originalName);
        var path = Path.Combine(folderPath, fileName);
        paths.Add(path);

        await using (var file = new FileStream(path, FileMode.CreateNew))
            await upload.Content.CopyToAsync(file);

        return new CardService.SavedFile(fileName, originalName);
    }

    /// <summary>Deletes saved files whose attachments couldn't be recorded.</summary>
    internal static void DeleteFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private async Task<StoredFile?> FindAsync(System.Linq.Expressions.Expression<Func<Attachment, bool>> which, int userId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var attachment = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(which);

        // The same answer as a missing file for someone who can't see the card, so links don't reveal attachments.
        if (attachment is null || !await db.Cards.AccessibleBy(userId).AnyAsync(x => x.Id == attachment.CardId))
            return null;

        var path = PathOf(attachment);

        if (!File.Exists(path))
        {
            logger.LogWarning("The file of attachment {AttachmentId} is missing.", attachment.Id);
            return null;
        }

        return new StoredFile(attachment, path);
    }

    /// <summary>Where the attachment's file is stored, whether or not it still exists.</summary>
    internal static string PathOf(Attachment attachment) =>
        Path.GetFullPath(Path.Combine(Constants.SAVE_UPLOADED_FILES_PATH, attachment.FileName));
}
