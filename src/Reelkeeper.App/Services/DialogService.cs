using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Reelkeeper.App.Services;

/// <summary>File pickers, confirmations and modal dialogs, behind an interface so view models and headless tests don't touch windows.</summary>
public interface IDialogService
{
    Task<string?> PickFolderAsync(string title);
    Task<string?> PickCatalogFileAsync();
    Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string cancelText = "Cancel");
    /// <summary>Shows a view model in a modal window (its View is found by the ViewLocator) and returns when it closes.</summary>
    Task ShowAsync(object viewModel, string title);
}

public sealed class DialogService : IDialogService
{
    private static Window? Owner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public async Task<string?> PickFolderAsync(string title)
    {
        if (Owner?.StorageProvider is not { } sp) return null;
        var r = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return r.Count > 0 ? r[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickCatalogFileAsync()
    {
        if (Owner?.StorageProvider is not { } sp) return null;
        var r = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open catalog", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Reelkeeper catalog") { Patterns = new[] { "*.reelkeeper", "*.darkroom" } } },
        });
        return r.Count > 0 ? r[0].TryGetLocalPath() : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string cancelText = "Cancel")
    {
        if (Owner is null) return true;
        var result = false;
        var win = new Window { Title = title, Width = 460, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, ShowInTaskbar = false };
        var ok = new Button { Content = okText, Classes = { "accent" }, MinWidth = 90 };
        var cancel = new Button { Content = cancelText, MinWidth = 90 };
        ok.Click += (_, _) => { result = true; win.Close(); };
        cancel.Click += (_, _) => win.Close();
        win.Content = new StackPanel
        {
            Margin = new Thickness(22), Spacing = 18,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        await win.ShowDialog(Owner);
        return result;
    }

    public async Task ShowAsync(object viewModel, string title)
    {
        if (Owner is null) return;
        var win = new Window
        {
            Title = title, Width = 560, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false, ShowInTaskbar = false, Content = new ContentControl { Content = viewModel },
        };
        if (viewModel.GetType().GetProperty("Close") is { CanWrite: true } p && p.PropertyType == typeof(Action)) p.SetValue(viewModel, (Action)win.Close);
        await win.ShowDialog(Owner);
    }
}
