using Avalonia.Headless.XUnit;
using Codalus.Shell.ViewModels;

namespace Codalus.Shell.Tests;

/// <summary>
/// D38's question 1 for every confirmation of something that can't be undone (`Dialogs.ConfirmAsync(danger: true)`:
/// Solution Explorer's Delete and Remove, Remove Connection, Uninstall Template Package…): the action is a plain button
/// named for what it does and Cancel is the default, so Enter cancels, as Git's Discard and Delete already did.
/// </summary>
public sealed class DangerConfirmTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enter_cancels_a_dangerous_confirmation_and_confirms_a_plain_one(bool primaryLast)
    {
        await using var f = ShellFixture.Create();
        var dialogs = f.Shell.Dialogs;
        dialogs.PrimaryLast = primaryLast;

        var deleting = dialogs.ConfirmAsync("Delete", "'Program.cs' will be moved to the trash.", "Delete", danger: true);
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        Assert.Equal("Cancel", Assert.Single(dialogs.Buttons, b => b.IsDefault).Label);
        // Delete then Cancel on every OS: on macOS the default goes to the trailing edge, where Cancel already is.
        Assert.Equal(["Delete", "Cancel"], dialogs.Buttons.Select(b => b.Label));
        dialogs.Accept();
        Assert.False(await deleting);

        var renaming = dialogs.ConfirmAsync("Rename", "Rename the file too?", "Rename");
        await ShellFixture.PumpUntil(() => dialogs.IsOpen);
        Assert.Equal("Rename", Assert.Single(dialogs.Buttons, b => b.IsDefault).Label);
        dialogs.Accept();
        Assert.True(await renaming);
    }
}
