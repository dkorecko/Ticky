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
    public void UploadsPathTakenByAFile_SaysItCantWrite()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Uploads)!);
        File.WriteAllText(Uploads, "not a folder");

        Assert.That(UploadsFolderCheck.FindProblem(Uploads, Legacy), Does.Contain("can't write to").And.Contain("1654"));
    }
}
