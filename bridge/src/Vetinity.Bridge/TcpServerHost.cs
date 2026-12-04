using System.Net;
using System.Net.Sockets;

namespace Vetinity.Bridge;

/// <summary>
/// Yerel ağ dinleyicilerinin ortak kabul döngüsü: port açılır, her bağlantı ayrı görevde işlenir, hata durumu panele yansır.
/// Port 0 verilirse işletim sistemi boş port seçer (testler); seçilen port <see cref="BoundPort"/>'tadır.
/// </summary>
public sealed class TcpServerHost
{
    private readonly TaskCompletionSource<int> _bound = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<int> BoundPort => _bound.Task;

    public async Task RunAsync(
        string? bindAddress, int port, Func<TcpClient, CancellationToken, Task> handle, ILogger logger, CancellationToken ct)
    {
        var address = string.IsNullOrWhiteSpace(bindAddress) ? IPAddress.Any : IPAddress.Parse(bindAddress);
        var listener = new TcpListener(address, port);
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            _bound.TrySetException(ex);
            throw;
        }

        _bound.TrySetResult(((IPEndPoint)listener.LocalEndpoint).Port);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            await handle(client, ct);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                        }
                        catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException)
                        {
                            logger.LogInformation("Bağlantı kapandı ({Remote}): {Message}", client.Client.RemoteEndPoint, ex.Message);
                        }
                    }
                }, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            listener.Stop();
        }
    }
}
