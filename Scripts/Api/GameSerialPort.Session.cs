namespace Xrcade.Api;

public partial class GameSerialPort
{
    /// <summary>
    /// A short text that stays with the running game while it has the port open, also when XRCade restarts.
    /// For what the game says only once, such as "start sending". Empty when there is none or the port is closed.
    /// </summary>
    public string SessionNote
    {
        get => _channel is { IsOpen: true } ? _channel.SessionNote ?? "" : "";
        set
        {
            if (_channel is { IsOpen: true })
                _channel.SessionNote = string.IsNullOrEmpty(value) ? null : value;
        }
    }
}
