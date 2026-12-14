using System.Net.Sockets;
using RemoteDeck.Models;

namespace RemoteDeck.Services;

public static class PingService
{
    public static async Task CheckAllAsync(
        IEnumerable<ConnectionItem> connections,
        CancellationToken cancellationToken = default)
    {
        var list = connections.ToList();
        using var semaphore = new SemaphoreSlim(25);
        var tasks = list.Select(async conn =>
        {
            bool acquired = false;
            try
            {
                await semaphore.WaitAsync(cancellationToken);
                acquired = true;
                conn.Status = OnlineStatus.Checking;
                var isOnline = await CheckTcpPortAsync(conn.Host, conn.Port, 750, cancellationToken);
                if (!cancellationToken.IsCancellationRequested)
                    conn.Status = isOnline ? OnlineStatus.Online : OnlineStatus.Offline;
            }
            catch (OperationCanceledException)
            {
                // Safely cancelled by a newer refresh click
            }
            catch
            {
                conn.Status = OnlineStatus.Offline;
            }
            finally
            {
                if (acquired)
                    semaphore.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            // Expected when cancelled
        }
    }

    public static async Task<bool> CheckTcpPortAsync(
        string host, int port, int timeoutMs = 750, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
