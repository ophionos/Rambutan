using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Rambutan.App.Views;

public partial class TextPromptDialog : Window
{
    // Designer only
    public TextPromptDialog()
    {
        InitializeComponent();
    }

    public TextPromptDialog(string title, string initialText) : this()
    {
        Title = title;
        InputBox.Text = initialText;
        // An empty name can't be accepted, and Cancel is there for leaving.
        InputBox.TextChanged += (_, _) => UpdateAccept();
        UpdateAccept();
        Opened += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void UpdateAccept() => AcceptButton.IsEnabled = !string.IsNullOrWhiteSpace(InputBox.Text);

    private void OnAccept(object? sender, RoutedEventArgs e) => Close(InputBox.Text?.Trim());

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
