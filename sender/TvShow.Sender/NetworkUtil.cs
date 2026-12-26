using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TvShow.Sender;

internal static class NetworkUtil
{
    public static string GetPrimaryIPv4()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 53));
            if (socket.LocalEndPoint is IPEndPoint local && !IPAddress.IsLoopback(local.Address))
                return local.Address.ToString();
        }
        catch
        {
            // Fall through to interface enumeration.
        }

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up ||
                ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(ua.Address))
                    return ua.Address.ToString();
            }
        }
        return "127.0.0.1";
    }

    public static string GetLocalIPv4For(IPAddress remote)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(remote, 9));
            if (socket.LocalEndPoint is IPEndPoint local)
                return local.Address.ToString();
        }
        catch
        {
            // Use the primary address as a fallback.
        }
        return GetPrimaryIPv4();
    }
}
