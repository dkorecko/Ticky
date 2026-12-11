namespace Ticky.Internal.Services.Hosted;

public class CleanupHostedService(IServiceScopeFactory serviceScopeFactory)
    : AbstractHostedService<CleanupHostedService>(serviceScopeFactory, TimeSpan.FromMinutes(15), TimeSpan.FromHours(1))
{
    /// <summary>How long an uploaded file may be without an attachment before it's taken for a leftover.</summary>
    public static readonly TimeSpan UnlinkedAttachmentMinAge = TimeSpan.FromHours(1);

    protected override async Task OnRun()
    {
        await CleanCodes();
        await ArchiveDoneCards();
        await DeleteUnusedProfilePictures();
        await DeleteUnlinkedAttachments();
        DeleteStagedUploadLeftovers();
    }

    private void DeleteStagedUploadLeftovers()
    {
        var deleted = StagedUploads.DeleteLeftovers();

        if (deleted > 0)
            Logger.LogInformation("{Count} temporary files left behind by comments never posted, exports or imports have been deleted.", deleted);
    }

    private async Task ArchiveDoneCards()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>()!;
        var archived = await ArchiveDoneCardsAsync(db, DateTime.Now);

        if (archived > 0)
            Logger.LogInformation("{Count} done cards have been archived.", archived);
    }

    /// <summary>
    /// Archives the cards that have been in a done column for as many days as their board's
    /// <see cref="Board.ArchiveDoneCardsAfterDays"/>. They count from the card's last move into its column or its last
    /// unarchiving, whichever was later, or else from when it was created. Snoozed cards wait until they're back.
    /// Returns how many were archived.
    /// </summary>
    public static async Task<int> ArchiveDoneCardsAsync(DataContext db, DateTime now)
    {
        var candidates = await db.Cards
            .Where(x =>
                x.ArchivedAt == null
                && x.SnoozedUntil == null
                && x.Column.Finished
                && x.Column.Board.ArchiveDoneCardsAfterDays > 0
            )
            .Select(x => new
            {
                Card = x,
                Days = x.Column.Board.ArchiveDoneCardsAfterDays,
                MovedIn = x.Activities
                    .OfType<CardMovedActivity>()
                    .Where(a => a.ToColumnId == x.ColumnId)
                    .Max(a => (DateTime?)a.CreatedAt),
                Unarchived = x.Activities
                    .Where(a => a.ActivityType == ActivityType.Unarchived)
                    .Max(a => (DateTime?)a.CreatedAt),
            })
            .ToListAsync();

        var due = candidates
            .Where(x =>
            {
                var since = new[] { x.MovedIn, x.Unarchived }.Max() ?? x.Card.CreatedAt;
                return since.AddDays(x.Days) <= now;
            })
            .Select(x => x.Card)
            .ToList();

        foreach (var card in due)
        {
            card.ArchivedAt = now;
            db.Activities.Add(new AutoArchivedActivity { CardId = card.Id, UserId = card.CreatedById });
        }

        if (due.Count > 0)
            await db.SaveChangesAsync();

        return due.Count;
    }

    private async Task CleanCodes()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>()!;

        var expiredBefore = DateTime.Now - CodeService.Lifetime;
        var codesForDeletion = await db
            .Codes.Include(x => x.User)
            .Where(CodeService.Obsolete(expiredBefore))
            .ToListAsync();
        int deletedAccounts = 0;

        foreach (var code in codesForDeletion)
        {
            // Only an expired sign-up code means the account was abandoned. Other codes, like a forgotten password
            // one, can belong to accounts that never confirmed an e-mail but are in use, and an account without an
            // e-mail can't be waiting for one to be confirmed.
            if (
                code.CodePurpose == CodePurpose.NewAccount
                && code.User is not null
                && !code.User.EmailConfirmed
                && code.User.Email is not null
            )
            {
                db.Users.Remove(code.User);
                deletedAccounts++;
            }

            db.Codes.Remove(code);
        }

        if (codesForDeletion.Any())
        {
            await db.SaveChangesAsync();
            Logger.LogInformation(
                $"{codesForDeletion.Count} codes have been deleted alongside {deletedAccounts} unconfirmed accounts."
            );
        }
    }

    private async Task DeleteUnusedProfilePictures()
    {
        using var scope = ServiceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>()!;
        var allProfilePictureNames = await db
            .Users.Select(x => x.ProfilePictureFileName)
            .Where(x => x != null)
            .ToListAsync();

        var folderPath = Constants.SAVE_UPLOADED_IMAGES_PATH;

        if (!Directory.Exists(folderPath))
            Directory.CreateDirectory(folderPath);

        var unlinkedUploadedImages = Directory
            .GetFiles(folderPath)
            .Where(x =>
                !allProfilePictureNames.Contains(
                    x[(Math.Max(x.LastIndexOf('/'), x.LastIndexOf('\\')) + 1)..]
                )
            )
            .ToList();

        foreach (var unlinkedUploadedImage in unlinkedUploadedImages)
        {
            File.Delete(unlinkedUploadedImage);
        }

        if (unlinkedUploadedImages.Any())
            Logger.LogInformation(
                $"{unlinkedUploadedImages.Count} images have been deleted due to being unlinked."
            );
    }

    private async Task DeleteUnlinkedAttachments()
    {
        // An import writes all its files before it records any, which can take longer than their age protects them, so
        // the two never run at once. The next run gets what this one leaves.
        using var pass = await ProjectTransferGate.EnterAsync(maxWait: TimeSpan.Zero);

        if (pass is null)
            return;

        using var scope = ServiceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DataContext>()!;
        var allFileNames = await db.Attachments.Select(x => x.FileName).ToListAsync();

        var folderPath = Constants.SAVE_UPLOADED_FILES_PATH;

        if (!Directory.Exists(folderPath))
            Directory.CreateDirectory(folderPath);

        // Files are written before the database knows about them, so a recent one may still be getting its attachment.
        var writtenBefore = DateTime.UtcNow - UnlinkedAttachmentMinAge;
        var unlinkedAttachments = Directory
            .GetFiles(folderPath)
            .Where(x =>
                File.GetLastWriteTimeUtc(x) < writtenBefore
                && !allFileNames.Contains(x[(Math.Max(x.LastIndexOf('/'), x.LastIndexOf('\\')) + 1)..])
            )
            .ToList();

        foreach (var unlinkedAttachment in unlinkedAttachments)
        {
            File.Delete(unlinkedAttachment);
        }

        if (unlinkedAttachments.Any())
            Logger.LogInformation(
                $"{unlinkedAttachments.Count} attachments have been deleted due to being unlinked."
            );
    }
}
