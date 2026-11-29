using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using BaseConstants = Ticky.Base.Constants;
using Ticky.Base.DTOs;

namespace Ticky.Units;

/// <summary>
/// Files posted with comments: saving them with the comment, who may add and remove them, and the draft that holds
/// picked files until the comment is posted. Saved files go to the real uploads folder and are deleted afterwards.
/// </summary>
public class CommentAttachmentTest
{
    private TestDatabase _db = null!;
    private CardService _cards = null!;
    private AttachmentService _attachments = null!;
    private StagedUploads _draft = null!;

    private int _cardId;
    private int _otherCardId;
    private int _authorId;
    private int _otherMemberId;

    private HashSet<string> _uploadsBefore = [];
    private HashSet<string> _stagedBefore = [];

    [SetUp]
    public async Task Setup()
    {
        _db = await TestDatabase.CreateAsync();
        _cards = new CardService(_db.Factory, new CardNumberingService(_db.Factory));
        _attachments = new AttachmentService(_cards, _db.Factory, NullLogger<AttachmentService>.Instance);
        _draft = new StagedUploads();

        (_cardId, _otherCardId) = (_db.CardIds[0], _db.CardIds[1]);
        (_authorId, _otherMemberId) = (_db.BoardMemberId, _db.ProjectMemberId);

        _uploadsBefore = FilesIn(BaseConstants.SAVE_UPLOADED_FILES_PATH);
        _stagedBefore = FilesIn(StagedUploads.FolderPath);
    }

    [TearDown]
    public void TearDown()
    {
        _draft.Discard();

        foreach (var path in NewUploads())
            File.Delete(path);

        _db.Dispose();
    }

    private static HashSet<string> FilesIn(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder).Select(Path.GetFullPath).ToHashSet() : [];

    /// <summary>Files the test saved to the uploads folder.</summary>
    private List<string> NewUploads() => FilesIn(BaseConstants.SAVE_UPLOADED_FILES_PATH).Except(_uploadsBefore).ToList();

    /// <summary>Copies the test left in the staging folder.</summary>
    private List<string> NewStaged() => FilesIn(StagedUploads.FolderPath).Except(_stagedBefore).ToList();

    private static AttachmentService.Upload Upload(string name, string content = "content") =>
        new(new MemoryStream(Encoding.UTF8.GetBytes(content)), name, content.Length);

    private async Task<Comment> PostWithFilesAsync(string text, params string[] names)
    {
        var result = await _attachments.PostCommentAsync(_cardId, _authorId, text, [.. names.Select(x => Upload(x))]);
        Assert.That(result.Succeeded, Is.True, result.Message);
        return result.Value!;
    }

    private async Task<List<Attachment>> AttachmentsOfAsync(int commentId)
    {
        using var db = _db.CreateDbContext();
        return await db.Attachments.Where(x => x.CommentId == commentId).OrderBy(x => x.Id).ToListAsync();
    }

    #region Posting

    [Test]
    public async Task PostComment_WithFiles_SavesThemAsTheCommentsAttachments()
    {
        var result = await _attachments.PostCommentAsync(_cardId, _authorId, "  Look  ", [Upload("shot.png", "png"), Upload("notes.txt", "notes")]);

        using var db = _db.CreateDbContext();
        var attachments = await AttachmentsOfAsync(result.Value!.Id);

        await Assert.MultipleAsync(async () =>
        {
            Assert.That(result.Value.Text, Is.EqualTo("Look"));
            Assert.That(attachments.Select(x => x.OriginalName), Is.EqualTo(new[] { "shot.png", "notes.txt" }));
            Assert.That(attachments.Select(x => x.CardId), Is.All.EqualTo(_cardId));
            Assert.That(File.ReadAllText(Path.Combine(BaseConstants.SAVE_UPLOADED_FILES_PATH, attachments[1].FileName)), Is.EqualTo("notes"));
            Assert.That(await db.Activities.OfType<CommentPostedActivity>().CountAsync(), Is.EqualTo(1));
            Assert.That(
                await db.Activities.OfType<AttachmentUploadedActivity>().Select(x => x.FileName).ToListAsync(),
                Is.EquivalentTo(new[] { "shot.png", "notes.txt" })
            );
        });
    }

    [Test]
    public async Task PostComment_OnlyFiles_TextCanBeEmpty()
    {
        var comment = await PostWithFilesAsync("   ", "shot.png");

        Assert.That(comment.Text, Is.Empty);
        Assert.That(await AttachmentsOfAsync(comment.Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task PostComment_NoTextAndNoFiles_Invalid()
    {
        var result = await _attachments.PostCommentAsync(_cardId, _authorId, " ", []);

        using var db = _db.CreateDbContext();
        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(await db.Comments.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task PostComment_TooManyFiles_InvalidAndNothingSaved()
    {
        var files = Enumerable.Range(0, BaseConstants.Limits.MAX_FILES + 1).Select(x => Upload($"{x}.txt")).ToList();

        var result = await _attachments.PostCommentAsync(_cardId, _authorId, "Many", files);

        using var db = _db.CreateDbContext();
        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(await db.Comments.CountAsync(), Is.Zero);
        Assert.That(NewUploads(), Is.Empty);
    }

    [Test]
    public async Task PostComment_OneFileTooLarge_InvalidAndNoneSaved()
    {
        var tooLarge = new AttachmentService.Upload(Stream.Null, "video.mp4", BaseConstants.Limits.MAX_FILE_SIZE + 1);

        var result = await _attachments.PostCommentAsync(_cardId, _authorId, "Two", [Upload("fine.txt"), tooLarge]);

        using var db = _db.CreateDbContext();
        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(result.Message, Does.Contain("video.mp4"));
        Assert.That(await db.Comments.CountAsync(), Is.Zero);
        Assert.That(NewUploads(), Is.Empty);
    }

    [Test]
    public async Task PostComment_Outsider_NotFoundAndNothingSaved()
    {
        var result = await _attachments.PostCommentAsync(_cardId, _db.OutsiderId, "Hi", [Upload("x.txt")]);

        using var db = _db.CreateDbContext();
        Assert.That(result.Status, Is.EqualTo(OperationStatus.NotFound));
        Assert.That(await db.Comments.CountAsync() + await db.Attachments.CountAsync(), Is.Zero);
        Assert.That(NewUploads(), Is.Empty);
    }

    #endregion

    #region Adding to a posted comment

    [Test]
    public async Task AddToComment_Author_AddsTheFile()
    {
        var comment = await PostWithFilesAsync("Text");

        var result = await _attachments.AddToCommentAsync(_cardId, _authorId, comment.Id, Upload("later.pdf"));

        Assert.That(result.Value!.CommentId, Is.EqualTo(comment.Id));
        Assert.That((await AttachmentsOfAsync(comment.Id)).Select(x => x.OriginalName), Is.EqualTo(new[] { "later.pdf" }));
    }

    [Test]
    public async Task AddToComment_SomeoneElsesComment_ForbiddenAndNothingKept()
    {
        var comment = await PostWithFilesAsync("Text");

        var result = await _attachments.AddToCommentAsync(_cardId, _otherMemberId, comment.Id, Upload("sneaky.pdf"));

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Forbidden));
        Assert.That(await AttachmentsOfAsync(comment.Id), Is.Empty);
        Assert.That(NewUploads(), Is.Empty);
    }

    [Test]
    public async Task AddToComment_CommentAlreadyHasTheMostFiles_InvalidAndNothingKept()
    {
        var names = Enumerable.Range(0, BaseConstants.Limits.MAX_FILES - 1).Select(x => $"{x}.txt").ToArray();
        var comment = await PostWithFilesAsync("Text", names);

        var last = await _attachments.AddToCommentAsync(_cardId, _authorId, comment.Id, Upload("last.txt"));
        var uploads = NewUploads();
        var result = await _attachments.AddToCommentAsync(_cardId, _authorId, comment.Id, Upload("one-too-many.txt"));

        Assert.That(last.Succeeded, Is.True, last.Message);
        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(await AttachmentsOfAsync(comment.Id), Has.Count.EqualTo(BaseConstants.Limits.MAX_FILES));
        Assert.That(NewUploads(), Is.EquivalentTo(uploads));
    }

    [Test]
    public async Task AddToComment_CommentOfAnotherCard_NotFound()
    {
        var comment = await PostWithFilesAsync("Text");

        var result = await _attachments.AddToCommentAsync(_otherCardId, _authorId, comment.Id, Upload("x.pdf"));

        Assert.That(result.Status, Is.EqualTo(OperationStatus.NotFound));
        Assert.That(NewUploads(), Is.Empty);
    }

    #endregion

    #region Removing

    [Test]
    public async Task RemoveCommentFile_SomeoneElse_ForbiddenAndNothingChanges()
    {
        var comment = await PostWithFilesAsync("Text", "shot.png");
        var attachment = (await AttachmentsOfAsync(comment.Id)).Single();

        var result = await _cards.RemoveAttachmentAsync(_cardId, _otherMemberId, attachment.Id);

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Forbidden));
        Assert.That(await AttachmentsOfAsync(comment.Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task RemoveCommentFile_Author_RemovesItAndKeepsACommentWithText()
    {
        var comment = await PostWithFilesAsync("Text", "shot.png");
        var attachment = (await AttachmentsOfAsync(comment.Id)).Single();

        var result = await _cards.RemoveAttachmentAsync(_cardId, _authorId, attachment.Id);

        using var db = _db.CreateDbContext();
        Assert.That(result.Succeeded, Is.True);
        Assert.That(await AttachmentsOfAsync(comment.Id), Is.Empty);
        Assert.That(await db.Comments.AnyAsync(x => x.Id == comment.Id), Is.True);
        Assert.That(await db.Activities.OfType<AttachmentDeletedActivity>().Select(x => x.FileName).SingleAsync(), Is.EqualTo("shot.png"));
    }

    [Test]
    public async Task RemoveCommentFile_LastFileOfACommentWithoutText_RemovesTheComment()
    {
        var comment = await PostWithFilesAsync("", "one.png", "two.png");
        var attachments = await AttachmentsOfAsync(comment.Id);

        await _cards.RemoveAttachmentAsync(_cardId, _authorId, attachments[0].Id);

        using (var db = _db.CreateDbContext())
            Assert.That(await db.Comments.AnyAsync(x => x.Id == comment.Id), Is.True, "One file is left.");

        await _cards.RemoveAttachmentAsync(_cardId, _authorId, attachments[1].Id);

        using (var db = _db.CreateDbContext())
            Assert.That(await db.Comments.AnyAsync(x => x.Id == comment.Id), Is.False);
    }

    [Test]
    public async Task RemoveCardAttachment_AnyMember_StillWorks()
    {
        var attachment = (await _cards.AddAttachmentAsync(_cardId, _authorId, "stored.bin", "plan.pdf")).Value!;

        Assert.That((await _cards.RemoveAttachmentAsync(_cardId, _otherMemberId, attachment.Id)).Succeeded, Is.True);
    }

    #endregion

    #region Draft

    private static Func<Task<Stream>> Content(string text) =>
        () => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [Test]
    public async Task Draft_Add_KeepsACopyUntilRemoved()
    {
        await _draft.AddAsync("notes.txt", 5, Content("notes"));
        var file = _draft.Files.Single();

        Assert.That(file.Name, Is.EqualTo("notes.txt"));
        Assert.That(File.ReadAllText(file.Path), Is.EqualTo("notes"));

        _draft.Remove(file);

        Assert.That(_draft.Files, Is.Empty);
        Assert.That(File.Exists(file.Path), Is.False);
    }

    [Test]
    public async Task Draft_FileTooLarge_RefusedWithoutReadingIt()
    {
        var opened = false;

        var result = await _draft.AddAsync("video.mp4", BaseConstants.Limits.MAX_FILE_SIZE + 1, () =>
        {
            opened = true;
            return Task.FromResult(Stream.Null);
        });

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(opened, Is.False);
        Assert.That(_draft.Files, Is.Empty);
    }

    [Test]
    public async Task Draft_MoreFilesThanACommentCanHave_Refused()
    {
        for (var i = 0; i < BaseConstants.Limits.MAX_FILES; i++)
            Assert.That((await _draft.AddAsync($"{i}.txt", 1, Content("x"))).Succeeded, Is.True);

        var result = await _draft.AddAsync("one-too-many.txt", 1, Content("x"));

        Assert.That(result.Status, Is.EqualTo(OperationStatus.Invalid));
        Assert.That(_draft.Files, Has.Count.EqualTo(BaseConstants.Limits.MAX_FILES));
    }

    [Test]
    public async Task Draft_DiscardedWhileCopying_TheCopyIsThrownAway()
    {
        var content = new TaskCompletionSource<Stream>();
        var adding = _draft.AddAsync("slow.txt", 4, () => content.Task);

        Assert.That(_draft.IsAdding, Is.True);
        _draft.Discard();
        content.SetResult(new MemoryStream(Encoding.UTF8.GetBytes("slow")));
        await adding;

        Assert.That(_draft.IsAdding, Is.False);
        Assert.That(_draft.Files, Is.Empty);
        Assert.That(NewStaged(), Is.Empty);
    }

    [Test]
    public async Task Draft_AddAfterDiscard_IgnoredWithoutReadingIt()
    {
        var opened = false;
        _draft.Discard();

        await _draft.AddAsync("late.txt", 4, () =>
        {
            opened = true;
            return Task.FromResult(Stream.Null);
        });

        Assert.That(opened, Is.False);
        Assert.That(_draft.Files, Is.Empty);
        Assert.That(NewStaged(), Is.Empty);
    }

    [Test]
    public async Task Draft_Posted_TheCopiesBecomeTheCommentsFiles()
    {
        await _draft.AddAsync("a.txt", 1, Content("a"));
        await _draft.AddAsync("b.txt", 1, Content("b"));

        var result = await _draft.UseAsync(_draft.Files, uploads => _attachments.PostCommentAsync(_cardId, _authorId, "", uploads));
        var attachments = await AttachmentsOfAsync(result.Value!.Id);

        Assert.That(attachments.Select(x => x.OriginalName), Is.EqualTo(new[] { "a.txt", "b.txt" }));
        Assert.That(File.ReadAllText(Path.Combine(BaseConstants.SAVE_UPLOADED_FILES_PATH, attachments[1].FileName)), Is.EqualTo("b"));

        // The copies are closed again, so they can be deleted.
        _draft.Discard();
        Assert.That(NewStaged(), Is.Empty);
    }

    [Test]
    public void DeleteLeftovers_DeletesOnlyOldCopies()
    {
        Directory.CreateDirectory(StagedUploads.FolderPath);
        var old = Path.Combine(StagedUploads.FolderPath, Path.GetRandomFileName());
        var recent = Path.Combine(StagedUploads.FolderPath, Path.GetRandomFileName());
        File.WriteAllText(old, "old");
        File.WriteAllText(recent, "recent");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow - StagedUploads.MaxAge - TimeSpan.FromHours(1));

        try
        {
            StagedUploads.DeleteLeftovers();

            Assert.That(File.Exists(old), Is.False);
            Assert.That(File.Exists(recent), Is.True);
        }
        finally
        {
            File.Delete(old);
            File.Delete(recent);
        }
    }

    #endregion
}
