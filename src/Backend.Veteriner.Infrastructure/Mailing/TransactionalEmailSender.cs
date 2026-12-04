using System.Text.Json;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Outbox;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Mailing;

public sealed class TransactionalEmailSender : IEmailSender
{
    private readonly IOutboxBuffer _buffer;
    private readonly ILogger<TransactionalEmailSender> _logger;

    public TransactionalEmailSender(IOutboxBuffer buffer, ILogger<TransactionalEmailSender> logger)
    {
        _buffer = buffer;
        _logger = logger;
    }

    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default, bool isHtml = false)
        => EnqueueAsync(new EmailOutboxPayload { To = to, Subject = subject, Body = body, IsHtml = isHtml }, ct);

    public Task SendAsync(string to, string subject, string body, IReadOnlyList<EmailAttachment> attachments, CancellationToken ct = default)
        => EnqueueAsync(
            new EmailOutboxPayload
            {
                To = to,
                Subject = subject,
                Body = body,
                Attachments = attachments
                    .Select(a => new EmailOutboxAttachment
                    {
                        FileName = a.FileName,
                        ContentType = a.ContentType,
                        ContentBase64 = Convert.ToBase64String(a.Content),
                    })
                    .ToList(),
            },
            ct);

    private async Task EnqueueAsync(EmailOutboxPayload payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);

        await _buffer.EnqueueAsync(OutboxMessageTypes.Email, json, ct);
        _logger.LogInformation("TransactionalEmailSender: Enqueued to buffer (len={Len})", json.Length);
    }
}
