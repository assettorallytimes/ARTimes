using ARTimes.Rallies;

namespace ARTimes.Tests;

public sealed class FolderStateTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "artimes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private string? State() => FolderState.Of(_folder, "*.json");

    private string Write(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_file_added_changed_renamed_or_removed_shows()
    {
        Assert.Equal("", State());   // no folder yet
        Directory.CreateDirectory(_folder);
        Assert.Equal("", State());

        string path = Write("a.json", "{}");
        string? added = State();
        Assert.NotEqual("", added);
        Assert.Equal(added, State());

        Write("a.json", "{ }");
        string? longer = State();
        Assert.NotEqual(added, longer);

        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));   // same size, another date
        string? dated = State();
        Assert.NotEqual(longer, dated);

        File.Move(path, Path.Combine(_folder, "b.json"));
        Assert.NotEqual(dated, State());

        File.Delete(Path.Combine(_folder, "b.json"));
        Assert.Equal("", State());
    }

    [Fact]
    public void A_file_held_by_another_program_does_not_open()
    {
        Directory.CreateDirectory(_folder);
        string path = Write("a.json", "not a rally");
        Assert.True(FolderState.Opens(path));

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.False(FolderState.Opens(path));

        Assert.True(FolderState.Opens(path));
        Assert.False(FolderState.Opens(Path.Combine(_folder, "gone.json")));
    }

    [Fact]
    public void The_other_files_do_not_count()
    {
        Directory.CreateDirectory(_folder);
        Write("a.json.tmp", "{}");
        Write("notes.txt", "");
        Assert.Equal("", State());
    }
}
