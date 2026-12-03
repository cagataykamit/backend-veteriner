using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Reminders.Contracts.Dtos;
using Backend.Veteriner.Application.Reminders.Specs;
using Backend.Veteriner.Domain.Reminders;
using Backend.Veteriner.Domain.Shared;
using Mediator;

namespace Backend.Veteriner.Application.Reminders.Queries.GetSettings;

public sealed class GetReminderSettingsQueryHandler
    : IRequestHandler<GetReminderSettingsQuery, Result<ReminderSettingsDto>>
{
    private readonly ITenantContext _tenantContext;
    private readonly IReadRepository<TenantReminderSettings> _settingsRead;
    private readonly TimeProvider _timeProvider;

    public GetReminderSettingsQueryHandler(
        ITenantContext tenantContext,
        IReadRepository<TenantReminderSettings> settingsRead,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _settingsRead = settingsRead;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result<ReminderSettingsDto>> Handle(GetReminderSettingsQuery request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result<ReminderSettingsDto>.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        // Kayıt yoksa varsayılan (UpdatedAtUtc boş).
        var row = await _settingsRead.FirstOrDefaultAsync(new TenantReminderSettingsByTenantSpec(tenantId), ct)
                  ?? TenantReminderSettings.CreateDefault(tenantId, _timeProvider.GetUtcNow().UtcDateTime);

        return Result<ReminderSettingsDto>.Success(ReminderSettingsDto.From(row));
    }
}
