using Backend.Veteriner.Application.Visits.Contracts.Dtos;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Visits.Queries.GetOpenItemVisits;

/// <summary>Bugün "Açık işler" özetindeki ziyaret sayısının arkasındaki ziyaretler (docs/OPEN_ITEMS_API_CONTRACT.md madde 10).</summary>
/// <param name="ClinicId">Klinik bağlamı yoksa zorunlu.</param>
/// <param name="FromDate">Yalnız <c>Uncharged</c>: geliş günü başlangıcı (İstanbul, dahil). İkisi de boşsa Bugün penceresi (son 30 gün).</param>
/// <param name="ToDate">Yalnız <c>Uncharged</c>: geliş günü bitişi (İstanbul, dahil).</param>
/// <param name="Page">1'den başlar.</param>
/// <param name="PageSize">1–<see cref="GetOpenItemVisitsQueryHandler.MaxPageSize"/>.</param>
public sealed record GetOpenItemVisitsQuery(
    Guid? ClinicId,
    OpenItemVisitKind Kind,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    int Page = 1,
    int PageSize = GetOpenItemVisitsQueryHandler.DefaultPageSize) : IRequest<Result<OpenItemVisitsDto>>;
