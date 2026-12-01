using Avalonia.Controls;
using Avalonia.Controls.Templates;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Reelkeeper.App;

/// <summary>
/// Finds the View for a ViewModel by name: Reelkeeper.App.Shell.ViewModels.FooViewModel -> Reelkeeper.App.Shell.Views.FooView, and
/// the same inside Viewer. Used by App.axaml and by every ContentControl that shows a view model.
/// </summary>
public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? data)
    {
        if (data is null) return null;
        var name = data.GetType().FullName!.Replace(".ViewModels.", ".Views.").Replace("ViewModel", "View");
        var type = data.GetType().Assembly.GetType(name);
        if (type != null && Activator.CreateInstance(type) is Control c) { c.DataContext ??= data; return c; }
        return new TextBlock { Text = "No view for " + data.GetType().Name, Foreground = Avalonia.Media.Brushes.OrangeRed };
    }

    public bool Match(object? data) => data is ObservableObject;
}
