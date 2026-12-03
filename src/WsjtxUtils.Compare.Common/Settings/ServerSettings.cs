namespace WsjtxUtils.Compare.Common.Settings;

public class ServerSettings
{
    public ServerSettings() : this("127.0.0.1", 2237)
    {
    }

    public ServerSettings(string address, int port)
    {
        Address = address;
        Port = port;
    }

    /// <summary>The local listen address, or the multicast group to join.</summary>
    public string Address { get; set; }

    /// <summary>The UDP port receiving WSJT-X messages.</summary>
    public int Port { get; set; }
}
