using System.Net.Mail;
using Backend.Veteriner.Application.Payments.IntegrationEvents;
using Backend.Veteriner.Domain.AppointmentRequests;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Charges;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Examinations;
using Backend.Veteriner.Domain.OwnerPortal;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Vaccinations;
using Microsoft.EntityFrameworkCore;

namespace Backend.Veteriner.Infrastructure.Persistence.Seeding;

/// <summary>
/// Portal vitrini: tanıtımda hasta sahibi portalının her ekranı dolu görünsün diye örnek müşteri Ayşe Yılmaz (Karamel köpek,
/// Pamuk kedi) bir portal hesabına bağlanır. Karamel'in geçmişi, lab/görüntüleme paylaşımları ana dosyadadır; burada Pamuk'un
/// karnesi (biri gecikmiş), iptal edilmiş randevu, açık bakiye ve portal talepleri (biri onaylı, biri bekleyen) eklenir.
/// <para>
/// Hesap parolasızdır: sahip e-posta koduyla ya da "Parolamı unuttum" ile kendisi parola koyarak girer. Portal sözleşmeleri
/// (ADR-029 kabul kaydı) tohumla yazılmaz, ilk girişte hesabın sahibi kabul eder: hesap gerçek bir kişinin e-postasıdır ve
/// kalıcıdır, kabul kaydı kişinin kendi eylemi olmalıdır. Kliniğin aydınlatma onayı bağdadır; bağ her çalıştırmada yeniden
/// kurulduğundan aynı hesabın önceki onay zamanı yeni bağa taşınır (onay yoksa ilk girişte sorulur).
/// </para>
/// </summary>
public sealed partial class DemoClinicSeeder
{
    /// <summary>Vitrin müşterisini tanıyan hasta (sahibi vitrin müşterisidir).</summary>
    private const string ShowcaseDogName = "Karamel";

    private const string ShowcaseCatName = "Pamuk";

    /// <summary>Vitrine bağlanacak hesap; aydınlatma onayı yalnız aynı hesabın önceki bağından taşınır.</summary>
    private sealed record PortalShowcaseLink(string Email, DateTime? DisclosureAcknowledgedAtUtc);

    /// <summary>
    /// Komut satırındaki e-postayı doğrular. Gerçek bir hesap örnek veriye yalnız tanıtım kiracısında bağlanır: kiracı iç hesap
    /// (<see cref="Tenant.IsInternal"/>) işaretli değilse komut hiçbir şey yazmadan durur (yeni tanıtım kiracısında önce
    /// <c>set-internal-tenant</c> ya da portal seçeneksiz <c>seed-demo-clinic</c>). Pasif ya da silinmiş hesaba bağlanmaz.
    /// </summary>
    private async Task<string?> ResolvePortalEmailAsync(Tenant tenant, string? portalEmail, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(portalEmail))
            return null;

        var email = OwnerAccount.NormalizeEmail(portalEmail);
        if (email is null || email.Length > OwnerAccount.MaxEmailLength
            || !MailAddress.TryCreate(email, out var parsed) || !string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("--portal-email geçerli bir e-posta adresi değil.");
        if (!tenant.IsInternal)
            throw new InvalidOperationException(
                "Portal vitrini yalnız iç hesap (tanıtım) olarak işaretli kiracıya bağlanır; önce set-internal-tenant çalıştırın. Hiçbir şey yazılmadı.");
        if (await _db.OwnerAccounts.AnyAsync(a => a.Email == email && a.Status != OwnerAccountStatus.Active, ct))
            throw new InvalidOperationException("Bu e-postanın portal hesabı pasif; vitrine bağlanmadı. Hiçbir şey yazılmadı.");
        return email;
    }

    /// <summary>
    /// Bağlanacak hesap: komut satırındaki e-posta, yoksa önceki çalıştırmanın vitrin bağının hesabı (komut seçeneksiz tekrar
    /// çalışınca da portal açık kalır). Temizlik bağı sildiğinden temizlikten önce okunur.
    /// </summary>
    private async Task<PortalShowcaseLink?> PortalShowcaseLinkAsync(Guid tenantId, string? email, CancellationToken ct)
    {
        var tag = ExampleClinicDataGenerator.TagPrefix;
        var showcaseClientIds = _db.Pets
            .Where(p => p.TenantId == tenantId && p.Name == ShowcaseDogName
                && _db.Clients.Any(c => c.Id == p.ClientId && c.Address != null && c.Address.StartsWith(tag)))
            .Select(p => p.ClientId);
        var previous = await _db.OwnerAccountClientLinks
            .Where(l => l.TenantId == tenantId && l.Status == OwnerAccountClientLinkStatus.Active && showcaseClientIds.Contains(l.ClientId))
            .Join(_db.OwnerAccounts.Where(a => a.Status == OwnerAccountStatus.Active && a.Email != null),
                l => l.OwnerAccountId, a => a.Id, (l, a) => new { a.Email, l.DisclosureAcknowledgedAtUtc })
            .FirstOrDefaultAsync(ct);

        if (email is null)
            return previous is null ? null : new PortalShowcaseLink(previous.Email!, previous.DisclosureAcknowledgedAtUtc);
        return new PortalShowcaseLink(email, previous?.Email == email ? previous.DisclosureAcknowledgedAtUtc : null);
    }

    /// <summary>
    /// Vitrin müşterisinin Karamel dışındaki portal içeriği: Pamuk'un aşı karnesi (geçmiş, yaklaşan, bir gecikmiş), geçmiş ve
    /// iptal edilmiş randevusu, ödemesi ve Karamel'in son tetkiklerinden kalan açık bakiye (kısmi ödeme).
    /// </summary>
    private async Task<string> WritePortalShowcaseAsync(Ctx ctx, CancellationToken ct)
    {
        var karamel = ctx.Pet(ShowcaseDogName);
        var pamuk = ctx.Pet(ShowcaseCatName);
        var owner = ctx.OwnerOf(karamel.Id)!;

        // Yıllık aşı ziyareti (randevulu, kesinleşmiş muayene) ve iç-dış parazit uygulaması.
        var vaccinationAt = ctx.LocalToUtc(ctx.Today.AddDays(-300), new TimeOnly(14, 30));
        var visit = new Appointment(ctx.TenantId, ctx.Clinic.Id, pamuk.Id, vaccinationAt, 30, AppointmentType.Vaccination,
            AppointmentStatus.Completed, Tag("Yıllık aşı."));
        await AddAppointmentAsync(ctx, visit, ct);
        var exam = new Examination(ctx.TenantId, ctx.Clinic.Id, pamuk.Id, visit.Id, vaccinationAt, "Yıllık kontrol ve aşılar",
            "Genel durum iyi; ağız, göz ve kulaklar normal.", "Sağlıklı yetişkin kedi; aşıya uygun.", Tag("Portal vitrini."), ctx.NowUtc,
            anamnesis: "Şikâyet yok; ev kedisi, dışarı çıkmıyor.", plan: "Kedi karma ve kuduz aşısı; 3 ayda bir iç parazit.",
            weightKg: 4.1m, temperatureC: 38.4m, heartRateBpm: 168, respiratoryRatePerMin: 28, vitalsMeasuredAtUtc: vaccinationAt);
        var finalized = exam.Finalize(ctx.UserId, vaccinationAt.AddMinutes(20));
        if (!finalized.IsSuccess)
            throw new InvalidOperationException($"Pamuk muayenesi kesinleştirilemedi: {finalized.Error.Code}");
        _db.Examinations.Add(exam);

        var parasiteAt = ctx.LocalToUtc(ctx.Today.AddDays(-99), new TimeOnly(16, 0));
        await AddAppointmentAsync(ctx, new Appointment(ctx.TenantId, ctx.Clinic.Id, pamuk.Id, parasiteAt, 15, AppointmentType.Vaccination,
            AppointmentStatus.Completed, Tag("İç parazit uygulaması.")), ct);
        await AddAppointmentAsync(ctx, new Appointment(ctx.TenantId, ctx.Clinic.Id, pamuk.Id,
            ctx.LocalToUtc(ctx.Today.AddDays(-45), new TimeOnly(11, 0)), 45, AppointmentType.Grooming, AppointmentStatus.Cancelled,
            Tag("Tüy bakımı; sahibi aradı, iptal etti.")), ct);
        await _db.SaveChangesAsync(ct);

        var codes = new[] { "MIXED_CAT", "RABIES", "INTERNAL_PARASITE" };
        var definitions = await _db.VaccineDefinitions.Where(d => d.TenantId == null && codes.Contains(d.Code)).ToListAsync(ct);
        // Örnek veri üreteci Pamuk'a rastgele bir planlı rapel vermiş olabilir; aynı aşı ikinci kez "yaklaşan" görünmesin.
        var alreadyScheduled = await _db.Vaccinations
            .Where(v => v.PetId == pamuk.Id && v.Status == VaccinationStatus.Scheduled)
            .Select(v => v.VaccineDefinitionId)
            .ToListAsync(ct);
        var vaccinations = 0;
        void Add(string code, VaccinationStatus status, Guid? examinationId, DateTime? appliedAtUtc, DateTime? dueAtUtc, string note)
        {
            var definition = definitions.FirstOrDefault(d => d.Code == code);
            if (definition is null || (status == VaccinationStatus.Scheduled && alreadyScheduled.Contains(definition.Id)))
                return;
            _db.Vaccinations.Add(new Vaccination(ctx.TenantId, pamuk.Id, ctx.Clinic.Id, examinationId, definition.Id, definition.Name, status,
                appliedAtUtc, dueAtUtc, Tag(note), ctx.NowUtc));
            vaccinations++;
        }

        Add("MIXED_CAT", VaccinationStatus.Applied, exam.Id, vaccinationAt.AddMinutes(15), null, "Parti: FVR-2601-11 · sol omuz SC");
        Add("RABIES", VaccinationStatus.Applied, exam.Id, vaccinationAt.AddMinutes(16), null, "Parti: KDZ-2601-22 · sağ omuz SC");
        Add("INTERNAL_PARASITE", VaccinationStatus.Applied, null, parasiteAt, null, "Tablet, kiloya göre tam doz");
        Add("MIXED_CAT", VaccinationStatus.Scheduled, null, null, ctx.LocalToUtc(ctx.Today.AddDays(65), new TimeOnly(14, 0)), "Yıllık rapel.");
        Add("RABIES", VaccinationStatus.Scheduled, null, null, ctx.LocalToUtc(ctx.Today.AddDays(65), new TimeOnly(14, 0)), "Yıllık rapel.");
        // Gecikmiş: 90 günlük iç parazit uygulamasının vadesi geçti (portal ana sayfası ve hayvan kartı uyarısı).
        Add("INTERNAL_PARASITE", VaccinationStatus.Scheduled, null, null, ctx.LocalToUtc(ctx.Today.AddDays(-9), new TimeOnly(10, 0)), "Sahibine hatırlatıldı.");

        // Ödemeler: aşı ziyareti nakit; Karamel'in son tetkikleri (hemogram, röntgen, ultrason) kısmen ödendi → açık bakiye.
        var paid = AddPaidCharge(ctx, owner, pamuk.Id, exam.Id, "Yıllık aşı ve muayene", 1250m, 1250m, PaymentMethod.Cash, vaccinationAt.AddMinutes(30));
        var testsAt = ctx.NowUtc.AddDays(-1).AddHours(1);
        var partial = AddPaidCharge(ctx, owner, karamel.Id, ctx.LatestExamId(karamel.Id), "Hemogram, röntgen ve ultrason", 2850m, 1000m,
            PaymentMethod.Card, testsAt);
        await _paymentEvents.EnqueueAsync(PaymentIntegrationEventTypes.Created, new PaymentCreatedIntegrationEvent(Guid.NewGuid(), ctx.NowUtc,
            PaymentProjectionSnapshotFactory.Create(paid, owner.FullName, ctx.Clinic.Name, pamuk.Name)), ct);
        await _paymentEvents.EnqueueAsync(PaymentIntegrationEventTypes.Created, new PaymentCreatedIntegrationEvent(Guid.NewGuid(), ctx.NowUtc,
            PaymentProjectionSnapshotFactory.Create(partial, owner.FullName, ctx.Clinic.Name, karamel.Name)), ct);

        await _db.SaveChangesAsync(ct);
        return $"Portal vitrini ({owner.FullName}): Pamuk {vaccinations} aşı kaydı (1 gecikmiş), 3 randevu (1 iptal), 2 ödeme; tetkiklerden 1.850 TL açık kaldı.";
    }

    /// <summary>Ücret + ona tahsis edilen ödeme (<paramref name="paidAmount"/> ücretten azsa kalan açık bakiyedir).</summary>
    private Payment AddPaidCharge(Ctx ctx, Client owner, Guid petId, Guid? examinationId, string description, decimal amount,
        decimal paidAmount, PaymentMethod method, DateTime atUtc)
    {
        var charge = Charge.Create(ctx.TenantId, ctx.Clinic.Id, owner.Id, petId, null, examinationId, Tag(description), 1m, amount, ctx.UserId, atUtc, null);
        if (!charge.IsSuccess)
            throw new InvalidOperationException($"Ücret yazılamadı ({description}): {charge.Error.Code}");
        _db.Charges.Add(charge.Value!);

        var paidAt = atUtc.AddMinutes(10);
        var payment = new Payment(ctx.TenantId, ctx.Clinic.Id, owner.Id, petId, null, examinationId, paidAmount, Charge.DefaultCurrency, method,
            paidAt, Tag("Portal vitrini ödemesi."));
        var allocated = payment.AllocateFully([(charge.Value!, paidAmount)], ctx.UserId, paidAt);
        if (!allocated.IsSuccess)
            throw new InvalidOperationException($"Ödeme tahsis edilemedi ({description}): {allocated.Error.Code}");
        _db.Payments.Add(payment);
        _db.PaymentAllocations.AddRange(allocated.Value!);
        return payment;
    }

    /// <summary>
    /// Portal hesabı (yoksa parolasız açılır; aynı e-postayla ikinci hesap açılmaz) vitrin müşterisine aktif bağla bağlanır ve
    /// portaldan gelmiş iki talep yazılır: Karamel'in kontrol randevusu (onaylandı) ve Pamuk'un aşısı (bekliyor).
    /// </summary>
    private async Task<string> EnsurePortalAsync(Ctx ctx, PortalShowcaseLink? showcase, CancellationToken ct)
    {
        if (showcase is null)
            return "Portal: vitrin hesabı yok (--portal-email <adres> ile bağlanır).";

        var karamel = ctx.Pet(ShowcaseDogName);
        var pamuk = ctx.Pet(ShowcaseCatName);
        var owner = ctx.OwnerOf(karamel.Id)!;

        var account = await _db.OwnerAccounts.FirstOrDefaultAsync(a => a.Email == showcase.Email, ct);
        var created = account is null;
        if (account is null)
        {
            account = OwnerAccount.Create(showcase.Email, owner.FullName, ctx.NowUtc);
            _db.OwnerAccounts.Add(account);
        }

        var link = OwnerAccountClientLink.Create(account.Id, ctx.TenantId, ctx.Clinic.Id, owner.Id, ctx.UserId, ctx.NowUtc);
        if (showcase.DisclosureAcknowledgedAtUtc is { } acknowledgedAt)
            link.AcknowledgeDisclosure(acknowledgedAt);
        _db.OwnerAccountClientLinks.Add(link);

        var reasons = await EnsureAppointmentReasonsAsync(ctx, ct);
        var requests = 0;
        var control = await _db.Appointments.FirstOrDefaultAsync(a => a.PetId == karamel.Id && a.Status == AppointmentStatus.Scheduled
            && a.Notes == Tag(KaramelControlNote), ct);
        if (control is not null)
        {
            var approved = AppointmentRequest.CreateFromPortal(ctx.TenantId, ctx.Clinic.Id, account.Id, owner.Id, karamel.Id, null,
                reasons.FirstOrDefault(r => r.Name == "Kontrol muayenesi"), control.ScheduledAtUtc, owner.FullName, showcase.Email, owner.Phone,
                "Kilo takibi için kontrol randevusu rica ederim.", ctx.NowUtc.AddDays(-2));
            if (!approved.IsSuccess)
                throw new InvalidOperationException($"Portal talebi yazılamadı: {approved.Error.Code}");
            var decided = approved.Value!.Approve(control.Id, owner.Id, karamel.Id, control.ScheduledAtUtc, null, ctx.UserId, ctx.NowUtc.AddDays(-1));
            if (!decided.IsSuccess)
                throw new InvalidOperationException($"Portal talebi onaylanamadı: {decided.Error.Code}");
            _db.AppointmentRequests.Add(approved.Value!);
            requests++;
        }

        var requestDay = ctx.Today.AddDays(12);
        if (requestDay.DayOfWeek == DayOfWeek.Sunday)
            requestDay = requestDay.AddDays(1);
        var pending = AppointmentRequest.CreateFromPortal(ctx.TenantId, ctx.Clinic.Id, account.Id, owner.Id, pamuk.Id, null,
            reasons.FirstOrDefault(r => r.Name == "Aşı"), ctx.LocalToUtc(requestDay, new TimeOnly(15, 0)), owner.FullName, showcase.Email, owner.Phone,
            "İç parazit uygulaması gecikti; aynı gün kontrol de olabilir mi?", ctx.NowUtc.AddHours(-3));
        if (!pending.IsSuccess)
            throw new InvalidOperationException($"Portal talebi yazılamadı: {pending.Error.Code}");
        _db.AppointmentRequests.Add(pending.Value!);
        requests++;

        await _db.SaveChangesAsync(ct);
        return $"Portal: {showcase.Email} {(created ? "hesabı açıldı (parolasız)" : "mevcut hesap")}; {owner.FullName} ({karamel.Name}, {pamuk.Name}) "
            + $"bağlandı, {requests} portal talebi. Giriş e-posta koduyla ya da \"Parolamı unuttum\" ile; sözleşmeler ilk girişte kabul edilir.";
    }

    /// <summary>Online randevu nedenleri: klinikte hiç yoksa kurulur (portal talep formu ve listesi neden adını gösterir), varsa korunur.</summary>
    private async Task<IReadOnlyList<AppointmentReason>> EnsureAppointmentReasonsAsync(Ctx ctx, CancellationToken ct)
    {
        var reasons = await _db.AppointmentReasons.Where(r => r.ClinicId == ctx.Clinic.Id && r.IsActive).OrderBy(r => r.SortOrder).ToListAsync(ct);
        if (reasons.Count > 0)
            return reasons;

        reasons =
        [
            AppointmentReason.Create(ctx.TenantId, ctx.Clinic.Id, "Genel muayene", 30, true, 1, [], ctx.NowUtc),
            AppointmentReason.Create(ctx.TenantId, ctx.Clinic.Id, "Aşı", 20, true, 2, [], ctx.NowUtc),
            AppointmentReason.Create(ctx.TenantId, ctx.Clinic.Id, "Kontrol muayenesi", 20, true, 3, [], ctx.NowUtc),
        ];
        _db.AppointmentReasons.AddRange(reasons);
        return reasons;
    }
}
