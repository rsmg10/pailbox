using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace S3Explorer.Desktop.Views;

/// <summary>Confirm / prompt / message box. Closes with the entered text (or "" for confirm), or null when cancelled.</summary>
public sealed class MessageWindow : Window
{
    public MessageWindow() : this("", "", "OK", false, null) { }

    public MessageWindow(string title, string message, string confirmText, bool destructive, string? prompt, bool showCancel = true)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var input = prompt == null ? null : new TextBox { Text = prompt, Margin = new Thickness(0, 10, 0, 0), Name = "PromptInput" };
        var confirm = new Button { Content = confirmText, IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        confirm.Classes.Add(destructive ? "danger" : "accent");
        confirm.Click += (_, _) => Close(input?.Text ?? "");
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsVisible = showCancel };
        cancel.Click += (_, _) => Close(null);

        var body = new StackPanel { Margin = new Thickness(20), Spacing = 4 };
        body.Children.Add(new TextBlock { Text = title, Classes = { "h1" }, Margin = new Thickness(0, 0, 0, 8) });
        body.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        if (input != null) body.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        body.Children.Add(buttons);
        Content = body;

        Opened += (_, _) =>
        {
            if (input == null) { confirm.Focus(); return; }
            input.Focus();
            input.SelectAll();
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(null); };
    }
}
