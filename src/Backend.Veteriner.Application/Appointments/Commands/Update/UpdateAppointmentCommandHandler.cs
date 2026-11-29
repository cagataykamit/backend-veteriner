using Backend.Veteriner.Application.Appointments;
using Backend.Veteriner.Application.Appointments.Access;
using Backend.Veteriner.Application.Appointments.IntegrationEvents;
using Backend.Veteriner.Application.Appointments.Specs;
using Backend.Veteriner.Application.Clinics.Access;
using Backend.Veteriner.Application.Clinics.AppointmentSettings;
using Backend.Veteriner.Application.Clinics.Specs;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Pets.Specs;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Application.Appointments.Commands.Update;

public sealed class UpdateAppointmentCommandHandler : IRequestHandler<UpdateAppointmentCommand, Result>
{
    private readonly ITenantContext _tenantContext;
    private readonly IClinicContext _clinicContext;
    private readonly IClinicReadScopeResolver _clinicScopeResolver;
    private readonly IReadRepository<Appointment> _appointmentsRead;
    private readonly IReadRepository<Clinic> _clinics;
    private readonly IReadRepository<Pet> _pets;
    private readonly IReadRepository<ClinicAppointmentSettings> _clinicAppointmentSettings;
    private readonly IReadRepository<ClinicWorkingHour> _clinicWorkingHoursRead;
    private readonly IRepository<Appointment> _appointmentsWrite;
    private readonly IAppointmentProjectionSnapshotFactory _snapshotFactory;
    private readonly IAppointmentIntegrationEventOutbox _eventOutbox;
    private readonly AppointmentAssignment _assignment;
    private readonly AppointmentScheduleOverridePolicy _overridePolicy;
    private readonly TimeProvider _timeProvider;

    public UpdateAppointmentCommandHandler(
        ITenantContext tenantContext,
        IClinicContext clinicContext,
        IClinicReadScopeResolver clinicScopeResolver,
        IReadRepository<Appointment> appointmentsRead,
        IReadRepository<Clinic> clinics,
        IReadRepository<Pet> pets,
        IReadRepository<ClinicAppointmentSettings> clinicAppointmentSettings,
        IReadRepository<ClinicWorkingHour> clinicWorkingHoursRead,
        IRepository<Appointment> appointmentsWrite,
        IAppointmentProjectionSnapshotFactory snapshotFactory,
        IAppointmentIntegrationEventOutbox eventOutbox,
        AppointmentAssignment assignment,
        AppointmentScheduleOverridePolicy overridePolicy,
        TimeProvider timeProvider)
    {
        _tenantContext = tenantContext;
        _clinicContext = clinicContext;
        _clinicScopeResolver = clinicScopeResolver;
        _appointmentsRead = appointmentsRead;
        _clinics = clinics;
        _pets = pets;
        _clinicAppointmentSettings = clinicAppointmentSettings;
        _clinicWorkingHoursRead = clinicWorkingHoursRead;
        _appointmentsWrite = appointmentsWrite;
        _snapshotFactory = snapshotFactory;
        _eventOutbox = eventOutbox;
        _assignment = assignment;
        _overridePolicy = overridePolicy;
        _timeProvider = timeProvider;
    }

    public async ValueTask<Result> Handle(UpdateAppointmentCommand request, CancellationToken ct)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result.Failure(
                "Tenants.ContextMissing",
                "Kiracı bağlamı yok. JWT tenant_id veya sorgu tenantId gerekir.");
        }

        var appointment = await _appointmentsRead.FirstOrDefaultAsync(new AppointmentByIdSpec(tenantId, request.Id), ct);
        if (appointment is null)
            return Result.Failure("Appointments.NotFound", "Randevu bulunamadı veya kiracıya ait değil.");

        var statusGuard = appointment.EnsureCanApplyStatus(request.Status);
        if (!statusGuard.IsSuccess)
            return Result.Failure(statusGuard.Error);

        var scheduledUtc = NormalizeToUtc(request.ScheduledAtUtc);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        if (request.Status == AppointmentStatus.Scheduled)
        {
            var window = AppointmentScheduleWindow.Validate(scheduledUtc, utcNow);
            if (!window.IsSuccess)
                return Result.Failure(window.Error);
        }

        if (ClinicContextRule.Conflicts(request.ClinicId, _clinicContext.ClinicId))
            return Result.Failure(ClinicContextRule.Mismatch("Appointments"));

        var clinicAccess = await AppointmentClinicWriteScope.EnsureEntityAndTargetWriteAccessAsync(
            _clinicScopeResolver,
            tenantId,
            appointment.ClinicId,
            request.ClinicId ?? appointment.ClinicId,
            ct);
        if (!clinicAccess.IsSuccess)
            return clinicAccess;

        var clinicId = request.ClinicId ?? appointment.ClinicId;
        if (ClinicContextRule.Conflicts(clinicId, _clinicContext.ClinicId))
            return Result.Failure(
                ClinicContextRule.Mismatch("Appointments", "Randevu sadece aktif clinic bağlamında güncellenebilir."));

        var clinic = await _clinics.FirstOrDefaultAsync(new ClinicByIdSpec(tenantId, clinicId), ct);
        if (clinic is null)
            return Result.Failure("Clinics.NotFound", "Klinik bulunamadı veya kiracıya ait değil.");
        if (!clinic.IsActive)
            return Result.Failure("Clinics.Inactive", "Seçilen klinik pasif.");

        var pet = await _pets.FirstOrDefaultAsync(new PetByIdSpec(tenantId, request.PetId), ct);
        if (pet is null)
            return Result.Failure("Pets.NotFound", "Hayvan kaydı bulunamadı veya kiracıya ait değil.");

        var durationMinutes = request.DurationMinutes ?? appointment.DurationMinutes;
        var endUtc = scheduledUtc.AddMinutes(durationMinutes);

        // Planı (saat, süre, hekim, klinik) değişmeyen randevunun önceki gerekçeli aşması taşınır; yeni aşma yeni gerekçe ister.
        var scheduleUnchanged = scheduledUtc == appointment.ScheduledAtUtc
                                && durationMinutes == appointment.DurationMinutes
                                && request.VeterinarianUserId == appointment.VeterinarianUserId
                                && clinicId == appointment.ClinicId;
        var scheduleOverride = scheduleUnchanged
            ? _overridePolicy.Resolve(request.OverrideReason, appointment.OverriddenRules, appointment.OverrideReason)
            : _overridePolicy.Resolve(request.OverrideReason);
        if (!scheduleOverride.IsSuccess)
            return Result.Failure(scheduleOverride.Error);

        if (request.Status == AppointmentStatus.Scheduled)
        {
            var appointmentSettingsRow = await _clinicAppointmentSettings.FirstOrDefaultAsync(
                new ClinicAppointmentSettingsByClinicSpec(tenantId, clinicId), ct);
            var slotIntervalMinutes = appointmentSettingsRow?.SlotIntervalMinutes
                ?? ClinicAppointmentSettingsDefaults.Build().SlotIntervalMinutes;
            var slotAlignment = AppointmentSlotIntervalValidation.Validate(scheduledUtc, slotIntervalMinutes);
            if (!slotAlignment.IsSuccess)
                return Result.Failure(slotAlignment.Error);

            var allowClinicOverlap = appointmentSettingsRow?.AllowOverlappingAppointments
                ?? ClinicAppointmentSettingsDefaults.Build().AllowOverlappingAppointments;

            // Faz 4B-7: conflict kontrolleri working-hours kontrolünden önce çalışmalı.
            // Aksi halde working-hours, asıl conflict hatasını gölgeleyebilir (ör. ClinicClosed → ClinicTimeConflict).
            var reasonResult = await _assignment.ResolveReasonAsync(
                tenantId, clinicId, request.ReasonId, appointment.ReasonId, ct);
            if (!reasonResult.IsSuccess)
                return Result.Failure(reasonResult.Error);

            await _assignment.LockScheduleAsync(tenantId, ct);
            var conflicts = await AppointmentSlotRules.EnsureNoConflictAsync(
                _appointmentsRead,
                _assignment,
                allowClinicOverlap,
                tenantId,
                clinicId,
                request.PetId,
                request.VeterinarianUserId,
                appointment.VeterinarianUserId,
                request.Resources,
                appointment.Resources,
                scheduledUtc,
                endUtc,
                appointment.Id,
                ct,
                scheduleOverride.Value);
            if (!conflicts.IsSuccess)
                return conflicts;

            var hoursRows = await _clinicWorkingHoursRead.ListAsync(
                new ClinicWorkingHoursByClinicSpec(tenantId, clinicId), ct);
            var workingHours = AppointmentWorkingHoursValidation.Validate(
                scheduledUtc, durationMinutes, hoursRows, appointmentSettingsRow, scheduleOverride.Value);
            if (!workingHours.IsSuccess)
                return Result.Failure(workingHours.Error);

            var overrideApplied = _overridePolicy.ApplyTo(scheduleOverride.Value!, appointment, utcNow);
            if (!overrideApplied.IsSuccess)
                return overrideApplied;
        }

        var previous = await _snapshotFactory.CreateAsync(appointment, ct);
        var sequenceBefore = appointment.MutationSequence;
        var previousVeterinarianUserId = appointment.VeterinarianUserId;

        var domain = appointment.ApplyWriteUpdate(
            request.Status,
            clinicId,
            request.PetId,
            scheduledUtc,
            durationMinutes,
            request.AppointmentType,
            request.Notes,
            request.ReasonId,
            request.VeterinarianUserId,
            request.Resources);
        if (!domain.IsSuccess)
            return Result.Failure(domain.Error);

        if (appointment.MutationSequence != sequenceBefore)
        {
            await _assignment.NotifyIfAssignedAsync(appointment, previousVeterinarianUserId, ct);

            var referencesChanged = previous.ClinicId != clinicId || previous.PetId != request.PetId;
            var current = referencesChanged
                ? await _snapshotFactory.CreateAsync(appointment, ct)
                : _snapshotFactory.CreateScalarsFromPrevious(appointment, previous);

            await _eventOutbox.EnqueueAsync(
                AppointmentIntegrationEventTypes.Updated,
                new AppointmentUpdatedIntegrationEvent(
                    Guid.NewGuid(),
                    utcNow,
                    appointment.MutationSequence,
                    previous,
                    current),
                ct);
        }

        try
        {
            await _appointmentsWrite.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(
                "Appointments.ConcurrencyConflict",
                "Randevu eşzamanlı olarak güncellendi; işlem tekrarlanmalı.");
        }

        if (request.Status == AppointmentStatus.Scheduled)
            await _overridePolicy.AuditAsync(scheduleOverride.Value!, appointment, utcNow, ct);
        return Result.Success();
    }

    private static DateTime NormalizeToUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
    }
}