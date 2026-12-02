using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;

namespace FreeKeeper.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand : ICommand
{
    readonly Action<object?> _execute;
    readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
}

/// <summary>A sidebar page.</summary>
public abstract class PageViewModel : ObservableObject
{
    public abstract string NavLabel { get; }
    public abstract string Title { get; }
    public abstract string Subtitle { get; }
    public abstract ImageSource Icon { get; }

    bool _isBusy;
    public bool IsBusy { get => _isBusy; set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

    string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    public virtual void OnShown() { }
    public virtual void OnHidden() { }

    /// <summary>Runs async work with the busy flag set and any error shown in a dialog.</summary>
    protected async void Guard(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
        finally { IsBusy = false; }
    }

    /// <summary>Like Guard but doesn't block other actions (for quick one-shot operations).</summary>
    protected static async void Fire(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }
}

/// <summary>Developer aid: "--analyze [--analyze-arg x]" runs the open page's main action unattended (used for screenshots).</summary>
public interface IDevRun
{
    void DevRun(string? arg);
}
