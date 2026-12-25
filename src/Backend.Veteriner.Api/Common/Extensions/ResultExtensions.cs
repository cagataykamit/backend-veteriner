using Backend.Veteriner.Domain.Shared;
using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Veteriner.Api.Common.Extensions;

public static class ResultExtensions
{
    public static IActionResult ToActionResult(this Result result, ControllerBase controller)
    {
        if (result.IsSuccess)
        {
            return controller.NoContent();
        }

        return MapFailure(controller, result.Error);
    }

    public static IActionResult ToActionResult<T>(this Result<T> result, ControllerBase controller)
    {
        if (result.IsSuccess)
        {
            return controller.Ok(result.Value);
        }

        return MapFailure(controller, result.Error);
    }

    private static IActionResult MapFailure(ControllerBase controller, Error error)
    {
        var (statusCode, type) = MapStatusCode(error.Code);
        var traceId = Activity.Current?.Id ?? controller.HttpContext.TraceIdentifier;
        var correlationId = ResolveCorrelationId(controller.HttpContext, traceId);

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = ResolveProblemTitle(error.Code, statusCode),
            Detail = string.IsNullOrWhiteSpace(error.Message)
                ? "İşlem tamamlanamadı."
                : error.Message,
            Type = type,
            Instance = controller.HttpContext.Request.Path
        };

        if (!string.IsNullOrWhiteSpace(error.Code))
        {
            problem.Extensions["code"] = error.Code;
        }
        if (error.Extensions is not null)
        {
            foreach (var (key, value) in error.Extensions)
                problem.Extensions.TryAdd(key, value);
        }
        problem.Extensions["traceId"] = traceId;
        problem.Extensions["correlationId"] = correlationId;
        problem.AddTimestamp(controller.HttpContext);

        return controller.StatusCode(statusCode, problem);
    }

    private static string ResolveCorrelationId(HttpContext httpContext, string fallback)
    {
        return
            (httpContext.Items.TryGetValue("X-Correlation-ID", out var v) ? v?.ToString() : null)
            ?? (httpContext.Items.TryGetValue("CorrelationId", out var legacy) ? legacy?.ToString() : null)
            ?? (httpContext.Request.Headers.TryGetValue("X-Correlation-ID", out var cid) ? cid.ToString() : null)
            ?? fallback;
    }

    private static (int StatusCode, string Type) MapStatusCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return (StatusCodes.Status400BadRequest, "https://httpstatuses.io/400");
        }

        var normalized = code.ToLowerInvariant();

        // Deneme kiracısı kısıtları (TRIAL_LIMITS_API_CONTRACT.md): istek geçerli, deneme sınırı nedeniyle işlenmez.
        if (normalized.StartsWith("trial.", StringComparison.Ordinal))
        {
            return (StatusCodes.Status422UnprocessableEntity, "https://httpstatuses.io/422");
        }

        // İçe aktarma partisi durum/tekrar çakışmaları (IMPORT_API_CONTRACT.md §8); "validationstale" aşağıdaki
        // "validation" dalına düşmesin diye önce değerlendirilir.
        if (normalized is "imports.invalidstate" or "imports.requestidconflict" or "imports.toomanyopendrafts"
            or "imports.anotherjobrunning" or "imports.validationstale" or "imports.haserrorrows"
            or "imports.reminderimpactchanged" or "imports.rollbackblocked" or "imports.commitblocked"
            or "imports.rollbackwindowclosed")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Dosya katmanı (IMAGING_API_CONTRACT.md §2/§5).
        switch (normalized)
        {
            case "files.toolarge":
                return (StatusCodes.Status413PayloadTooLarge, "https://httpstatuses.io/413");
            case "files.unsupportedtype":
                return (StatusCodes.Status415UnsupportedMediaType, "https://httpstatuses.io/415");
            case "files.limitreached":
                return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
            case "files.malwaredetected":
                return (StatusCodes.Status422UnprocessableEntity, "https://httpstatuses.io/422");
            case "files.storageunavailable":
            case "files.scanunavailable":
                return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
            case "files.accessurlinvalid":
                return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        // e-belge (E_DOCUMENTS_API_CONTRACT.md): durum / bağ çakışmaları 409, sağlayıcı yapılandırması veya erişimi 503, reddi 502.
        if (normalized is "edocuments.notconnected" or "edocuments.invalidstate" or "edocuments.chargealreadydocumented"
            or "edocuments.chargevoided" or "edocuments.importedcharge" or "edocuments.requestidconflict"
            or "edocuments.concurrencyconflict" or "edocuments.providermismatch"
            or "edocuments.cancelwindowexpired" or "edocuments.cancelunsupported" or "edocuments.pdfnotready"
            or "charges.edocumentattached")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "edocuments.providernotconfigured" or "edocuments.providerunavailable")
        {
            return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
        }

        if (normalized is "edocuments.providerrejected")
        {
            return (StatusCodes.Status502BadGateway, "https://httpstatuses.io/502");
        }

        // WhatsApp (WHATSAPP_API_CONTRACT.md §2): bağlantı durumu 409, Meta erişilemez 503. Meta reddi 422: kullanıcının düzelteceği
        // Türkçe neden taşır (şablon, alıcı, ödeme); panel 5xx metnini göstermez.
        if (normalized is "whatsapp.notconnected" or "whatsapp.invalidstate" or "whatsapp.concurrencyconflict")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "whatsapp.providerunavailable")
        {
            return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
        }

        if (normalized is "whatsapp.providerrejected")
        {
            return (StatusCodes.Status422UnprocessableEntity, "https://httpstatuses.io/422");
        }

        // Mesajlaşma (MESSAGING_API_CONTRACT.md §6): kapalı klinik ve durum çakışmaları 409, gönderim sınırı 429.
        if (normalized is "messaging.disabled" or "messaging.clientnotonportal" or "messaging.conversationclosed"
            or "messaging.newmessagearrived" or "messaging.anotherconversationopen" or "messaging.petalreadylinked"
            or "messaging.requestidconflict" or "messaging.concurrencyconflict")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "messaging.toomanymessages")
        {
            return (StatusCodes.Status429TooManyRequests, "https://httpstatuses.io/429");
        }

        // AI (AI_HISTORY_SUMMARY_API_CONTRACT.md §5): kliniğe kapalı 403, hız/kota 429, yapılandırma/bütçe/erişim 503,
        // sağlayıcı reddi veya geçersiz çıktı 502, modelin yanıtlamaması 422. "ai.clinicnotfound" genel 404 dalına düşer.
        switch (normalized)
        {
            case "ai.clinicnotenabled":
                return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
            case "ai.ratelimited":
            case "ai.clinicquotaexceeded":
                return (StatusCodes.Status429TooManyRequests, "https://httpstatuses.io/429");
            case "ai.notconfigured":
            case "ai.systembudgetexhausted":
            case "ai.providerunavailable":
                return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
            case "ai.providerrejected":
            case "ai.invalidoutput":
                return (StatusCodes.Status502BadGateway, "https://httpstatuses.io/502");
            case "ai.refused":
                return (StatusCodes.Status422UnprocessableEntity, "https://httpstatuses.io/422");
            // AI taslağı (AI_DRAFTS_API_CONTRACT.md §5): karar verilmiş 409, süresi dolmuş 410, uygulayıcısız özellik 422.
            // "aidrafts.notfound" 404, "aidrafts.forbidden" 403, "aidrafts.validation" 400 genel dallara düşer.
            case "aidrafts.notpending":
                return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
            case "aidrafts.expired":
                return (StatusCodes.Status410Gone, "https://httpstatuses.io/410");
            case "aidrafts.featurenotsupported":
                return (StatusCodes.Status422UnprocessableEntity, "https://httpstatuses.io/422");
        }

        // Deneme kaydı ve herkese açık uçların kötüye kullanım önlemleri (TRIAL_SIGNUP_ABUSE_API_CONTRACT.md §5).
        if (normalized is "signupemail.resendtoosoon" or "signupemail.dailylimitreached")
        {
            return (StatusCodes.Status429TooManyRequests, "https://httpstatuses.io/429");
        }

        if (normalized is "humanverification.unavailable")
        {
            return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
        }

        // Saklama süresi sonunda temizlenen satır verisi (ADR-019 K9).
        if (normalized is "imports.payloadpurged")
        {
            return (StatusCodes.Status410Gone, "https://httpstatuses.io/410");
        }

        // İstemcinin gösterdiği hukuki belge sürümü güncel değil (ADR-029): yenileyip tekrar kabul etmeli.
        if (normalized is "legalacceptances.versionoutdated")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Hasta sahibi portalı (ADR-031): müşteri/davet/bağ durumu işlemle çakışıyor. KVKK Ret kaydı sahibin hatırlatmayı
        // açmasını engeller (APPT-014).
        if (normalized is "clients.reminderskvkkdeclined"
            or "ownerportal.clientoptedout" or "ownerportal.clientemailmissing" or "ownerportal.clientnotinvitable"
            or "ownerportal.alreadylinked" or "ownerportal.invitenotpending" or "ownerportal.linkalreadyclosed"
            or "portal.invites.passwordalreadyset")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Online randevu talebi (ADR-042): talep artık beklemede değil, e-posta + klinik için bekleyen talep sınırı dolu ya da
        // seçilen saat artık müsait değil (durum çakışması).
        if (normalized is "appointmentrequests.notpending" or "appointmentrequests.pendinglimitreached"
            or "appointmentrequests.slotunavailable")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Klinik web sitesi (ADR-045): adres alınmış ya da değiştirme hakkı bitmiş, yayın zorunlu listesi eksik, görsel kullanımda ya da klinik pasif (durum çakışması).
        if (normalized is "clinicsites.slugtaken" or "clinicsites.addresschangelimitreached"
            or "clinicsites.publishrequirementsnotmet" or "clinicsites.imageinuse" or "clinicsites.clinicinactive")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Örnek klinik (ADR-002): kiracıda zaten veri var, abonelik deneme sürecinde değil ya da temizlenecek örnek veri yok (durum çakışması).
        // Kiracı kapatma ve kalıcı silme (TENANT_CLOSURE_AND_DELETION_API_CONTRACT.md): durum ve koşul çakışmaları 409.
        if (normalized is "tenants.protected" or "tenants.alreadyclosed" or "tenants.notclosed" or "tenants.deletionblocked"
            or "tenants.deletionrequestnotpending" or "tenants.deletionrequestnotapproved" or "tenants.deletionrequestclosed"
            or "tenants.deletionsecondapproverrequired" or "tenants.deletionapprovaltooearly")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "tenants.exampleclinicalreadyloaded" or "tenants.exampleclinictrialrequired" or "tenants.exampleclinicnotloaded")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized.Contains("duplicate"))
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // ProductStocks.ConcurrencyConflict / StockMovements.ConcurrencyConflict; SupplierBills.RequestIdConflict vb.
        if (normalized.Contains("concurrencyconflict") || normalized.Contains("requestidconflict"))
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Appointments.ClinicTimeConflict / Appointments.PetTimeConflict ve legacy
        // Appointments.ClinicSlotDuplicate / Appointments.PetSlotDuplicate (Duplicate dalı zaten yakalar)
        // — overlap/conflict niteliğindeki tüm hatalar 409 Conflict döner; OpenAPI ile uyumlu.
        if (normalized.Contains("timeconflict") || normalized.Contains("slotduplicate"))
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // İptali geri alma (APPOINTMENT_CANCEL_UNDO_API_CONTRACT.md): süre doldu ya da boşalan saat teklif edildi (durum çakışması).
        if (normalized is "appointments.cancellationundoexpired" or "appointments.cancellationundoblocked")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Görüşme notu: ikinci "Arandı" (CLIENT_CONTACT_NOTES_API_CONTRACT.md, follow-up-done).
        if (normalized is "clientcontactnotes.followupalreadydone")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Ödeme tahsisi: açık tutar aşımı, tahsisli kaydın kilitli alanları/iptali ve zaten iptal edilmiş kayıt (durum çakışması).
        if (normalized.Contains("exceedsoutstanding") || normalized.Contains("updateblockedbyallocation")
            || normalized.Contains("voidblockedbyallocation") || normalized.Contains("correctionbelowallocated")
            || normalized.Contains("alreadyvoided") || normalized.Contains("requestidvoided")
            || normalized.Contains("alreadyreversed") || normalized.Contains("alreadycancelled")
            || normalized.Contains("linkedtoadministration") || normalized is "treatments.linkedrecordsactive"
            || normalized.Contains("alreadyconverted") || normalized.Contains("alreadywaived")
            || normalized is "cashmovements.linkedtoexpense"
            || normalized is "examinations.feealreadydecided" or "labtestdefinitions.systemlocked"
            or "administrations.stockshortageconfirmationrequired"
            or "stockcounts.draftexists" or "stockcounts.notdraft" or "stockcounts.linestale")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Müşteri kredisi (FIN-005): kalan yetmiyor, kredi kapalı, iade edilecek tutar yok, kredisi kullanılmış ödeme iptal edilemez.
        if (normalized is "clientcredits.insufficientbalance" or "clientcredits.creditclosed" or "clientcredits.nothingtorefund"
            or "payments.voidblockedbycredit")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Portal veri talebi, gelen kutusu, klinik portal ayarı ve WhatsApp bağlantısı (PORTAL-007/009/010): durum çakışması.
        // Push cihaz kaydı (MOBILE-003): hesabın push tercihi kapalı.
        // Hatırlatma bağlantısı (TIER-019): klinik bağlantıdan iptali kapattı.
        if (normalized is "portal.push.disabled" or "appointmentlinks.canceldisabled")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "portal.datarequests.toomanyopen" or "portalinbox.invalidstatustransition"
            or "ownerportal.clinicportaldisabled" or "clients.remindersoptedout" or "clients.whatsappphoneinvalid"
            or "reminders.whatsappautosent"
            // Sonuç paylaşımı (PORTAL-012): sonuç kesinleşmemiş ya da iptal edilmiş.
            or "ownerresultshares.notfinal")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Sağlayıcıdan doğrulanması gereken checkout oturumu panel finalize ile elle tamamlanamaz (BILL-002).
        if (normalized is "billing.manualfinalizenotallowed")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Açık oturumun ödemesi sağlayıcıda alınmış, aktivasyon bekleniyor: yeni ödeme başlatılmaz (durum çakışması).
        // Hedef paket aktif klinik ve kullanıcı sayısına sığmıyor (ADR-035 2026-11-08, seçenek A): önce kullanım azaltılmalı.
        if (normalized is "subscriptions.checkoutalreadypaid" or "subscriptions.planlimitsexceeded")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Çift ödemenin otomatik iadesi sürüyor (BILL-005): elle "iade edildi" işaretlenemez (durum çakışması).
        if (normalized is "billing.duplicatepaymentrefundinprogress")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Kasa sayımı (TIER-008): istemcinin gösterdiği beklenen nakit artık güncel değil; yeniden okuyup onaylamalı.
        if (normalized is "cashcounts.expectedchanged")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Kasa (TIER-008): pasif kasaya yeni hareket girilmez; Ana kasa pasife alınamaz. Tedarikçi (M5): pasif tedarikçiye hareket, ödemesi
        // olan alışın iptali. Tanımın durumu ile çakışma.
        if (normalized is "cashregisters.inactive" or "cashregisters.mainregisterlocked"
            or "suppliers.inactive" or "supplierbills.voidblockedbypayments")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Tüm veri dışa aktarma (DATA_EXPORT_API_CONTRACT.md §5): açık iş var, talep sınırı dolu ya da paket hazır değil;
        // süresi dolan paket 410.
        if (normalized is "dataexports.anotherjobrunning" or "dataexports.limitreached" or "dataexports.notready")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "dataexports.expired")
        {
            return (StatusCodes.Status410Gone, "https://httpstatuses.io/410");
        }

        // Cihaz entegrasyonu (ADR-059): köprü sınırı/iptal, sonuç zaten bağlanmış ya da bağlanamaz, numara verilemez (durum çakışması).
        if (normalized is "devicebridges.limitreached" or "devicebridges.revoked" or "deviceresults.notunmatched"
            or "deviceresults.notparsed" or "deviceresults.empty" or "devicematchcodes.notrequested" or "devicematchcodes.exhausted")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized is "deviceresults.toolarge")
        {
            return (StatusCodes.Status413PayloadTooLarge, "https://httpstatuses.io/413");
        }

        if (normalized is "deviceresults.nopreview" or "deviceresults.contentmissing")
        {
            return (StatusCodes.Status404NotFound, "https://httpstatuses.io/404");
        }

        // API anahtarı (TIER-009): etkin anahtar sınırı dolu ya da anahtar zaten iptal edilmiş.
        if (normalized is "apikeys.limitreached" or "apikeys.alreadyrevoked")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Kart belgeleri (CARD_DOCUMENTS_API_CONTRACT.md): kart başına sınır dolu ya da belgenin dosyası zaten yüklü.
        if (normalized is "carddocuments.limitreached" or "carddocuments.filealreadyattached")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Özel geliştirme talebi (TIER-010): açık talep sınırı dolu ya da durum akışı dışı geçiş; açık geçiş desteği talebi var (TIER-021).
        if (normalized is "customdevelopment.toomanyopen" or "customdevelopment.invalidstatustransition"
            or "customdevelopment.migrationalreadyopen")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Bekleme listesi teklifi (TIER-018): alıcıya ulaşılamıyor, saat boşalmamış ya da doldu, açık teklif var, randevuya çok az
        // kaldı ya da kayıt saate uymuyor (durum çakışması).
        if (normalized is "waitlistoffers.recipientunreachable" or "waitlistoffers.slotnotreleased" or "waitlistoffers.slottaken"
            or "waitlistoffers.offeralreadyopen" or "waitlistoffers.toolate" or "waitlistoffers.entrynotmatching")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Pasif oda/bölüm yeni yatışa atanamaz (HOSP-002): tanımın durumu ile çakışma.
        if (normalized is "hospitalizations.roominactive")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Vefat etmiş hayvan için yeni randevu/geliş/muayene (ADR-020 S5): kaydın durumu ile çakışma.
        if (normalized is "pets.deceased")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Yatış uygulama çizelgesi (süreç denetimi bulgu 38): kaydın durumu ile çakışma.
        if (normalized is "hospitalizations.medicationdosealreadyrecorded" or "hospitalizations.medicationdosevoided"
            or "hospitalizations.medicationorderstopped" or "hospitalizations.notactive")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Yumuşak silme (ADR-054, CLIENT_PET_DELETION_API_CONTRACT.md): silinen kayda iş, açık işli kaydı silme ve geri yükleme
        // çakışmaları kaydın durumu ile çakışmadır.
        if (normalized is "clients.deleted" or "pets.deleted" or "clients.deleteblocked" or "pets.deleteblocked"
            or "pets.clientdeleted" or "clients.restoreconflict" or "clients.anonymizeblocked" or "clients.anonymized"
            or "pets.anonymized")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        // Satış ortağı komisyonu (ADR-037): ödenmiş/iptal satır yeniden "ödendi" işaretlenemez (durum çakışması).
        if (normalized is "discountredemptions.commissionnotaccrued")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized.Contains("sameplan") || normalized.Contains("notopen") || normalized.Contains("finalized"))
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized.Contains("notfound"))
        {
            return (StatusCodes.Status404NotFound, "https://httpstatuses.io/404");
        }

        if (normalized.Contains("forbidden"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("tenantinactive"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        // Özellik kiracının paketinde yok (PLAN_FEATURES_API_CONTRACT.md); kullanıcı sınırıyla aynı statü.
        if (normalized is "subscriptions.featurenotinplan")
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("userlimitexceeded"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("notassignable"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("subscriptionreadonly") || normalized.Contains("subscriptioncancelled"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("tenantreadonly") || normalized.Contains("tenantcancelled"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("webhooksignatureinvalid") || normalized.Contains("webhooksignaturemissing"))
        {
            return (StatusCodes.Status401Unauthorized, "https://httpstatuses.io/401");
        }

        // Ücretli abonelik henüz açılmadı (BillingOptions.PaymentsEnabled kapalı): istek geçerli, dönemin durumu izin vermiyor.
        if (normalized is "billing.paymentsdisabled")
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized.Contains("stripewebhooknotconfigured")
            || normalized.Contains("iyzicowebhooknotconfigured")
            || normalized.Contains("iyzicoconfigurationincomplete")
            || normalized.Contains("providerconfigurationincomplete")
            || normalized.Contains("iyzicoplanpricenotconfigured"))
        {
            return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
        }

        if (normalized.Contains("stripeapierror") || normalized.Contains("iyzicoapierror"))
        {
            return (StatusCodes.Status502BadGateway, "https://httpstatuses.io/502");
        }

        if (normalized.Contains("stripesecretmissing")
            || normalized.Contains("stripecheckouturlsmissing")
            || normalized.Contains("stripepricenotconfigured")
            || normalized.Contains("stripeconfigurationincomplete"))
        {
            return (StatusCodes.Status503ServiceUnavailable, "https://httpstatuses.io/503");
        }

        if (normalized.Contains("invalidcheckoutprovider"))
        {
            return (StatusCodes.Status400BadRequest, "https://httpstatuses.io/400");
        }

        if (normalized.Contains("iyzicobuyeremailmissing") || normalized.Contains("iyzicobuyeremailinvalid"))
        {
            return (StatusCodes.Status400BadRequest, "https://httpstatuses.io/400");
        }

        if (normalized.Contains("providermismatch"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("webhookpayloadinvalid") || normalized.Contains("webhookpayloadunsupported"))
        {
            return (StatusCodes.Status400BadRequest, "https://httpstatuses.io/400");
        }

        if (normalized.Contains("webhookreceiptpersistfailed"))
        {
            return (StatusCodes.Status500InternalServerError, "https://httpstatuses.io/500");
        }

        if (normalized.Contains("unauthorized") || normalized.Contains("unauthenticated"))
        {
            return (StatusCodes.Status401Unauthorized, "https://httpstatuses.io/401");
        }

        if (normalized.Contains("validation"))
        {
            return (StatusCodes.Status400BadRequest, "https://httpstatuses.io/400");
        }

        if (normalized.Contains("accessdenied") || normalized.Contains("auth.tenantnotmember"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("tenantmembers.cannotremoveself"))
        {
            return (StatusCodes.Status403Forbidden, "https://httpstatuses.io/403");
        }

        if (normalized.Contains("tenantmembers.cannotremovelastadmin")
            || normalized.Contains("tenantmembers.cannotremovesolemember"))
        {
            return (StatusCodes.Status409Conflict, "https://httpstatuses.io/409");
        }

        if (normalized.Contains("tenantmembers.notfound"))
        {
            return (StatusCodes.Status404NotFound, "https://httpstatuses.io/404");
        }

        if (normalized.Contains("tenantmembers.removefailed"))
        {
            return (StatusCodes.Status500InternalServerError, "https://httpstatuses.io/500");
        }

        return (StatusCodes.Status400BadRequest, "https://httpstatuses.io/400");
    }

    /// <summary>
    /// ModelState/FluentValidation ile aynı dil ve anlam hizası; kod öncelikli (validation vs HTTP durumu).
    /// </summary>
    private static string ResolveProblemTitle(string? code, int statusCode)
    {
        var normalized = code?.ToLowerInvariant() ?? "";

        if (normalized.Contains("validation"))
            return "Doğrulama hatası";

        return statusCode switch
        {
            StatusCodes.Status401Unauthorized => "Yetkisiz erişim",
            StatusCodes.Status403Forbidden => "Erişim reddedildi",
            StatusCodes.Status404NotFound => "Bulunamadı",
            StatusCodes.Status409Conflict => "Çakışma",
            StatusCodes.Status429TooManyRequests => "Çok fazla istek",
            StatusCodes.Status502BadGateway => "Upstream servis hatası",
            StatusCodes.Status503ServiceUnavailable => "Servis kullanılamıyor",
            StatusCodes.Status500InternalServerError => "Sunucu hatası",
            StatusCodes.Status400BadRequest when normalized.Contains("unauthorized")
                || normalized.Contains("unauthenticated") => "Yetkisiz erişim",
            _ => "İş kuralı ihlali"
        };
    }
}

