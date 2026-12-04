namespace Backend.Veteriner.Application.Common.Outbox;

public sealed class EmailOutboxPayload
{
    public required string To { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public bool IsHtml { get; init; } = false;

    /// <summary>Dosya ekleri (ör. hesap ekstresi PDF'i); yoksa null. İçerik base64 olarak outbox satırında taşınır.</summary>
    public IReadOnlyList<EmailOutboxAttachment>? Attachments { get; init; }
}

public sealed class EmailOutboxAttachment
{
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required string ContentBase64 { get; init; }
}
