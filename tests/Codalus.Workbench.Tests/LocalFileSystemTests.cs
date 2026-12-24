using Codalus.Workbench.FileSystem;

namespace Codalus.Workbench.Tests;

/// <summary>This machine's file system (F2): reading a file shares it with whoever writes it meanwhile.</summary>
public sealed class LocalFileSystemTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("codalus-localfs-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_file_another_process_has_open_for_writing_is_read()
    {
        // An open document reloads its file when it changes on disk; git, a formatter or a test writing it again at
        // that moment holds it open for writing. On Windows a read that shares the file for reading only fails then
        // (and makes their next write fail while it reads).
        var path = Path.Combine(_folder, "Greeter.cs");
        await File.WriteAllTextAsync(path, "class Greeter { }", TestContext.Current.CancellationToken);
        await using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        var bytes = await FileSystems.Local.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal("class Greeter { }", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_write_keeps_the_files_unix_permissions()
    {
        // Written through a temporary file and a rename: the file kept the temporary's 644, so an executable script lost
        // its x bit and git saw a mode change after a save (M51, on WSL, where files copied from Windows are 755).
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix permissions.");
        var path = Path.Combine(_folder, "build.sh");
        await File.WriteAllTextAsync(path, "echo one\n", TestContext.Current.CancellationToken);
        const UnixFileMode Executable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        File.SetUnixFileMode(path, Executable);

        await FileSystems.Local.WriteAllBytesAsync(path, "echo two\n"u8.ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal(Executable, File.GetUnixFileMode(path));
        Assert.Equal("echo two\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));

        // A new file gets the default.
        var fresh = Path.Combine(_folder, "new.txt");
        await FileSystems.Local.WriteAllBytesAsync(fresh, "x"u8.ToArray(), TestContext.Current.CancellationToken);
        Assert.False(File.GetUnixFileMode(fresh).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public async Task A_save_waits_for_a_program_that_has_the_file_open()
    {
        // Windows refuses to replace a file that a compiler or a virus scanner is reading: a save failed in those milliseconds
        // (an agent's edit just after the solution opened, Windows CI, run 51332803969).
        var path = Path.Combine(_folder, "Greeter.cs");
        await File.WriteAllTextAsync(path, "old", TestContext.Current.CancellationToken);
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var write = FileSystems.Local.WriteAllBytesAsync(path, "new"u8.ToArray(), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await reader.DisposeAsync();
        await write;
        Assert.Equal("new", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070020), 3)] // open elsewhere: tried again
    [InlineData(unchecked((int)0x80070070), 1)] // the disk is full: fails at once
    public async Task Only_a_busy_target_is_tried_again(int error, int tries)
    {
        // As Windows answers, on every system.
        var path = Path.Combine(_folder, "a.txt");
        var temporary = Path.Combine(_folder, ".a.txt.tmp");
        await File.WriteAllTextAsync(temporary, "new", TestContext.Current.CancellationToken);
        var tried = 0;
        var replace = SharedFile.ReplaceAsync(temporary, path, (from, to) =>
        {
            if (++tried < 3)
            {
                throw new IOException("refused", error);
            }

            File.Move(from, to, overwrite: true);
        }, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        if (tries == 1)
        {
            await Assert.ThrowsAsync<IOException>(() => replace);
            Assert.Empty(Directory.GetFiles(_folder)); // no temporary file is left beside the user's
        }
        else
        {
            await replace;
            Assert.Equal("new", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }

        Assert.Equal(tries, tried);
    }

    [Fact]
    public async Task A_target_that_stays_busy_fails_with_its_error_when_the_time_is_up()
    {
        var path = Path.Combine(_folder, "a.txt");
        var temporary = Path.Combine(_folder, ".a.txt.tmp");
        await File.WriteAllTextAsync(path, "old", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(temporary, "new", TestContext.Current.CancellationToken);
        var failure = await Assert.ThrowsAsync<IOException>(() => SharedFile.ReplaceAsync(temporary, path,
            (_, _) => throw new IOException("being used", unchecked((int)0x80070020)), TimeSpan.FromMilliseconds(60), TestContext.Current.CancellationToken));
        Assert.Equal("being used", failure.Message);
        Assert.Equal([path], Directory.GetFiles(_folder));
        Assert.Equal("old", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }
}
