extern alias setup;

using System.Text.RegularExpressions;
using setup::Codalus.Setup;

namespace Codalus.Release.Tests;

/// <summary>Windows' Setup.exe (M101): which folder it installs to, what it passes on and what it carries.</summary>
public sealed partial class SetupTests : IDisposable
{
    private const long Size = 600L << 20;
    private readonly string _root = Directory.CreateTempSubdirectory("codalus-setup-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static DriveState Roomy(string folder) => new(IsFixed: true, 100L << 30);

    private string Folder(string name, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        return folder;
    }

    [Fact]
    public void A_new_or_empty_folder_is_used_as_it_is()
    {
        var created = Path.Combine(_root, "New Folder", "Κώδικας 開発");
        Assert.Equal(new InstallFolder(created, false, 100L << 30, FolderProblem.None), InstallFolder.For(created + Path.DirectorySeparatorChar, Size, Roomy));
        Assert.False(Directory.Exists(created));

        var empty = Folder("Empty");
        Assert.Equal(empty, InstallFolder.For(empty, Size, Roomy).Path);
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    [Fact]
    public void A_folder_with_other_files_is_never_replaced()
    {
        var tools = Folder("Tools", "notes.txt");
        var nested = InstallFolder.For(tools, Size, Roomy);
        Assert.Equal((Path.Combine(tools, "Codalus"), true, FolderProblem.None), (nested.Path, nested.Nested, nested.Problem));

        Folder(Path.Combine("Tools", "Codalus"), "mine.txt");
        Assert.Equal(FolderProblem.Occupied, InstallFolder.For(tools, Size, Roomy).Problem);
    }

    [Fact]
    public void A_file_in_the_way_is_never_replaced()
    {
        var tools = Folder("Tools", "Codalus");
        Assert.Equal(FolderProblem.Occupied, InstallFolder.For(tools, Size, Roomy).Problem);
    }

    [Fact]
    public void A_drives_root_gets_a_folder_of_its_own()
    {
        var root = Path.GetPathRoot(_root)!;
        var folder = InstallFolder.For(root, Size, Roomy);
        Assert.Equal((Path.Combine(root, "Codalus"), false), (folder.Path, folder.Nested));
    }

    [Fact]
    public void The_apps_own_folder_is_used_again()
    {
        var installed = Folder("Codalus", "Update.exe", Path.Combine("current", "codalus.exe"));
        Assert.True(InstallFolder.HasApp(installed));
        Assert.Equal((installed, false, FolderProblem.None), (InstallFolder.For(installed, Size, Roomy) is var f ? f.Path : "", f.Nested, f.Problem));
        Assert.False(InstallFolder.HasApp(Folder("Other", "Update.exe")));
    }

    [Fact]
    public void Network_and_removable_drives_and_full_ones_are_refused()
    {
        var folder = Path.Combine(_root, "Codalus");
        Assert.Equal(FolderProblem.NotAFixedDrive, InstallFolder.For(folder, Size, _ => new DriveState(false, 100L << 30)).Problem);
        Assert.Equal(FolderProblem.NotEnoughSpace, InstallFolder.For(folder, Size, _ => new DriveState(true, Size - 1)).Problem);
        Assert.Equal(FolderProblem.NotEnoughSpace, InstallFolder.Default(Path.Combine(_root, "Codalus"), Size, _ => new DriveState(true, Size - 1)).Problem);
        Assert.Equal(FolderProblem.None, InstallFolder.For(folder, Size, _ => new DriveState(true, Size)).Problem);
    }

    [Fact]
    public void A_folder_the_user_cant_write_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/proc is a folder nobody can write.");
        Assert.Equal(FolderProblem.NotWritable, InstallFolder.For("/proc/codalus", Size, Roomy).Problem);
    }

    [Fact]
    public void The_default_folder_keeps_working_with_the_data_of_an_earlier_install_in_it()
    {
        var data = Folder("Codalus", Path.Combine("State", "layout.json"));
        Assert.Equal(new InstallFolder(data, false, 100L << 30, FolderProblem.None), InstallFolder.Default(Path.Combine(_root, "Codalus"), Size, Roomy));
    }

    [Fact]
    public void Installing_over_the_app_keeps_the_users_files()
    {
        var root = Folder("Codalus", "Update.exe", "Codalus IDE.exe", Path.Combine("current", "codalus.exe"), Path.Combine("bin", "codalus.cmd"),
            Path.Combine("Cache", "workload", "host.dll"), Path.Combine("Logs", "shell.log"), Path.Combine("State", "layout.json"), Path.Combine("plugins", "a", "a.dll"));

        KeptFiles.SetAside(root);
        Assert.Equal(["Codalus IDE.exe", "Update.exe", "bin", "current"], Directory.GetFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // Velopack replaces the folder, and the app may have made its own already.
        Directory.Delete(root, recursive: true);
        Folder("Codalus", Path.Combine("current", "codalus.exe"), Path.Combine("Logs", "new.log"));
        Directory.CreateDirectory(Path.Combine(root, "Cache"));
        KeptFiles.Restore(root);

        foreach (var file in new[] { "Cache/workload/host.dll", "Logs/shell.log", "Logs/new.log", "State/layout.json", "plugins/a/a.dll" })
        {
            Assert.True(File.Exists(Path.Combine(root, file)), file);
        }

        Assert.False(Directory.Exists(KeptFiles.FolderOf(root)));
        KeptFiles.Restore(root); // nothing to do
    }

    [Fact]
    public void The_launcher_has_the_title_the_package_gives_it() =>
        Assert.Contains("--packTitle \"Codalus IDE\"", File.ReadAllText(Path.Combine(Root(), "eng", "package.sh")), StringComparison.Ordinal);

    [Fact]
    public void An_app_whose_setup_was_ended_half_way_is_still_installed()
    {
        var root = Folder("Codalus", "Update.exe", Path.Combine("current", "codalus.exe"), Path.Combine("State", "layout.json"));
        KeptFiles.SetAside(root);
        Directory.Delete(Path.Combine(root, "current"), recursive: true); // Velopack had only begun to put the new one there

        Assert.True(InstallFolder.HasApp(root));
        Assert.Equal(root, InstallFolder.For(root, Size, Roomy).Path);
        KeptFiles.Restore(root);
        Assert.False(InstallFolder.HasApp(root));
    }

    [Fact]
    public void Files_kept_by_a_setup_that_was_ended_come_back_at_the_next_one()
    {
        var root = Folder("Codalus", "Update.exe", Path.Combine("State", "layout.json"));
        KeptFiles.SetAside(root);
        KeptFiles.SetAside(root);
        Assert.True(File.Exists(Path.Combine(KeptFiles.FolderOf(root), "State", "layout.json")));
        KeptFiles.Restore(root);
        Assert.True(File.Exists(Path.Combine(root, "State", "layout.json")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(null, "--", "--installto", "x")]
    [InlineData(@"D:\Codalus", "--silent", "--installto", @"D:\Codalus")]
    [InlineData(@"D:\Codalus", "-t", @"D:\Codalus")]
    [InlineData(@"D:\Codalus", @"--installto=D:\Codalus")]
    public void The_folder_given_is_read(string? folder, params string[] arguments) => Assert.Equal(folder, SetupArguments.FolderIn(arguments));

    [Theory]
    [InlineData(true)]
    [InlineData(true, "--verbose", "--log", "setup.log")]
    [InlineData(true, "--", "--silent")]
    [InlineData(false, "--silent")]
    [InlineData(false, "-s")]
    [InlineData(false, "--installto", @"D:\Codalus")]
    [InlineData(false, @"--installto=D:\Codalus")]
    [InlineData(false, "-t", @"D:\Codalus")]
    [InlineData(false, "--help")]
    public void Winget_and_scripts_get_no_window(bool asks, params string[] arguments) =>
        Assert.Equal(asks, SetupArguments.AsksForFolder(arguments));

    [Fact]
    public void The_folder_goes_before_the_arguments_given() =>
        Assert.Equal(["--installto", @"D:\My Apps\Codalus", "--log", "a.log", "--", "x"], SetupArguments.WithFolder(["--log", "a.log", "--", "x"], @"D:\My Apps\Codalus"));

    [Fact]
    public void The_installer_comes_out_as_it_went_in()
    {
        var installer = Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 7)).ToArray();
        var output = Bundle(installer);

        var payload = SetupPayload.Read(output)!;
        Assert.Equal((installer.LongLength, Size, "Codalus", "1.5.0-nightly.20270101.1"), (payload.Length, payload.InstalledSize, payload.Id, payload.Version));
        var extracted = payload.Extract(Folder("staging"), TestContext.Current.CancellationToken);
        Assert.Equal(".exe", Path.GetExtension(extracted));
        Assert.Equal(installer, File.ReadAllBytes(extracted));
    }

    [Fact]
    public void A_cut_off_download_is_noticed()
    {
        var output = Bundle(new byte[10_000]);
        using (var file = File.OpenWrite(output))
        {
            file.SetLength(file.Length - 1);
        }

        Assert.Null(SetupPayload.Read(output));
        Assert.Null(SetupPayload.Read(Path.Combine(_root, "setup.exe")));
    }

    private string Bundle(byte[] installer)
    {
        var program = Path.Combine(_root, "setup.exe");
        var source = Path.Combine(_root, "installer.exe");
        var output = Path.Combine(_root, "codalus-setup.exe");
        File.WriteAllBytes(program, [.. "MZ a program"u8]);
        File.WriteAllBytes(source, installer);
        Codalus.Setup.SetupPayload.Append(program, source, output, "Codalus", "1.5.0-nightly.20270101.1", Size); // the release tool's
        return output;
    }

    [Fact]
    public void Every_language_has_every_text_with_its_values_and_no_access_key_twice()
    {
        var english = new SetupText("en").All;
        foreach (var language in SetupText.Languages)
        {
            var texts = new SetupText(language).All;
            Assert.Equal(english.Keys.Order(), texts.Keys.Order());
            foreach (var (key, value) in texts)
            {
                Assert.Equal(Values().Matches(english[key]).Select(m => m.Value).Order(), Values().Matches(value).Select(m => m.Value).Order());
            }

            var keys = new[] { texts["install"], texts["change"] }.Select(t => char.ToUpperInvariant(t[t.IndexOf('&', StringComparison.Ordinal) + 1])).ToArray();
            Assert.Equal(2, keys.Distinct().Count());
        }
    }

    [Fact]
    public void The_window_speaks_every_language_the_ide_ships_in()
    {
        var folder = Path.Combine(Root(), "src", "Codalus.Shell", "Localization");
        var offered = Directory.EnumerateFiles(folder, "*.json").Where(f => File.ReadAllText(f).Contains("\"language.name\"", StringComparison.Ordinal))
            .Select(f => Path.GetFileNameWithoutExtension(f)!);
        Assert.Equal(offered.Append("en").Distinct().Order(StringComparer.Ordinal), SetupText.Languages.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(0x0409, "en")]
    [InlineData(0x0408, "el")]
    [InlineData(0x0c07, "de")]
    [InlineData(0x0816, "pt-BR")]
    [InlineData(0x0804, "zh-Hans")]
    [InlineData(0x0404, "en")]
    [InlineData(0x0419, "en")]
    public void The_language_is_windows_own(int langId, string language) => Assert.Equal(language, SetupText.LanguageOf(langId));

    [Fact]
    public void The_window_says_where_and_what_is_wrong()
    {
        var text = new SetupText("en");
        var nested = text.Describe(new InstallFolder(@"D:\Tools\Codalus", true, 120L << 30, FolderProblem.None), Size);
        Assert.Contains(@"D:\Tools\Codalus", nested, StringComparison.Ordinal);
        Assert.Contains("600 MB", nested, StringComparison.Ordinal);
        Assert.Contains("120 GB", nested, StringComparison.Ordinal);
        Assert.Contains("a folder of its own", nested, StringComparison.Ordinal);
        foreach (var problem in Enum.GetValues<FolderProblem>().Where(p => p != FolderProblem.None))
        {
            Assert.Contains("Choose", text.Describe(new InstallFolder(@"E:\", false, 0, problem), Size), StringComparison.Ordinal);
        }
    }

    private static string Root()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Codalus.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return folder;
    }

    [GeneratedRegex(@"\{\d\}")]
    private static partial Regex Values();
}
