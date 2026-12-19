using sRvt.Serialization;

namespace sRvt.Index.Tests;

/// <summary>A folder of its own for each test, so that what a build leaves behind can be seen.</summary>
public abstract class Files : IDisposable
{
    protected const string WallTypeId = "60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0b";
    protected const string WallId = "60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0c";
    protected const string LevelId = "a1b2c3d4-0000-4000-8000-000000000001-00000137";

    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture");

    protected string Folder { get; } = Directory.CreateTempSubdirectory("srvt-index-").FullName;

    public void Dispose()
    {
        Directory.Delete(Folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Every checked-in capture, by its path under the fixture folder.</summary>
    public static TheoryData<string> AllFixtures() =>
        new(Directory.GetFiles(Fixtures, "*.json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Fixtures, f)));

    protected static string FixtureText(string name = "small.capture.json") => File.ReadAllText(Path.Combine(Fixtures, name));

    protected static DocumentCapture Small() => DocumentCaptureFile.Parse(FixtureText());

    protected string In(string name) => Path.Combine(Folder, name);

    protected string Write(string json, string name = "a.json")
    {
        File.WriteAllText(In(name), json);
        return In(name);
    }

    protected string Write(DocumentCapture capture, string name = "a.json")
    {
        DocumentCaptureFile.Write(capture, In(name));
        return In(name);
    }

    protected static CaptureIndex Indexed(string capture)
    {
        CaptureIndex.Build(capture);
        return CaptureIndex.OpenFor(capture);
    }

    protected string[] Names() => Directory.GetFileSystemEntries(Folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();

    protected static string Text<T>(T value) => CanonicalJson.Serialize(value);
}
