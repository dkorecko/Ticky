namespace Ticky.Units;

/// <summary>The startup check that uploads can be kept, on folders of its own.</summary>
public class UploadsFolderCheckTest
{
    private string _root = null!;
    private string Uploads => Path.Combine(_root, "data", "uploads");
    private string Legacy => Path.Combine(_root, "wwwroot", "uploaded");

    [SetUp]
    public void SetUp() => _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Test]
    public void FreshInstall_CreatesTheFoldersAndPasses()
    {
        Assert.That(UploadsFolderCheck.FindProblem(Uploads, Legacy), Is.Null);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(Path.Combine(Uploads, "images")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(Uploads, "files")), Is.True);
            Assert.That(Directory.EnumerateFileSystemEntries(Path.Combine(Uploads, "files")), Is.Empty, "write check left behind");
        });
    }

    [Test]
    public void FilesLeftInTheOldFolder_StopWithWhereToMoveThem()
    {
        Directory.CreateDirectory(Path.Combine(Legacy, "files"));
        File.WriteAllText(Path.Combine(Legacy, "files", "a.pdf"), "x");

        var problem = UploadsFolderCheck.FindProblem(Uploads, Legacy);

        Assert.That(problem, Does.Contain(Legacy).And.Contain(Uploads).And.Contain("/app/data/uploads"));
    }

    [Test]
    public void EmptyOldFolders_AreNoProblem()
    {
        // A volume still mounted at the old place, with nothing in it, loses nothing.
        Directory.CreateDirectory(Path.Combine(Legacy, "images"));

        Assert.That(UploadsFolderCheck.FindProblem(Uploads, Legacy), Is.Null);
    }

    [Test]
    public void OldFolderThatCantBeRead_StopsInsteadOfTakingItForEmpty()
    {
        // Like a pre-2.0 folder owned by root, which the app user may not list.
        Directory.CreateDirectory(Legacy);
        SetListable(Legacy, false);

        try
        {
            if (CanList(Legacy))
                Assert.Ignore("This account can list any folder (root or an administrator), so it can't be made unreadable.");

            Assert.That(UploadsFolderCheck.FindProblem(Uploads, Legacy), Does.Contain("can't read").And.Contain(Legacy));
        }
        finally
        {
            SetListable(Legacy, true);
        }
    }

    [Test]
    public void OldFolderInsideOneThatCantBeRead_StopsInsteadOfTakingItForMissing()
    {
        // On Linux, a parent the app user may not open hides the folder from Directory.Exists, files and all.
        var parent = Path.GetDirectoryName(Legacy)!;
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "a.png"), "x");
        SetListable(parent, false);

        try
        {
            // Windows lets the folder be opened anyway, so there the files are simply found; either way Ticky stops.
            Assert.That(UploadsFolderCheck.FindProblem(Uploads, Legacy), Does.Contain(Legacy));
        }
        finally
        {
            SetListable(parent, true);
        }
    }

    private static bool CanList(string path)
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(path).Any();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void SetListable(string path, bool listable)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, listable ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.None);
            return;
        }

        var directory = new DirectoryInfo(path);
        var security = directory.GetAccessControl();
        var rule = new System.Security.AccessControl.FileSystemAccessRule(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ListDirectory,
            System.Security.AccessControl.AccessControlType.Deny
        );

        if (listable)
            security.RemoveAccessRule(rule);
        else
            security.AddAccessRule(rule);

        directory.SetAccessControl(security);
    }

    [Test]
    public void UploadsPathTakenByAFile_SaysItCantWrite()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Uploads)!);
        File.WriteAllText(Uploads, "not a folder");

        Assert.That(UploadsFolderCheck.FindProblem(Uploads, Legacy), Does.Contain("can't write to").And.Contain("1654"));
    }
}
