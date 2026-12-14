using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace RemoteDeck.Services;

public static class WolService
{
    public static async Task SendMagicPacketAsync(string macAddress)
    {
        var clean = Regex.Replace(macAddress ?? string.Empty, "[^0-9A-Fa-f]", "");
        if (clean.Length != 12)
            throw new ArgumentException("Invalid MAC address format. Use e.g. AA:BB:CC:DD:EE:FF");

        var macBytes = new byte[6];
        for (int i = 0; i < 6; i++)
            macBytes[i] = Convert.ToByte(clean.Substring(i * 2, 2), 16);

        var packet = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++)
            packet[i] = 0xFF;
        for (int i = 0; i < 16; i++)
            Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);

        using var udp = new UdpClient { EnableBroadcast = true };
        await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }
}
