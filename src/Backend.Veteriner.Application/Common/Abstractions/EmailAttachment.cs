namespace Backend.Veteriner.Application.Common.Abstractions;

/// <summary>E-posta dosya eki (bellekte); <see cref="IEmailSender"/> ve anlık gönderici aynı biçimi kullanır.</summary>
public sealed record EmailAttachment(string FileName, byte[] Content, string ContentType) : IEmailAttachment;
