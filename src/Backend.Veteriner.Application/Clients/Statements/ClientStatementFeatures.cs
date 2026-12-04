using System.Text;
using Backend.Veteriner.Application.CareInstructions.Commands.SendEmail;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Shared;
using FluentValidation;
using Mediator;

namespace Backend.Veteriner.Application.Clients.Statements;

/// <summary>GET /clients/{id}/statement (M4): tarih aralığında yürüyen bakiyeli hesap ekstresi.</summary>
public sealed record GetClientStatementQuery(Guid ClientId, DateOnly? From, DateOnly? To) : IRequest<Result<ClientStatementDto>>;

/// <summary>GET /clients/{id}/statement/pdf: aynı ekstre, PDF.</summary>
public sealed record ExportClientStatementPdfQuery(Guid ClientId, DateOnly? From, DateOnly? To)
    : IRequest<Result<ClientStatementPdfFile>>, IAuditableRequest
{
    public string AuditAction => "Clients.StatementPdf";
    public string? AuditTarget => $"ClientId={ClientId};From={From:yyyy-MM-dd};To={To:yyyy-MM-dd}";
}

public sealed record ClientStatementPdfFile(byte[] Content, string FileName);

/// <summary>
/// POST /clients/{id}/statement/send-email: ekstre PDF'ini müşterinin kayıtlı e-postasına ekli gönderir. İşlemsel iletidir
/// (hatırlatma tercihine bakılmaz); e-posta outbox'a yazılır. Alıcı adresi denetimde tutulmaz.
/// </summary>
public sealed record SendClientStatementEmailCommand(Guid ClientId, DateOnly? From, DateOnly? To)
    : IRequest<Result<ClientStatementEmailResultDto>>, IAuditableRequest
{
    public string AuditAction => "Clients.StatementEmail";
    public string? AuditTarget => $"ClientId={ClientId};From={From:yyyy-MM-dd};To={To:yyyy-MM-dd}";
}

public sealed class GetClientStatementQueryValidator : AbstractValidator<GetClientStatementQuery>
{
    public GetClientStatementQueryValidator() => RuleFor(x => x.ClientId).NotEmpty();
}

public sealed class ExportClientStatementPdfQueryValidator : AbstractValidator<ExportClientStatementPdfQuery>
{
    public ExportClientStatementPdfQueryValidator() => RuleFor(x => x.ClientId).NotEmpty();
}

public sealed class SendClientStatementEmailCommandValidator : AbstractValidator<SendClientStatementEmailCommand>
{
    public SendClientStatementEmailCommandValidator() => RuleFor(x => x.ClientId).NotEmpty();
}

public sealed class GetClientStatementQueryHandler : IRequestHandler<GetClientStatementQuery, Result<ClientStatementDto>>
{
    private readonly ClientStatementReader _reader;

    public GetClientStatementQueryHandler(ClientStatementReader reader) => _reader = reader;

    public async ValueTask<Result<ClientStatementDto>> Handle(GetClientStatementQuery request, CancellationToken ct)
    {
        var read = await _reader.ReadAsync(request.ClientId, request.From, request.To, ct);
        return read.IsSuccess
            ? Result<ClientStatementDto>.Success(read.Value!.Statement)
            : Result<ClientStatementDto>.Failure(read.Error);
    }
}

public sealed class ExportClientStatementPdfQueryHandler : IRequestHandler<ExportClientStatementPdfQuery, Result<ClientStatementPdfFile>>
{
    private readonly ClientStatementReader _reader;
    private readonly TimeProvider _timeProvider;

    public ExportClientStatementPdfQueryHandler(ClientStatementReader reader, TimeProvider timeProvider)
    {
        _reader = reader;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClientStatementPdfFile>> Handle(ExportClientStatementPdfQuery request, CancellationToken ct)
    {
        var read = await _reader.ReadAsync(request.ClientId, request.From, request.To, ct);
        if (!read.IsSuccess)
            return Result<ClientStatementPdfFile>.Failure(read.Error);

        var document = read.Value!;
        var content = ClientStatementPdfWriter.Write(document, _timeProvider.GetUtcNow().UtcDateTime);
        return Result<ClientStatementPdfFile>.Success(new ClientStatementPdfFile(content, ClientStatementPdfWriter.FileName(document.Statement)));
    }
}

public sealed class SendClientStatementEmailCommandHandler
    : IRequestHandler<SendClientStatementEmailCommand, Result<ClientStatementEmailResultDto>>
{
    private readonly ClientStatementReader _reader;
    private readonly IRepository<Client> _clients;
    private readonly IEmailSender _email;
    private readonly TimeProvider _timeProvider;

    public SendClientStatementEmailCommandHandler(
        ClientStatementReader reader, IRepository<Client> clients, IEmailSender email, TimeProvider timeProvider)
    {
        _reader = reader;
        _clients = clients;
        _email = email;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ClientStatementEmailResultDto>> Handle(SendClientStatementEmailCommand request, CancellationToken ct)
    {
        var read = await _reader.ReadAsync(request.ClientId, request.From, request.To, ct);
        if (!read.IsSuccess)
            return Result<ClientStatementEmailResultDto>.Failure(read.Error);

        var document = read.Value!;
        var deleted = document.Client.EnsureNotDeleted();
        if (!deleted.IsSuccess)
            return Result<ClientStatementEmailResultDto>.Failure(deleted.Error);
        if (string.IsNullOrWhiteSpace(document.Client.Email))
        {
            return Result<ClientStatementEmailResultDto>.Failure(
                "ClientStatements.ClientEmailMissing", "Müşterinin kayıtlı e-postası yok; önce müşteri kartına e-posta ekleyin ya da PDF'i indirin.");
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var pdf = ClientStatementPdfWriter.Write(document, utcNow);
        var message = ClientStatementEmails.Compose(document);
        await _email.SendAsync(
            document.Client.Email,
            message.Subject,
            message.Body,
            [new EmailAttachment(ClientStatementPdfWriter.FileName(document.Statement), pdf, "application/pdf")],
            ct);
        await _clients.SaveChangesAsync(ct); // tamponu (outbox) yazar

        return Result<ClientStatementEmailResultDto>.Success(
            new ClientStatementEmailResultDto(utcNow, CareInstructionEmails.Mask(document.Client.Email)));
    }
}

/// <summary>Hesap ekstresi e-postası: düzenleyen, dönem, dönem sonu bakiyesi; ayrıntı ekteki PDF'tedir.</summary>
public static class ClientStatementEmails
{
    public sealed record Message(string Subject, string Body);

    public static Message Compose(ClientStatementDocument document)
    {
        var statement = document.Statement;
        var issuer = document.Issuer;
        var body = new StringBuilder()
            .AppendLine("Merhaba,")
            .AppendLine()
            .AppendLine($"{issuer.Name} hesap ekstrenizi ekte gönderdi.")
            .AppendLine()
            .AppendLine($"Dönem: {ClientStatementPdfWriter.PeriodText(statement)}")
            .AppendLine($"Dönem sonu bakiyesi: {ClientStatementPdfWriter.BalanceText(statement.ClosingBalance)}")
            .AppendLine();
        if (!string.IsNullOrWhiteSpace(issuer.Phone))
            body.AppendLine($"Sorunuz olursa bizi arayabilirsiniz: {issuer.Phone}").AppendLine();
        body.AppendLine(issuer.Name);
        return new Message($"{issuer.Name}: hesap ekstreniz", body.ToString());
    }
}
