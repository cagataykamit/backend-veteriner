using System.Net.Sockets;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.Options;
using Vetinity.Bridge.Queue;

namespace Vetinity.Bridge.Dicom;

/// <summary>
/// DICOM C-STORE/C-ECHO alıcısı (Konica Minolta Regius Σ II; ADR-059 K1, K6). Yalnız sıkıştırılmamış aktarım sözdizimleri kabul
/// edilir: cihaz sıkıştırılmışı önerirse eşleşmede sıkıştırılmamışa döner; sunucu önizlemeyi yerel kod çözücü olmadan üretir.
/// Her görüntü dosya olarak kuyruğa yazılır; yazılamazsa cihaza hata döner ve cihaz yeniden gönderir.
/// </summary>
public sealed class DicomScpService : BackgroundService
{
    public const string Protocol = "dicom";

    private readonly DicomListenerOptions _options;
    private readonly IDicomServerFactory _serverFactory;
    private readonly FileQueue _queue;
    private readonly BridgeState _state;
    private readonly TimeProvider _time;
    private readonly ILogger<DicomScpService> _logger;

    public DicomScpService(
        IOptions<BridgeOptions> options,
        IDicomServerFactory serverFactory,
        FileQueue queue,
        BridgeState state,
        TimeProvider time,
        ILogger<DicomScpService> logger)
    {
        _options = options.Value.Dicom;
        _serverFactory = serverFactory;
        _queue = queue;
        _state = state;
        _time = time;
        _logger = logger;
    }

    internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        IDicomServer server;
        try
        {
            var context = new StoreScpContext(_options, _queue, _time, _logger);
            server = string.IsNullOrWhiteSpace(_options.BindAddress)
                ? _serverFactory.Create<StoreScp>(_options.Port, userState: context)
                : _serverFactory.Create<StoreScp>(_options.BindAddress, _options.Port, userState: context);
        }
        catch (Exception ex) when (ex is SocketException or DicomNetworkException)
        {
            _state.SetListener(new ListenerInfo("dicom-scp", _options.Port, _options.DeviceName, $"error: {ex.Message}", _options.AeTitle));
            _state.ReportError($"DICOM portu {_options.Port} açılamadı: {ex.Message}", _time.GetUtcNow().UtcDateTime);
            _logger.LogError(ex, "DICOM dinleyicisi açılamadı");
            Started.TrySetException(ex);
            return;
        }

        using (server)
        {
            _state.SetListener(new ListenerInfo("dicom-scp", _options.Port, _options.DeviceName, "listening", _options.AeTitle));
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}

/// <summary>Bağlantı başına oluşturulan <see cref="StoreScp"/> örneklerinin ortak bağlamı (fo-dicom <c>UserState</c>).</summary>
internal sealed record StoreScpContext(DicomListenerOptions Options, FileQueue Queue, TimeProvider Time, ILogger Logger);

internal sealed class StoreScp : DicomService, IDicomServiceProvider, IDicomCStoreProvider, IDicomCEchoProvider
{
    internal static readonly DicomTransferSyntax[] AcceptedSyntaxes =
    [
        DicomTransferSyntax.ExplicitVRLittleEndian,
        DicomTransferSyntax.ImplicitVRLittleEndian,
        DicomTransferSyntax.ExplicitVRBigEndian,
    ];

    public StoreScp(INetworkStream stream, Encoding fallbackEncoding, ILogger log, DicomServiceDependencies dependencies)
        : base(stream, fallbackEncoding, log, dependencies)
    {
    }

    private StoreScpContext Context => (StoreScpContext)UserState;

    public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        var expected = Context.Options.AeTitle;
        if (!string.IsNullOrWhiteSpace(expected)
            && !string.Equals(association.CalledAE?.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            Context.Logger.LogWarning("DICOM bağlantısı reddedildi: hedef AE '{Called}', beklenen '{Expected}'", association.CalledAE, expected);
            return SendAssociationRejectAsync(
                DicomRejectResult.Permanent, DicomRejectSource.ServiceUser, DicomRejectReason.CalledAENotRecognized);
        }

        foreach (var pc in association.PresentationContexts)
        {
            if (pc.AbstractSyntax == DicomUID.Verification)
                pc.AcceptTransferSyntaxes(AcceptedSyntaxes);
            else if (pc.AbstractSyntax.StorageCategory != DicomStorageCategory.None)
                pc.AcceptTransferSyntaxes(AcceptedSyntaxes);
        }

        return SendAssociationAcceptAsync(association);
    }

    public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();

    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason)
        => Context.Logger.LogInformation("DICOM bağlantısı kesildi: {Source} {Reason}", source, reason);

    public void OnConnectionClosed(Exception exception)
    {
        if (exception is not null)
            Context.Logger.LogInformation("DICOM bağlantısı hatayla kapandı: {Message}", exception.Message);
    }

    public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        try
        {
            var item = new QueueItem(
                QueueItemKind.DicomInstance, Context.Options.DeviceName, DicomScpService.Protocol,
                Context.Time.GetUtcNow().UtcDateTime, "application/dicom");
            await Context.Queue.EnqueueAsync(item, (stream, _) => request.File.SaveAsync(stream), CancellationToken.None);
            return new DicomCStoreResponse(request, DicomStatus.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DicomException)
        {
            Context.Logger.LogError(ex, "DICOM görüntüsü kuyruğa yazılamadı");
            return new DicomCStoreResponse(request, DicomStatus.ProcessingFailure);
        }
    }

    public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e)
    {
        Context.Logger.LogWarning(e, "DICOM alımında hata");
        return Task.CompletedTask;
    }

    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request)
        => Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));
}
