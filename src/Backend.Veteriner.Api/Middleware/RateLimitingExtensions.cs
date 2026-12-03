using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Backend.Veteriner.Api.Common.Extensions;
using Backend.Veteriner.Application.Common.Constants;
using Backend.Veteriner.Application.Common.Options;
using Backend.Veteriner.Application.ExternalApi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.Veteriner.Api.Middleware;

public static partial class RateLimitingExtensions
{
    public const string DiscountCodeValidatePolicy = "discount-code-validate";
    public const string DemoRequestPolicy = "demo-request";
    public const string SignupEmailCodePolicy = "signup-email-code";
    public const string SignupEmailVerifyPolicy = "signup-email-verify";
    public const string PublicSitePolicy = "public-site";
    public const string PublicSiteImagePolicy = "public-site-image";
    public const string ExternalApiPolicy = "external-api";
    public const string PortalBulkInvitePolicy = "portal-bulk-invite";

    /// <summary>429 yanıtının kullanıcıya dönen metni; durum kodu sayfası da bunu kullanır.</summary>
    public const string ExceededDetail = "İstek sınırı aşıldı. Lütfen biraz sonra tekrar deneyin.";

    /// <summary>Dış API'de anahtar başına dakikalık istek sınırı (TIER-009); yapılandırmada 1–600 arası, varsayılan 60.</summary>
    public const string ExternalApiPermitLimitKey = "ExternalApi:PermitLimitPerMinute";
    public const int ExternalApiDefaultPermitLimit = 60;

    public static IServiceCollection AddAppRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = async (context, token) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();

                context.HttpContext.Response.ContentType = "application/problem+json";

                var traceId = context.HttpContext.TraceIdentifier;
                var correlationId =
                    (context.HttpContext.Items.TryGetValue(Correlation.HeaderName, out var v) ? v?.ToString() : null)
                    ?? (context.HttpContext.Request.Headers.TryGetValue(Correlation.HeaderName, out var cid) ? cid.ToString() : null)
                    ?? traceId;

                var retryAfterHeader = context.HttpContext.Response.Headers.RetryAfter.ToString();
                int? retryAfterSeconds = null;
                if (int.TryParse(retryAfterHeader, out var sec))
                    retryAfterSeconds = sec;

                var problem = new ProblemDetails
                {
                    Type = "https://httpstatuses.io/429",
                    Title = "Too Many Requests",
                    Status = StatusCodes.Status429TooManyRequests,
                    Detail = ExceededDetail,
                    Instance = context.HttpContext.Request.Path
                };
                problem.Extensions["code"] = "RateLimit.Exceeded";
                problem.Extensions["traceId"] = traceId;
                problem.Extensions["correlationId"] = correlationId;
                problem.Extensions["retryAfterSeconds"] = retryAfterSeconds;
                problem.AddTimestamp(context.HttpContext);

                await context.HttpContext.Response.WriteAsJsonAsync(problem, cancellationToken: token);
            };

            // -- Global limiter (iste�e ba�l�; geni� tutuldu)
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            {
                // Herkese açık site görseli kendi politikasıyla sınırlı; görselli sayfa genel tavanı boşuna tüketmesin.
                if (IsPublicSiteImageRequest(ctx.Request.Path))
                    return RateLimitPartition.GetNoLimiter(PublicSiteImagePolicy);

                // Giriş yapmış istek kullanıcıya, girişsiz istek IP'ye göre bölünür (aynı klinik IP'sindeki personel birbirini kilitlemez).
                // Sınırlar istek anında yapılandırmadan okunur (dış API politikasıyla aynı desen).
                var limits = RateLimitingOptions.FromConfiguration(ctx.RequestServices.GetRequiredService<IConfiguration>());
                var userKey = GetUserKey(ctx);
                var (key, permitLimit) = userKey is null
                    ? ($"ip:{GetClientIp(ctx)}", limits.GetEffectiveGlobalPermitLimit())
                    : (userKey, limits.GetEffectiveUserPermitLimit());
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- BILLING CALLBACK: anonim; her istek saglayiciya bir sorgu tetikler (IP bazli)
            options.AddPolicy("billing-callback", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- WHATSAPP WEBHOOK: anonim, imzayla doğrulanır; Meta durumları toplu gönderir (adresteki anahtar bazlı, ADR-057)
            options.AddPolicy("whatsapp-webhook", httpContext =>
            {
                var key = httpContext.Request.Path.Value ?? GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 600,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- LOGIN: brute-force korumas� (IP bazl�)
            options.AddPolicy("login", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- REFRESH: IP + sub + UA
            options.AddPolicy("refresh", httpContext =>
            {
                var ip = GetClientIp(httpContext);
                var sub = httpContext.User.FindFirst("sub")?.Value
                          ?? httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                          ?? "anon";
                var ua = httpContext.Request.Headers.UserAgent.ToString() ?? "ua";

                var key = $"{ip}:{sub}:{ua}";

                return RateLimitPartition.GetTokenBucketLimiter(
                    key,
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = 30, // ~30/dk
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        ReplenishmentPeriod = TimeSpan.FromSeconds(2),
                        TokensPerPeriod = 1, // 1 token / 2 sn
                        AutoReplenishment = true
                    });
            });

            // -- PASSWORD RESET: request
            options.AddPolicy("password-reset-request", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 3,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- PASSWORD RESET: confirm
            options.AddPolicy("password-reset-confirm", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- CHANGE PASSWORD: authenticated self-service (IP + sub)
            options.AddPolicy("change-password", httpContext =>
            {
                var ip = GetClientIp(httpContext);
                var sub = httpContext.User.FindFirst("sub")?.Value
                          ?? httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                          ?? "anon";
                var key = $"{ip}:{sub}";

                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- EMAIL VERIFICATION: request
            options.AddPolicy("email-verify-request", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 3,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- EMAIL VERIFICATION: confirm
            options.AddPolicy("email-verify-confirm", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- PORTAL (ADR-031): anonim kimlik uçları (kod iste/doğrula, parola girişi, sıfırlama, davet). Hesap bazlı koruma
            //    alan kuralındadır (kilit + kod bekleme süresi); burada IP bazlı tavan.
            options.AddPolicy("portal-auth", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- PORTAL REFRESH: IP bazlı (~30/dk)
            options.AddPolicy("portal-refresh", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetTokenBucketLimiter(
                    key,
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = 30,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        ReplenishmentPeriod = TimeSpan.FromSeconds(2),
                        TokensPerPeriod = 1,
                        AutoReplenishment = true
                    });
            });

            // -- PORTAL: oturumlu uçlar. Hız sınırı kimlik doğrulamadan önce çalıştığı (pipeline sırası) ve portal şeması
            //    yalnız yetkilendirmede doğrulandığı için anahtar IP'dir.
            options.AddPolicy("portal", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- CONTACT: spam korumas�
            options.AddPolicy("contact", httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- DENEME KAYDI E-POSTA KODU (TRIAL-001): insan doğrulaması ve adres/IP başına bekleme ve günlük sınır alan
            //    kuralındadır (SignupEmailVerification); burada kısa pencereli IP tavanı.
            options.AddPolicy(SignupEmailCodePolicy, httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(10),
                        SegmentsPerWindow = 10,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- DENEME KAYDI E-POSTA KODU DOĞRULAMA: kod başına 5 deneme alan kuralında; burada tahmin denemesine karşı IP tavanı.
            options.AddPolicy(SignupEmailVerifyPolicy, httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- İNDİRİM KODU DOĞRULAMA (ADR-037): anonim; kod numaralandırmasına karşı IP bazlı tavan.
            options.AddPolicy(DiscountCodeValidatePolicy, httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 10,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- HERKESE AÇIK SİTE (ADR-045 K14): anonim okuma; görselli sayfa bir istekte bitmediği için kimlik uçlarından geniş.
            options.AddPolicy(PublicSitePolicy, httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- HERKESE AÇIK SİTE GÖRSELİ (ADR-045): tek sayfa onlarca görsel ister ve klinikler NAT arkasındadır; JSON ucundan yüksek.
            options.AddPolicy(PublicSiteImagePolicy, httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 600,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- DIŞ API (TIER-009): anahtar başına sınır; anahtar ön eki başlıktan okunur (gizli kısım bölüm
            //    anahtarına girmez). Biçimsiz ya da eksik anahtar IP bölümüne düşer. Genel IP tavanı ayrıca geçerlidir.
            options.AddPolicy(ExternalApiPolicy, httpContext =>
            {
                var presented = httpContext.Request.Headers[ExternalApiAuth.HeaderName].ToString();
                var key = ApiKeySecret.TryGetPrefix(presented, out var prefix) ? $"key:{prefix}" : $"ip:{GetClientIp(httpContext)}";
                var configured = httpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<int?>(ExternalApiPermitLimitKey);
                var permitLimit = configured is >= 1 and <= 600 ? configured.Value : ExternalApiDefaultPermitLimit;
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 6,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- DEMO TALEBİ (TRIAL-005): anonim form; spam'e karşı IP başına 10 dakikada 3.
            options.AddPolicy(DemoRequestPolicy, httpContext =>
            {
                var key = GetClientIp(httpContext);
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 3,
                        Window = TimeSpan.FromMinutes(10),
                        SegmentsPerWindow = 10,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });

            // -- TOPLU PORTAL DAVETİ: kullanıcı başına 10 dakikada 5 istek (her istek en çok 200 davet; e-postalar outbox partileriyle gider).
            options.AddPolicy(PortalBulkInvitePolicy, httpContext =>
            {
                var key = GetUserKey(httpContext) ?? $"ip:{GetClientIp(httpContext)}";
                return RateLimitPartition.GetSlidingWindowLimiter(
                    key,
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(10),
                        SegmentsPerWindow = 10,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });
        });

        return services;
    }

    public static IApplicationBuilder UseAppRateLimiting(
        this IApplicationBuilder app,
        IConfiguration configuration)
    {
        if (!RateLimitingOptions.FromConfiguration(configuration).Enabled)
            return app;

        return app.UseRateLimiter();
    }

    private static bool IsPublicSiteImageRequest(PathString path)
        => PublicSiteImagePath().IsMatch(path.Value ?? string.Empty);

    [GeneratedRegex("^/api/v[^/]+/public/sites/[^/]+/images/[^/]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublicSiteImagePath();

    /// <summary>Doğrulanmış oturumun kullanıcı bölümü (<c>user:{sub}</c>); oturum yoksa <c>null</c>. Kimlik doğrulama sınırlayıcıdan önce çalışır.</summary>
    private static string? GetUserKey(HttpContext ctx)
    {
        if (ctx.User.Identity?.IsAuthenticated != true)
            return null;

        var sub = ctx.User.FindFirst("sub")?.Value ?? ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : $"user:{sub}";
    }

    private static string GetClientIp(HttpContext ctx)
        => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
