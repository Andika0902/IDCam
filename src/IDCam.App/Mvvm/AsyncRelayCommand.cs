using System.Windows.Input;

namespace IDCam.App.Mvvm;

/// <summary>Command async yang menolak eksekusi ganda dan tidak membiarkan exception lolos ke UI thread.</summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private readonly Action<Exception>? _onError;
    private bool _running;

    public AsyncRelayCommand(Func<Task> execute, Action<Exception>? onError = null)
    {
        _execute = execute;
        _onError = onError;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running;

    public async void Execute(object? parameter)
    {
        if (_running) return;
        SetRunning(true);
        try { await _execute(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _onError?.Invoke(ex); }
        finally { SetRunning(false); }
    }

    private void SetRunning(bool value)
    {
        _running = value;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
