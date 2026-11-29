using System.IO.Compression;
using System.Text.Json;
using Ticky.Base.DTOs.ProjectExport;

namespace Ticky.Internal.Services;

/// <summary>
/// An uploaded project export, checked, for <see cref="ProjectImportService"/> to import: a template's JSON, or a full
/// backup's ZIP archive. The upload is kept in a temporary file, deleted when this is disposed. Only a summary stays in
/// memory, since this is held for as long as the import dialog is open; importing reads the file again.
/// </summary>
public sealed class ProjectImportFile : IDisposable
{
    private static readonly byte[] ZipSignature = [(byte)'P', (byte)'K'];

    private readonly FileStream _file;

    /// <summary>How many of each thing the file holds, to show before importing it.</summary>
    public sealed record FileSummary(int Boards, int Columns, int Labels, int Cards, int Comments, int Attachments);

    public ProjectExportKind Kind { get; }

    /// <summary>The project's name in the file.</summary>
    public string Name { get; }

    public FileSummary Summary { get; }

    /// <summary>Whether the upload is an archive, which carries the attachments' files. A bare JSON file has none.</summary>
    public bool HasFiles { get; }

    /// <summary>The most the archive's attachments may unpack to in all.</summary>
    public long MaxUnpackedSize => Math.Max(Constants.ProjectExport.MIN_UNPACKED_LIMIT, _file.Length * Constants.ProjectExport.MAX_UNPACK_RATIO);

    /// <summary>The people who are members of the project or of one of its boards in the file.</summary>
    public IReadOnlyList<ExportPersonDTO> Members { get; }

    private ProjectImportFile(FileStream file, bool hasFiles, ProjectExportDTO content)
    {
        _file = file;
        HasFiles = hasFiles;
        Kind = content.Kind;
        Name = content.Name;

        var columns = content.Boards.SelectMany(x => x.Columns).ToList();
        var cards = columns.SelectMany(x => x.Cards).ToList();
        var memberIds = content.Members.Concat(content.Boards.SelectMany(x => x.Members)).Select(x => x.UserId).ToHashSet();

        Members = content.People.Where(x => memberIds.Contains(x.Id)).ToList();
        Summary = new FileSummary(
            content.Boards.Count,
            columns.Count,
            content.Boards.Sum(x => x.Labels.Count),
            cards.Count,
            cards.Sum(x => x.Comments.Count),
            cards.Sum(x => x.Attachments.Count + x.Comments.Sum(c => c.Attachments.Count))
        );
    }

    /// <summary>
    /// Reads an upload and checks that it's a project export this Ticky can import. An archive can have any size; what's
    /// held in memory is limited (see <see cref="Constants.ProjectExport"/>), and held by one export or import at a time.
    /// The upload is copied, so the caller still disposes <paramref name="upload"/>.
    /// </summary>
    public static async Task<OperationResult<ProjectImportFile>> ReadAsync(Stream upload, CancellationToken cancellationToken = default)
    {
        var file = UploadHelper.CreateTempFile();
        var keep = false;

        try
        {
            var start = new byte[ZipSignature.Length];
            var read = await upload.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken);
            var isArchive = read == start.Length && start.SequenceEqual(ZipSignature);

            await file.WriteAsync(start.AsMemory(0, read), cancellationToken);
            await (isArchive ? upload : new VerifiedStream(upload, Constants.ProjectExport.MAX_MANIFEST_SIZE)).CopyToAsync(file, cancellationToken);

            using var pass = await ProjectTransferGate.EnterAsync(cancellationToken);

            if (pass is null)
                return ProjectTransferGate.Busy;

            using var opened = await OpenAsync(file, isArchive);

            if (ProjectExportValidator.Check(opened.Content) is { } problem)
                return Fail(problem);

            keep = true;
            return new ProjectImportFile(file, isArchive, opened.Content);
        }
        catch (VerifiedStream.LimitExceededException)
        {
            return Fail($"The project is larger than {Constants.ProjectExport.MAX_MANIFEST_SIZE.ToHumanReadableSize()}, not counting attachments, the most that can be imported.");
        }
        catch (NotAnExportException ex)
        {
            return Fail(ex.Message);
        }
        catch (ReadBudgetStream.BudgetExceededException)
        {
            return Fail("The archive has too many files.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return Fail($"The file isn't a Ticky project export: {ex.Message}");
        }
        catch (InvalidDataException)
        {
            return Fail("The archive is damaged.");
        }
        finally
        {
            if (!keep)
                await file.DisposeAsync();
        }
    }

    /// <summary>The file is something else than an export this Ticky can read; the message says what.</summary>
    private sealed class NotAnExportException(string message) : Exception(message);

    /// <summary>The file's whole project, and its archive's files, for as long as it isn't disposed.</summary>
    public sealed class OpenedFile(ProjectExportDTO content, ZipArchive? archive) : IDisposable
    {
        public ProjectExportDTO Content => content;

        /// <summary>The file packed in the archive under this name, or null if there's no such file.</summary>
        public ZipArchiveEntry? FindFile(string name) =>
            name == Constants.ProjectExport.MANIFEST_ENTRY ? null : archive?.GetEntry(name);

        public void Dispose() => archive?.Dispose();
    }

    /// <summary>
    /// Reads the whole project. Only with a pass from <see cref="ProjectTransferGate"/>, as it can be large.
    /// </summary>
    public Task<OpenedFile> OpenAsync() => OpenAsync(_file, HasFiles);

    private static async Task<OpenedFile> OpenAsync(FileStream file, bool isArchive)
    {
        file.Position = 0;

        if (!isArchive)
        {
            await CheckHeaderAsync(file);
            file.Position = 0;
            return new OpenedFile(await ProjectExportSerializer.DeserializeAsync(file), null);
        }

        // What an archive says about its list of files can be a lie, so what's read for it is what's limited.
        var listing = new ReadBudgetStream(file) { Budget = Constants.ProjectExport.MAX_FILE_LIST_SIZE };
        var archive = new ZipArchive(listing, ZipArchiveMode.Read, leaveOpen: true);

        try
        {
            _ = archive.Entries;
            listing.Budget = null;

            var manifest = archive.GetEntry(Constants.ProjectExport.MANIFEST_ENTRY)
                ?? throw new NotAnExportException($"The archive has no {Constants.ProjectExport.MANIFEST_ENTRY}, so it isn't a Ticky backup.");

            await using (var start = manifest.Open())
                await CheckHeaderAsync(new VerifiedStream(start, Constants.ProjectExport.MAX_MANIFEST_SIZE));

            await using var stream = manifest.Open();
            var verified = new VerifiedStream(stream, Constants.ProjectExport.MAX_MANIFEST_SIZE);
            var content = await ProjectExportSerializer.DeserializeAsync(verified);
            verified.Verify(manifest);

            return new OpenedFile(content, archive);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private static async Task CheckHeaderAsync(Stream stream)
    {
        if (ProjectExportValidator.Check(await ProjectExportSerializer.ReadHeaderAsync(stream)) is { } problem)
            throw new NotAnExportException(problem);
    }

    public void Dispose() => _file.Dispose();

    private static OperationResult Fail(string message) => OperationResult.Invalid("File", message);
}
