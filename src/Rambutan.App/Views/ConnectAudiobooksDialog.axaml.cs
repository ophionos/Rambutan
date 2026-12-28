using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

/// <summary>Connects an audiobook server, or signs in to one again. Closes with true once it did.</summary>
public partial class ConnectAudiobooksDialog : Window
{
    // Designer only
    public ConnectAudiobooksDialog() => InitializeComponent();

    public ConnectAudiobooksDialog(ConnectAudiobooksViewModel vm) : this()
    {
        DataContext = vm;
        vm.Succeeded += OnSucceeded;
        vm.FocusMoved += MoveFocus;
        Opened += (_, _) =>
        {
            // The address is known: straight to its fields.
            if (vm.IsAgain)
                vm.AcceptCommand.Execute(null);
            else
                MoveFocus();
        };
        // It grows once the server is found; without this only downward, off the screen.
        SizeChanged += (_, _) => Center();
        Closed += (_, _) =>
        {
            vm.Succeeded -= OnSucceeded;
            vm.FocusMoved -= MoveFocus;
            vm.Cancel();
        };
    }

    public static Task ShowAsync(Control page, ConnectAudiobooksViewModel vm) =>
        TopLevel.GetTopLevel(page) is Window owner
            ? new ConnectAudiobooksDialog(vm).ShowDialog<bool>(owner)
            : Task.CompletedTask;

    private void Center()
    {
        if (Owner is not Window owner)
            return;
        var (x, y) = ((owner.Bounds.Width - Bounds.Width) / 2, (owner.Bounds.Height - Bounds.Height) / 2);
        Position = owner.Position + PixelPoint.FromPoint(new Point(x, Math.Max(0, y)), owner.DesktopScaling);
    }

    private void OnSucceeded() => Close(true);

    /// <summary>To the first field still to fill, once it is shown and enabled.</summary>
    private void MoveFocus() => Dispatcher.UIThread.Post(() =>
    {
        if (DataContext is not ConnectAudiobooksViewModel vm)
            return;
        var box = !vm.IsFound ? AddressBox
            : vm.ShowsKey ? KeyBox
            : vm.Username.Length == 0 ? UsernameBox
            : PasswordBox;
        box.Focus();
        if (box == AddressBox || box == KeyBox)
            box.SelectAll();
    }, DispatcherPriority.Loaded);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
