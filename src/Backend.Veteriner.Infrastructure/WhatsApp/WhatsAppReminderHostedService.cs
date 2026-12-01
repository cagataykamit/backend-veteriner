using Backend.Veteriner.Application.WhatsApp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backend.Veteriner.Infrastructure.WhatsApp;

/// <summary>WhatsApp hatırlatma işini <c>WhatsApp:Processor:IntervalSeconds</c> aralıkla çalıştırır.</summary>
public sealed class WhatsAppReminderHostedService : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly WhatsAppProcessorOptions _options;
    private readonly ILogger<WhatsAppReminderHostedService> _logger;

    public WhatsAppReminderHostedService(IServiceProvider sp, IOptions<WhatsAppOptions> options, ILogger<WhatsAppReminderHostedService> logger)
    {
        _sp = sp;
        _options = options.Value.Processor;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("WhatsApp hatırlatma işi kapalı (WhatsApp:Processor:Enabled=false).");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(15, _options.IntervalSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = _sp.CreateScope();
                await scope.ServiceProvider.GetRequiredService<WhatsAppReminderProcessor>().ProcessOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WhatsApp hatırlatma turu başarısız.");
            }
        }
    }
}
