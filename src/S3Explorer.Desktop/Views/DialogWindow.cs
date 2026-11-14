using Avalonia.Controls;
using Avalonia.Input;

namespace S3Explorer.Desktop.Views;

/// <summary>Base for dialog windows: centred on the owner, Escape cancels.</summary>
public class DialogWindow : Window
{
    public DialogWindow()
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
    }
}
