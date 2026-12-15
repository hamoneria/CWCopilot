using System.Windows.Input;

namespace CWCopilot.Desktop.ViewModels;

public sealed class AsyncRelayCommand(
    Func<Task> execute,
    Func<bool>? canExecute = null,
    bool allowConcurrent = false) : ICommand
{
    private bool _isExecuting;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) =>
        (allowConcurrent || !_isExecuting) && (canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        if (!allowConcurrent)
        {
            _isExecuting = true;
            RaiseCanExecuteChanged();
        }
        try
        {
            await execute().ConfigureAwait(true);
        }
        finally
        {
            if (!allowConcurrent)
            {
                _isExecuting = false;
                RaiseCanExecuteChanged();
            }
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
