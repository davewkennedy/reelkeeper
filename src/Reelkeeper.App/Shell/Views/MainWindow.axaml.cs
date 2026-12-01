using Avalonia.Controls;
using Avalonia.Input;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.Views;

/// <summary>Keyboard map (SDD 4.12). Single-key shortcuts are ignored while a text box has focus.</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var typing = FocusManager?.GetFocusedElement() is TextBox or CalendarDatePicker;

        // Ctrl chords work everywhere
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.F: vm.Filter.FocusSearch?.Invoke(); e.Handled = true; return;
                case Key.I: vm.ImportCommand.Execute(null); e.Handled = true; return;
                case Key.O: vm.OpenCatalogCommand.Execute(null); e.Handled = true; return;
                case Key.N: vm.NewCatalogCommand.Execute(null); e.Handled = true; return;
                case Key.Delete: vm.RemoveSelectedCommand.Execute(null); e.Handled = true; return;
                case Key.B: vm.AddToCollectionCommand.Execute(null); e.Handled = true; return;
                case Key.A when !typing: _ = vm.Grid.SelectAllAsync(); e.Handled = true; return;
            }
            return;
        }
        if (typing) { if (e.Key == Key.Escape) { Focus(); e.Handled = true; } return; }
        if (!vm.HasCatalog) return;

        e.Handled = true;
        switch (e.Key)
        {
            case Key.D0: case Key.NumPad0: _ = vm.SetRatingAsync(0); break;
            case Key.D1: case Key.NumPad1: _ = vm.SetRatingAsync(1); break;
            case Key.D2: case Key.NumPad2: _ = vm.SetRatingAsync(2); break;
            case Key.D3: case Key.NumPad3: _ = vm.SetRatingAsync(3); break;
            case Key.D4: case Key.NumPad4: _ = vm.SetRatingAsync(4); break;
            case Key.D5: case Key.NumPad5: _ = vm.SetRatingAsync(5); break;
            case Key.P: _ = vm.SetFlagAsync(Flag.Pick); break;
            case Key.X: _ = vm.SetFlagAsync(Flag.Reject); break;
            case Key.U: _ = vm.SetFlagAsync(Flag.None); break;
            case Key.D6: case Key.NumPad6: _ = vm.SetLabelAsync(ColorLabel.Red); break;
            case Key.D7: case Key.NumPad7: _ = vm.SetLabelAsync(ColorLabel.Yellow); break;
            case Key.D8: case Key.NumPad8: _ = vm.SetLabelAsync(ColorLabel.Green); break;
            case Key.D9: case Key.NumPad9: _ = vm.SetLabelAsync(ColorLabel.Blue); break;
            case Key.G: vm.ShowGridCommand.Execute(null); break;
            case Key.E: case Key.Enter: vm.ShowViewerCommand.Execute(null); break;
            case Key.Escape: if (vm.IsViewerMode || vm.IsTimelineMode) vm.ShowGridCommand.Execute(null); else vm.Grid.ClearSelection(); break;
            case Key.Tab: vm.ToggleLeftPanelCommand.Execute(null); break;
            case Key.Left when vm.IsGridMode: vm.Grid.Move(-1, shift); break;
            case Key.Right when vm.IsGridMode: vm.Grid.Move(1, shift); break;
            case Key.Up when vm.IsGridMode: vm.Grid.Move(-vm.Grid.Columns, shift); break;
            case Key.Down when vm.IsGridMode: vm.Grid.Move(vm.Grid.Columns, shift); break;
            case Key.Home when vm.IsGridMode: vm.Grid.Move(-int.MaxValue / 2, shift); break;
            case Key.End when vm.IsGridMode: vm.Grid.Move(int.MaxValue / 2, shift); break;
            default: e.Handled = false; break;
        }
    }
}
