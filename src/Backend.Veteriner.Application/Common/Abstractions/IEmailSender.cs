namespace Backend.Veteriner.Application.Common.Abstractions;

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default, bool isHtml = false);

    /// <summary>Ekli düz metin e-posta; ekler outbox satırında taşınır, gönderim yine işlemle aynı commit'e bağlıdır.</summary>
    Task SendAsync(string to, string subject, string body, IReadOnlyList<EmailAttachment> attachments, CancellationToken ct = default);
}
    