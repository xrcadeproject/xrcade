using System;

namespace Xrcade.Serial;

public static class SerialChannels
{
    /// <summary>
    /// Creates (but does not open) the channel for an endpoint. The channel follows later changes of
    /// the endpoint (see <see cref="SerialEndpoint"/>) until it is disposed.
    /// </summary>
    public static ISerialChannel Create(SerialEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        switch (endpoint.Transport)
        {
            case SerialTransport.ComPort:
                var com = new ComPortChannel(endpoint.LegacyPort, endpoint.BaudRate)
                {
                    ExperimentalBaudOverride = endpoint.ExperimentalBaudOverride,
                };
                void FollowCom() => com.ExperimentalBaudOverride = endpoint.ExperimentalBaudOverride;
                endpoint.SettingsChanged += FollowCom;
                com.Disposed += () => endpoint.SettingsChanged -= FollowCom;
                return com;
            case SerialTransport.Hook:
                var hooked = new HookedSerialChannel(endpoint.GameProcess, endpoint.GamePort)
                {
                    ExperimentalBaudOverride = endpoint.ExperimentalBaudOverride,
                };
                void Follow()
                {
                    hooked.SetTarget(endpoint.GameProcess, endpoint.GamePort);
                    hooked.ExperimentalBaudOverride = endpoint.ExperimentalBaudOverride;
                }
                endpoint.SettingsChanged += Follow;
                hooked.Disposed += () => endpoint.SettingsChanged -= Follow;
                return hooked;
            default:
                throw new ArgumentOutOfRangeException(nameof(endpoint));
        }
    }
}
