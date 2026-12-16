using System.Windows.Input;

namespace EkosLive.Plugin;

/// <summary>A button command for the options page.</summary>
public sealed class DelegateCommand : ICommand
{
    private readonly Action<object?> execute;

    public DelegateCommand(Action<object?> execute) => this.execute = execute;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute(parameter);
}
