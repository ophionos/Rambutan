using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Rambutan.App.Views;

namespace Rambutan.App.Tests;

public class ConfirmDialogTests
{
    [Theory]
    [InlineData(Key.Enter, true)]
    [InlineData(Key.Escape, false)]
    public Task Enter_Confirms_AndEscCancels(Key key, bool expected) => Headless.RunAsync(async () =>
    {
        ShellResources.Ensure();
        var owner = new Window();
        owner.Show();
        var dialog = new ConfirmDialog("Delete it?", "Delete");
        var answer = dialog.ShowDialog<bool>(owner);
        dialog.KeyPress(key, RawInputModifiers.None, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Escape, null);
        Assert.Equal(expected, await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        owner.Close();
    });
}
