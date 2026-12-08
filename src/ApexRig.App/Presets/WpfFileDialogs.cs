using System.Windows;
using System.Windows.Controls;
using ApexRig.App.Apply;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace ApexRig.App.Presets;

/// <summary>Production file pickers and the glass text prompt used by the Presets page.</summary>
public sealed class WpfFileDialogs(DialogService dialogs) : IFileDialogs
{
    private const string Filter = "ApexRig preset (*.json)|*.json";

    public Task<string?> OpenJson()
    {
        var d = new OpenFileDialog { Filter = Filter, Title = "Import preset", CheckFileExists = true };
        return Task.FromResult(d.ShowDialog() == true ? d.FileName : null);
    }

    public Task<string?> OpenExe()
    {
        var d = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Pick the game's program", CheckFileExists = true };
        return Task.FromResult(d.ShowDialog() == true ? d.FileName : null);
    }

    public Task<string?> PickFolder(string title, string? initial)
    {
        var d = new OpenFolderDialog { Title = title, Multiselect = false };
        if (initial is not null && Directory.Exists(initial)) d.InitialDirectory = initial;
        return Task.FromResult(d.ShowDialog() == true ? d.FolderName : null);
    }

    public async Task<bool> SaveJson(string suggestedName, string content)
    {
        var d = new SaveFileDialog { Filter = Filter, Title = "Export preset", FileName = suggestedName };
        if (d.ShowDialog() != true) return false;
        await File.WriteAllTextAsync(d.FileName, content);
        return true;
    }

    public async Task<string?> PromptText(string title, string label)
    {
        var box = new Wpf.Ui.Controls.TextBox { PlaceholderText = label, MinWidth = 360, Margin = new Thickness(0, 8, 0, 0) };
        var dialog = DialogStyling.Apply(new ContentDialog(dialogs.Host)
        {
            Title = title,
            Content = new StackPanel { Children = { new System.Windows.Controls.TextBlock { Text = label }, box } },
            PrimaryButtonText = "Save",
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = "Cancel",
        });
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    public async Task<bool> Confirm(string title, string message)
    {
        var dialog = DialogStyling.Apply(new ContentDialog(dialogs.Host)
        {
            Title = title,
            Content = new System.Windows.Controls.TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
            PrimaryButtonText = "Delete",
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "Cancel",
        });
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
