namespace LlmLauncher.ViewModels;

public sealed partial class MainViewModel
{
    private ClientConnectionViewModel? _clientConnection;
    public ClientConnectionViewModel ClientConnection => _clientConnection ??= new(_launch);
}
