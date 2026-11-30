using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Backend.IntegrationTests.Infrastructure;
using Backend.Veteriner.Application.Auth;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.Common.Time;
using Backend.Veteriner.Application.Common.Models;
using Backend.Veteriner.Application.Clinics.Veterinarians;
using Backend.Veteriner.Application.Examinations.Contracts.Dtos;
using Backend.Veteriner.Application.Visits.Contracts.Dtos;
using Backend.Veteriner.Domain.Appointments;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Clinics;
using Backend.Veteriner.Domain.Hospitalizations;
using Backend.Veteriner.Domain.Payments;
using Backend.Veteriner.Domain.Pets;
using Backend.Veteriner.Domain.Users;
using Backend.Veteriner.Domain.Auth;
using Backend.Veteriner.Domain.Tenants;
using Backend.Veteriner.Domain.Visits;
using Backend.Veteriner.Infrastructure.Persistence;
using Backend.Veteriner.Infrastructure.Persistence.Seeding;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Backend.IntegrationTests.Visits;

/// <summary>
/// Visit uçtan uca: HTTP + gerçek SQL Server (LocalDB, izole test veritabanı). Filtreli benzersiz indeksler,
/// tekrar tıklama/eşzamanlı istek, geçişler, düzeltme + audit, muayene bağlantısı ve Bugün sorgusu.
/// Her test kendi kliniğini ve kullanıcısını kurar; Bugün sayıları diğer testlerden etkilenmez.
/// </summary>
[Collection("pilot-smoke-api")]
public sealed class VisitsIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Reason = "Yanlis hasta secildi";

    private static readonly string[] OperatorPermissions =
    [
        PermissionCatalog.Visits.Read,
        PermissionCatalog.Visits.Create,
        PermissionCatalog.Visits.Update,
        PermissionCatalog.Examinations.Create,
        PermissionCatalog.Examinations.Read,
    ];

    private static readonly string[] CorrectorPermissions = [.. OperatorPermissions, PermissionCatalog.Visits.Correct];

    private readonly CustomWebApplicationFactory _factory;

    public VisitsIntegrationTests(CustomWebApplicationFactory factory) => _factory = factory;

    // ---- Tekrar tıklama / benzersizlik ----

    [Fact]
    public async Task Walkin_Create_Twice_Should_Return_201_Then_200_With_Same_Visit_And_Create_No_Appointment()
    {
        var ctx = await SeedAsync();
        var first = await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId });
        var second = await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId });

        first.Response.StatusCode.Should().Be(HttpStatusCode.Created);
        first.Result!.Created.Should().BeTrue();
        first.Result.Visit.AppointmentId.Should().BeNull();
        first.Result.Visit.CareStatus.Should().Be(VisitCareStatus.Waiting);
        first.Response.Headers.Location.Should().NotBeNull();

        second.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Result!.Created.Should().BeFalse();
        second.Result.Visit.Id.Should().Be(first.Result.Visit.Id);

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Visits.CountAsync(v => v.PetId == ctx.PetId)).Should().Be(1);
        (await db.Appointments.CountAsync(a => a.PetId == ctx.PetId)).Should().Be(0, "randevusuz geliş sahte randevu üretmez");
    }

    [Fact]
    public async Task Concurrent_Walkin_Creates_Should_Produce_Exactly_One_Visit()
    {
        var ctx = await SeedAsync();

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        var failures = new List<string>();
        foreach (var r in results.Where(r => !r.Response.IsSuccessStatusCode))
            failures.Add($"{(int)r.Response.StatusCode} {await r.Response.Content.ReadAsStringAsync()}");
        failures.Should().BeEmpty();
        results.Count(r => r.Response.StatusCode == HttpStatusCode.Created).Should().Be(1);
        results.Select(r => r.Result!.Visit.Id).Distinct().Should().HaveCount(1);

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Visits.CountAsync(v => v.PetId == ctx.PetId)).Should().Be(1);
    }

    [Fact]
    public async Task Appointment_Visit_Should_Derive_From_Appointment_Keep_It_Scheduled_And_Be_Idempotent()
    {
        var ctx = await SeedAsync();
        var appointmentId = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30));

        var first = await ctx.PostVisitAsync(new { appointmentId });
        var second = await ctx.PostVisitAsync(new { appointmentId });

        first.Response.StatusCode.Should().Be(HttpStatusCode.Created);
        first.Result!.Visit.AppointmentId.Should().Be(appointmentId);
        first.Result.Visit.PetId.Should().Be(ctx.PetId);
        first.Result.Visit.ClinicId.Should().Be(ctx.ClinicId);
        second.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Result!.Visit.Id.Should().Be(first.Result.Visit.Id);

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appointmentId))
            .Status.Should().Be(AppointmentStatus.Scheduled, "geliş randevuyu değiştirmez");
    }

    [Fact]
    public async Task Appointment_Create_Should_Fail_For_Cancelled_And_For_Completed_Without_Visit()
    {
        var ctx = await SeedAsync();
        var cancelled = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30));
        var completed = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(40));
        await ctx.UpdateAppointmentAsync(cancelled, a => a.Cancel());
        await ctx.UpdateAppointmentAsync(completed, a => a.Complete());

        var cancelledResponse = await ctx.PostVisitRawAsync(new { appointmentId = cancelled });
        var completedResponse = await ctx.PostVisitRawAsync(new { appointmentId = completed });

        cancelledResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(cancelledResponse)).Should().Be("Visits.AppointmentCancelled");
        completedResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(completedResponse)).Should().Be("Visits.AppointmentNotScheduled");
    }

    [Fact]
    public async Task Database_Should_Reject_Second_Active_Visit_Per_Pet_And_Second_Visit_Per_Appointment()
    {
        var ctx = await SeedAsync();
        var appointmentId = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30));

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Visits.Add(ctx.NewVisit(appointmentId: appointmentId));
        await db.SaveChangesAsync();

        // Aynı hayvan için ikinci aktif geliş (randevusuz) → hayvan başına tek aktif kuralı.
        db.Visits.Add(ctx.NewVisit());
        var activePerPet = () => db.SaveChangesAsync();
        await activePerPet.Should().ThrowAsync<DbUpdateException>();
        db.ChangeTracker.Clear();

        // Aynı randevu için ikinci geliş: önce ilk geliş tamamlanır (aktif kuralı serbest), randevu kuralı hâlâ engeller.
        var first = await db.Visits.SingleAsync(v => v.AppointmentId == appointmentId);
        first.Start(DateTime.UtcNow);
        first.Complete(DateTime.UtcNow);
        await db.SaveChangesAsync();

        db.Visits.Add(ctx.NewVisit(appointmentId: appointmentId));
        var perAppointment = () => db.SaveChangesAsync();
        await perAppointment.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Database_Should_Allow_New_Visit_After_Completed_Or_Voided_Visit()
    {
        var ctx = await SeedAsync();
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var completed = ctx.NewVisit();
        completed.Start(DateTime.UtcNow);
        completed.Complete(DateTime.UtcNow);
        var voided = ctx.NewVisit();
        voided.MarkAsMistaken(Reason, DateTime.UtcNow);
        // Voided kayıt ilk eklenir ki aktif kuralı yalnızca tamamlanmış/voided olmayan satırlara bakar.
        db.Visits.AddRange(completed, voided);
        await db.SaveChangesAsync();

        db.Visits.Add(ctx.NewVisit());
        var act = () => db.SaveChangesAsync();
        await act.Should().NotThrowAsync();
    }

    // ---- Geçişler ----

    [Fact]
    public async Task Start_And_Complete_Should_Advance_One_Step_And_Be_Idempotent()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var completeEarly = await ctx.PostRawAsync($"/api/v1/visits/{visitId}/complete");
        completeEarly.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(completeEarly)).Should().Be("Visits.InvalidStatusTransition");

        var started = await ctx.ReadVisitAsync(await ctx.PostRawAsync($"/api/v1/visits/{visitId}/start"));
        var startedAgain = await ctx.ReadVisitAsync(await ctx.PostRawAsync($"/api/v1/visits/{visitId}/start"));
        started.CareStatus.Should().Be(VisitCareStatus.InProgress);
        startedAgain.StartedAtUtc.Should().Be(started.StartedAtUtc, "tekrar istek yan etki üretmez");

        var completed = await ctx.ReadVisitAsync(await ctx.PostRawAsync($"/api/v1/visits/{visitId}/complete"));
        var completedAgain = await ctx.ReadVisitAsync(await ctx.PostRawAsync($"/api/v1/visits/{visitId}/complete"));
        completed.CareStatus.Should().Be(VisitCareStatus.Completed);
        completedAgain.CompletedAtUtc.Should().Be(completed.CompletedAtUtc);

        var startAfterComplete = await ctx.PostRawAsync($"/api/v1/visits/{visitId}/start");
        startAfterComplete.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Tamamlanmış geliş sonrası aynı hayvan için yeni geliş açılabilir.
        var next = await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId });
        next.Response.StatusCode.Should().Be(HttpStatusCode.Created);
        next.Result!.Visit.Id.Should().NotBe(visitId);
    }

    [Fact]
    public async Task Concurrent_Start_Requests_Should_All_Succeed_With_InProgress()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var responses = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => ctx.PostRawAsync($"/api/v1/visits/{visitId}/start"))));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Visits.AsNoTracking().SingleAsync(v => v.Id == visitId)).CareStatus.Should().Be(VisitCareStatus.InProgress);
    }

    // ---- Düzeltme + audit + izin ----

    [Fact]
    public async Task Correction_Should_Require_Correct_Permission()
    {
        var ctx = await SeedAsync(CorrectorOrNot: false);
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var response = await ctx.PostRawAsync(
            $"/api/v1/visits/{visitId}/corrections", new { reason = Reason, markAsMistaken = true });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Correction_MarkAsMistaken_Should_Void_Visit_Write_Audit_And_Allow_New_Visit()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var response = await ctx.PostRawAsync(
            $"/api/v1/visits/{visitId}/corrections", new { reason = Reason, markAsMistaken = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await ctx.ReadVisitAsync(response);
        dto.IsVoided.Should().BeTrue();
        dto.VoidReason.Should().Be(Reason);

        var again = await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId });
        again.Response.StatusCode.Should().Be(HttpStatusCode.Created);
        again.Result!.Visit.Id.Should().NotBe(visitId);

        var transitionVoided = await ctx.PostRawAsync($"/api/v1/visits/{visitId}/start");
        transitionVoided.StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var log = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "Visit.Correct" && a.TargetId == $"VisitId={visitId}" && a.Success)
            .SingleAsync();
        log.ActorUserId.Should().Be(ctx.UserId);
        log.RequestPayload.Should().Contain(Reason);
    }

    [Fact]
    public async Task Correction_With_Missing_Reason_Should_Fail_And_Failed_Attempt_Is_Audited()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var response = await ctx.PostRawAsync(
            $"/api/v1/visits/{visitId}/corrections", new { reason = "x", targetCareStatus = "InProgress" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.Validation");

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.AuditLogs.AsNoTracking()
            .AnyAsync(a => a.Action == "Visit.Correct" && a.TargetId == $"VisitId={visitId}" && !a.Success))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Correction_Reopen_Should_Return_409_When_Pet_Has_Another_Active_Visit()
    {
        var ctx = await SeedAsync();
        var first = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        await ctx.PostRawAsync($"/api/v1/visits/{first}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{first}/complete");
        await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId });

        var response = await ctx.PostRawAsync(
            $"/api/v1/visits/{first}/corrections", new { reason = Reason, targetCareStatus = "Waiting" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.DuplicateActiveVisit");
    }

    [Fact]
    public async Task Correction_Should_Revert_Completed_To_InProgress_When_No_Other_Active_Visit()
    {
        var ctx = await SeedAsync();
        var id = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        await ctx.PostRawAsync($"/api/v1/visits/{id}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{id}/complete");

        var dto = await ctx.ReadVisitAsync(await ctx.PostRawAsync(
            $"/api/v1/visits/{id}/corrections", new { reason = Reason, targetCareStatus = "InProgress" }));

        dto.CareStatus.Should().Be(VisitCareStatus.InProgress);
        dto.CompletedAtUtc.Should().BeNull();
    }

    // ---- Yanlış gelişi geri alma ----

    private async Task<Guid> VoidAsync(VisitTestContext ctx, Guid visitId)
    {
        (await ctx.PostRawAsync($"/api/v1/visits/{visitId}/corrections", new { reason = Reason, markAsMistaken = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        return visitId;
    }

    [Fact]
    public async Task Restore_Should_Require_Correct_Permission()
    {
        var ctx = await SeedAsync(CorrectorOrNot: false);
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var response = await ctx.PostRawAsync($"/api/v1/visits/{visitId}/restore", new { reason = Reason });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Restore_Should_Bring_Back_Voided_Visit_Keep_Care_Status_And_Write_Audit()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        await ctx.PostRawAsync($"/api/v1/visits/{visitId}/start");
        await VoidAsync(ctx, visitId);
        (await ctx.GetTodayAsync()).Items.Should().BeEmpty();

        var dto = await ctx.ReadVisitAsync(await ctx.PostRawAsync(
            $"/api/v1/visits/{visitId}/restore", new { reason = "Yanlis isaretlenmisti" }));

        dto.IsVoided.Should().BeFalse();
        dto.VoidReason.Should().BeNull();
        dto.CareStatus.Should().Be(VisitCareStatus.InProgress);
        var today = await ctx.GetTodayAsync();
        today.Items.Should().ContainSingle(i => i.VisitId == visitId && !i.IsVoided);
        (await ctx.GetTodayAsync(voided: true)).Items.Should().BeEmpty();

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var log = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "Visit.Restore" && a.TargetId == $"VisitId={visitId}" && a.Success)
            .SingleAsync();
        log.ActorUserId.Should().Be(ctx.UserId);
        log.RequestPayload.Should().Contain("Yanlis isaretlenmisti");
    }

    [Fact]
    public async Task Restore_Should_Require_Reason_Reject_Non_Voided_And_Audit_Failed_Attempt()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var notVoided = await ctx.PostRawAsync($"/api/v1/visits/{visitId}/restore", new { reason = Reason });
        notVoided.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(notVoided)).Should().Be("Visits.Validation");

        await VoidAsync(ctx, visitId);
        var noReason = await ctx.PostRawAsync($"/api/v1/visits/{visitId}/restore", new { reason = "x" });
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(noReason)).Should().Be("Visits.Validation");
        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{visitId}"))!.IsVoided.Should().BeTrue();

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.AuditLogs.AsNoTracking()
            .AnyAsync(a => a.Action == "Visit.Restore" && a.TargetId == $"VisitId={visitId}" && !a.Success))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Restore_Should_Return_409_When_Pet_Has_Another_Active_Visit()
    {
        var ctx = await SeedAsync();
        var voidedId = await VoidAsync(ctx,
            (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id);
        var replacement = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var response = await ctx.PostRawAsync($"/api/v1/visits/{voidedId}/restore", new { reason = Reason });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.DuplicateActiveVisit");
        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{voidedId}"))!.IsVoided.Should().BeTrue();
        (await ctx.GetTodayAsync()).Items.Should().ContainSingle(i => i.VisitId == replacement);
    }

    [Fact]
    public async Task Restore_Should_Return_409_When_Appointment_Has_Another_Visit()
    {
        var ctx = await SeedAsync();
        var appointmentId = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30));
        var first = (await ctx.PostVisitAsync(new { appointmentId })).Result!.Visit.Id;
        await ctx.PostRawAsync($"/api/v1/visits/{first}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{first}/complete");
        await VoidAsync(ctx, first);
        // Tamamlanmış kayıt hayvan kuralına girmez; yalnızca randevu kuralı çakışmalıdır.
        (await ctx.PostVisitAsync(new { appointmentId })).Response.StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await ctx.PostRawAsync($"/api/v1/visits/{first}/restore", new { reason = Reason });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.DuplicateAppointmentVisit");
    }

    [Fact]
    public async Task Database_Should_Reject_Restore_That_Breaks_Either_Unique_Rule()
    {
        var ctx = await SeedAsync();
        var appointmentId = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30));
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var voidedActive = ctx.NewVisit();
        voidedActive.MarkAsMistaken(Reason, DateTime.UtcNow);
        db.Visits.Add(voidedActive);
        await db.SaveChangesAsync();
        db.Visits.Add(ctx.NewVisit());
        await db.SaveChangesAsync();

        voidedActive.RestoreFromMistaken(Reason).IsSuccess.Should().BeTrue();
        var perPet = () => db.SaveChangesAsync();
        await perPet.Should().ThrowAsync<DbUpdateException>();
        db.ChangeTracker.Clear();

        // Randevu kuralı: tamamlanmış (hayvan kuralı dışı) iki kayıttan biri voided iken diğeri aynı randevuyla açıktır.
        var voidedCompleted = ctx.NewVisit(appointmentId);
        voidedCompleted.Start(DateTime.UtcNow);
        voidedCompleted.Complete(DateTime.UtcNow);
        voidedCompleted.MarkAsMistaken(Reason, DateTime.UtcNow);
        db.Visits.Add(voidedCompleted);
        await db.SaveChangesAsync();
        var sibling = ctx.NewVisit(appointmentId);
        sibling.Start(DateTime.UtcNow);
        sibling.Complete(DateTime.UtcNow);
        db.Visits.Add(sibling);
        await db.SaveChangesAsync();

        voidedCompleted.RestoreFromMistaken(Reason).IsSuccess.Should().BeTrue();
        var perAppointment = () => db.SaveChangesAsync();
        await perAppointment.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Restore_Should_Not_Expose_Other_Tenant_Visit_And_Should_Block_Unassigned_Clinic()
    {
        var ctx = await SeedAsync();
        Guid otherTenantVisitId;
        Guid unassignedClinicVisitId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var speciesId = await db.Species.Select(s => s.Id).FirstAsync();

            var otherTenant = new Tenant($"Tenant-{Guid.NewGuid():N}"[..20], DateTime.UtcNow);
            db.Tenants.Add(otherTenant);
            await db.SaveChangesAsync();
            var otherClinic = new Clinic(otherTenant.Id, $"Foreign-{Guid.NewGuid():N}"[..14], "Ankara");
            var otherClient = new Client(otherTenant.Id, $"Foreign-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110066");
            db.AddRange(otherClinic, otherClient);
            await db.SaveChangesAsync();
            var otherPet = new Pet(otherTenant.Id, otherClient.Id, $"FPet-{Guid.NewGuid():N}"[..12], speciesId);
            db.Pets.Add(otherPet);
            await db.SaveChangesAsync();
            var otherVisit = new Visit(otherTenant.Id, otherClinic.Id, otherPet.Id, null, null, ctx.UserId, DateTime.UtcNow);
            otherVisit.MarkAsMistaken(Reason, DateTime.UtcNow);

            var unassigned = await ctx.SeedForeignAssignedClinicAsync();
            var sameTenantVisit = new Visit(ctx.TenantId, unassigned, ctx.PetId, null, null, ctx.UserId, DateTime.UtcNow);
            sameTenantVisit.MarkAsMistaken(Reason, DateTime.UtcNow);
            db.Visits.AddRange(otherVisit, sameTenantVisit);
            await db.SaveChangesAsync();
            otherTenantVisitId = otherVisit.Id;
            unassignedClinicVisitId = sameTenantVisit.Id;
        }

        var crossTenant = await ctx.PostRawAsync($"/api/v1/visits/{otherTenantVisitId}/restore", new { reason = Reason });
        crossTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await IntegrationTestProblemDetails.ReadCodeAsync(crossTenant)).Should().Be("Visits.NotFound");

        var unassignedClinic = await ctx.PostRawAsync($"/api/v1/visits/{unassignedClinicVisitId}/restore", new { reason = Reason });
        unassignedClinic.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Concurrent_Restores_Should_Produce_Single_Active_Visit()
    {
        var ctx = await SeedAsync();
        var visitId = await VoidAsync(ctx,
            (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => ctx.PostRawAsync($"/api/v1/visits/{visitId}/restore", new { reason = Reason })));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Where(r => r.StatusCode != HttpStatusCode.OK)
            .Should().OnlyContain(r => r.StatusCode == HttpStatusCode.BadRequest || r.StatusCode == HttpStatusCode.Conflict);
        (await ctx.GetTodayAsync()).Items.Should().ContainSingle(i => i.VisitId == visitId);
    }

    // ---- Geliş hazırlığı (CHECKIN-001/002/003) ----

    private async Task<Guid> SeedTemplateAsync(Guid tenantId, string name, bool active = true)
    {
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var template = Backend.Veteriner.Domain.Catalog.ExaminationTemplate
            .CreateForTenant(tenantId, name, "Aşı", null, null, [], DateTime.UtcNow).Value!;
        if (!active)
            template.Deactivate(DateTime.UtcNow);
        db.ExaminationTemplates.Add(template);
        await db.SaveChangesAsync();
        return template.Id;
    }

    [Fact]
    public async Task Preparation_Should_Be_Stored_On_Create_Shown_On_Today_And_Updatable_Until_Completed()
    {
        var ctx = await SeedAsync();
        var templateId = await SeedTemplateAsync(ctx.TenantId, "Karma aşı paketi");

        var created = (await ctx.PostVisitAsync(new
        {
            clinicId = ctx.ClinicId,
            petId = ctx.PetId,
            arrivalReason = "  Aşı zamanı ",
            preparedExaminationTemplateId = templateId,
        })).Result!;
        created.Visit.ArrivalReason.Should().Be("Aşı zamanı");
        created.Visit.PreparedExaminationTemplateId.Should().Be(templateId);

        var row = (await ctx.GetTodayAsync()).Items.Single(i => i.VisitId == created.Visit.Id);
        row.ArrivalReason.Should().Be("Aşı zamanı");
        row.PreparedExaminationTemplateId.Should().Be(templateId);
        row.PreparedExaminationTemplateName.Should().Be("Karma aşı paketi");

        var url = $"/api/v1/visits/{created.Visit.Id}/preparation";
        var cleared = await ctx.Http.PutAsJsonAsync(url, new { arrivalReason = "Kontrol", preparedExaminationTemplateId = (Guid?)null });
        cleared.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await ctx.ReadVisitAsync(cleared);
        after.ArrivalReason.Should().Be("Kontrol");
        after.PreparedExaminationTemplateId.Should().BeNull();

        var inactive = await SeedTemplateAsync(ctx.TenantId, "Eski paket", active: false);
        var rejected = await ctx.Http.PutAsJsonAsync(url, new { arrivalReason = "Kontrol", preparedExaminationTemplateId = inactive });
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var otherTenantTemplate = await SeedTemplateAsync(Guid.NewGuid(), "Başka kiracı");
        (await ctx.Http.PutAsJsonAsync(url, new { preparedExaminationTemplateId = otherTenantTemplate }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        await ctx.PostRawAsync($"/api/v1/visits/{created.Visit.Id}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{created.Visit.Id}/complete");
        var closed = await ctx.Http.PutAsJsonAsync(url, new { arrivalReason = "Geç not" });
        closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ---- Acil işareti ----

    private static Task<HttpResponseMessage> PutUrgencyAsync(VisitTestContext ctx, Guid visitId, bool isUrgent)
        => ctx.Http.PutAsJsonAsync($"/api/v1/visits/{visitId}/urgency", new { isUrgent });

    [Fact]
    public async Task Create_Should_Default_To_Not_Urgent_And_Honor_IsUrgent_Only_For_New_Visit()
    {
        var ctx = await SeedAsync();

        var urgent = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId, isUrgent = true })).Result!;
        urgent.Created.Should().BeTrue();
        urgent.Visit.IsUrgent.Should().BeTrue();

        var repeat = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId, isUrgent = false })).Result!;
        repeat.Created.Should().BeFalse();
        repeat.Visit.IsUrgent.Should().BeTrue("idempotent tekrar mevcut kaydı değiştirmez");

        var otherPet = await ctx.SeedPetAsync();
        (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = otherPet })).Result!.Visit.IsUrgent
            .Should().BeFalse();
    }

    [Fact]
    public async Task Urgency_Should_Toggle_Persist_And_Be_Idempotent()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        (await ctx.ReadVisitAsync(await PutUrgencyAsync(ctx, visitId, true))).IsUrgent.Should().BeTrue();
        (await ctx.ReadVisitAsync(await PutUrgencyAsync(ctx, visitId, true))).IsUrgent.Should().BeTrue();
        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{visitId}"))!.IsUrgent.Should().BeTrue();

        (await ctx.ReadVisitAsync(await PutUrgencyAsync(ctx, visitId, false))).IsUrgent.Should().BeFalse();
        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{visitId}"))!.IsUrgent.Should().BeFalse();
    }

    [Fact]
    public async Task Urgency_Should_Require_Update_Permission()
    {
        var ctx = await SeedAsync(permissions: [PermissionCatalog.Visits.Read, PermissionCatalog.Visits.Create]);
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        (await PutUrgencyAsync(ctx, visitId, true)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Urgency_Should_Reject_Change_On_Completed_And_Return_404_For_Voided()
    {
        var ctx = await SeedAsync();
        var completedId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId, isUrgent = true })).Result!.Visit.Id;
        await ctx.PostRawAsync($"/api/v1/visits/{completedId}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{completedId}/complete");

        var change = await PutUrgencyAsync(ctx, completedId, false);
        change.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(change)).Should().Be("Visits.NotOpen");
        (await ctx.ReadVisitAsync(await PutUrgencyAsync(ctx, completedId, true))).IsUrgent.Should().BeTrue();

        var voidedId = await VoidAsync(ctx,
            (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id);
        (await PutUrgencyAsync(ctx, voidedId, true)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Urgency_Should_Respect_Clinic_Assignment_And_Tenant_Isolation()
    {
        var ctx = await SeedAsync();
        Guid otherTenantVisitId;
        Guid unassignedClinicVisitId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var speciesId = await db.Species.Select(s => s.Id).FirstAsync();
            var otherTenant = new Tenant($"Tenant-{Guid.NewGuid():N}"[..20], DateTime.UtcNow);
            db.Tenants.Add(otherTenant);
            await db.SaveChangesAsync();
            var otherClinic = new Clinic(otherTenant.Id, $"Foreign-{Guid.NewGuid():N}"[..14], "Ankara");
            var otherClient = new Client(otherTenant.Id, $"Foreign-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110067");
            db.AddRange(otherClinic, otherClient);
            await db.SaveChangesAsync();
            var otherPet = new Pet(otherTenant.Id, otherClient.Id, $"FPet-{Guid.NewGuid():N}"[..12], speciesId);
            db.Pets.Add(otherPet);
            await db.SaveChangesAsync();
            var otherVisit = new Visit(otherTenant.Id, otherClinic.Id, otherPet.Id, null, null, ctx.UserId, DateTime.UtcNow);
            var unassigned = await ctx.SeedForeignAssignedClinicAsync();
            var sameTenantVisit = new Visit(ctx.TenantId, unassigned, ctx.PetId, null, null, ctx.UserId, DateTime.UtcNow);
            db.Visits.AddRange(otherVisit, sameTenantVisit);
            await db.SaveChangesAsync();
            otherTenantVisitId = otherVisit.Id;
            unassignedClinicVisitId = sameTenantVisit.Id;
        }

        (await PutUrgencyAsync(ctx, otherTenantVisitId, true)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PutUrgencyAsync(ctx, unassignedClinicVisitId, true)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Concurrent_Urgency_Requests_Should_All_Succeed()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PutUrgencyAsync(ctx, visitId, true)));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{visitId}"))!.IsUrgent.Should().BeTrue();
    }

    [Fact]
    public async Task Today_Should_List_Urgent_First_Within_Waiting_And_InProgress_Groups()
    {
        var ctx = await SeedAsync();
        var pets = new[] { ctx.PetId, await ctx.SeedPetAsync(), await ctx.SeedPetAsync(), await ctx.SeedPetAsync() };
        var ids = new List<Guid>();
        foreach (var pet in pets)
        {
            var visit = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = pet })).Result!.Visit;
            ids.Add(visit.Id);
            await EventualConsistencyTestSupport.UntilClockPassesAsync(visit.ArrivedAtUtc); // arrivedAtUtc sırası belirgin olsun
        }

        // ids[0], ids[1] normal; ids[2] acil bekleyen; ids[3] acil ve devam ediyor
        await PutUrgencyAsync(ctx, ids[2], true);
        await PutUrgencyAsync(ctx, ids[3], true);
        await ctx.PostRawAsync($"/api/v1/visits/{ids[3]}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{ids[1]}/start");

        var today = await ctx.GetTodayAsync();

        // Bekliyor: acil (ids[2]) önce, sonra ids[0]; Devam ediyor: acil (ids[3]) önce, sonra ids[1].
        today.Items.Select(i => i.VisitId).Should().Equal(ids[2], ids[0], ids[3], ids[1]);
        today.Items.Where(i => i.IsUrgent).Select(i => i.VisitId).Should().BeEquivalentTo(new Guid?[] { ids[2], ids[3] });
    }

    // ---- Benim hastalarım (sorumlu hekim filtresi) ----

    [Fact]
    public async Task Today_Should_Filter_By_Responsible_Veterinarian_And_Leave_Hospitalizations_Untouched()
    {
        var ctx = await SeedAsync();
        var vet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Ali Veli");
        var otherVet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Diger");
        var pets = new[] { ctx.PetId, await ctx.SeedPetAsync(), await ctx.SeedPetAsync(), await ctx.SeedPetAsync() };

        var mine = (await ctx.PostVisitAsync(new
            { clinicId = ctx.ClinicId, petId = pets[0], responsibleVeterinarianUserId = vet.UserId })).Result!.Visit.Id;
        await ctx.PostVisitAsync(new
            { clinicId = ctx.ClinicId, petId = pets[1], responsibleVeterinarianUserId = otherVet.UserId });
        await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = pets[2] });
        await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30), pets[3]);
        await ctx.SeedActiveHospitalizationAsync(pets[1]);
        Guid carriedOver;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var petId = await ctx.SeedPetAsync();
            var old = new Visit(ctx.TenantId, ctx.ClinicId, petId, null, vet.UserId, ctx.UserId, DateTime.UtcNow.AddDays(-2));
            db.Visits.Add(old);
            await db.SaveChangesAsync();
            carriedOver = old.Id;
        }

        var all = await ctx.GetTodayAsync();
        all.Items.Should().HaveCount(5, "3 geliş + devralınan + 1 planlı randevu");

        var filtered = await ctx.GetTodayAsync(responsibleVeterinarianUserId: vet.UserId);

        // Hekimsiz planlı randevu (pets[3]) hekimin listesine girmez.
        filtered.Items.Select(i => i.VisitId).Should().BeEquivalentTo(new Guid?[] { mine, carriedOver });
        filtered.Items.Should().OnlyContain(i => i.ResponsibleVeterinarianUserId == vet.UserId);
        filtered.Items.Single(i => i.VisitId == mine).ResponsibleVeterinarianName.Should().Be("Dr. Ali Veli");
        filtered.ActiveHospitalizations.Should().HaveCount(1, "yatış listesi klinik düzeyindedir");
    }

    [Fact]
    public async Task Carried_Over_Visit_Of_Hospitalized_Pet_Should_Not_Count_As_Incomplete()
    {
        var ctx = await SeedAsync();
        var hospitalizedPet = await ctx.SeedPetAsync();
        var otherPet = await ctx.SeedPetAsync();
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Visits.Add(new Visit(ctx.TenantId, ctx.ClinicId, hospitalizedPet, null, null, ctx.UserId, DateTime.UtcNow.AddDays(-2)));
            db.Visits.Add(new Visit(ctx.TenantId, ctx.ClinicId, otherPet, null, null, ctx.UserId, DateTime.UtcNow.AddDays(-2)));
            await db.SaveChangesAsync();
        }

        await ctx.SeedActiveHospitalizationAsync(hospitalizedPet);

        // Yatıştaki hastanın gelişi taburcuya kadar bilerek açık kalır; yalnız diğeri "önceki günden açık" sayılır.
        (await ctx.GetTodayAsync()).OpenItems!.IncompleteVisitCount.Should().Be(1);
    }

    [Fact]
    public async Task Appointment_Veterinarian_Should_Show_On_Planned_Row_And_Pass_To_Visit_When_None_Chosen()
    {
        var ctx = await SeedAsync();
        var vet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Ali Veli");
        var otherVet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Diger");
        var mineAppt = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30), await ctx.SeedPetAsync(), vet.UserId);
        await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(45), await ctx.SeedPetAsync(), otherVet.UserId);

        // Planlı satırda randevunun hekimi; "Benim hastalarım" hekimin planlı randevularını da getirir.
        var mine = await ctx.GetTodayAsync(responsibleVeterinarianUserId: vet.UserId);
        var planned = mine.Items.Should().ContainSingle().Which;
        planned.AppointmentId.Should().Be(mineAppt);
        planned.ResponsibleVeterinarianName.Should().Be("Dr. Ali Veli");

        // Hekim seçmeden "Geldi": randevunun hekimi gelişe geçer.
        var visit = (await ctx.PostVisitAsync(new { appointmentId = mineAppt })).Result!.Visit;
        visit.ResponsibleVeterinarianUserId.Should().Be(vet.UserId);

        // Seçilen hekim randevununkini ezer.
        var otherAppt = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(60), await ctx.SeedPetAsync(), vet.UserId);
        var chosen = (await ctx.PostVisitAsync(new { appointmentId = otherAppt, responsibleVeterinarianUserId = otherVet.UserId })).Result!.Visit;
        chosen.ResponsibleVeterinarianUserId.Should().Be(otherVet.UserId);
    }

    [Fact]
    public async Task Today_Should_Reject_Responsible_User_Who_Is_Not_An_Active_Clinic_Veterinarian()
    {
        var ctx = await SeedAsync();
        var secretary = await ctx.SeedClinicUserAsync("Sekreter", "Ayse Sekreter");
        var vetOtherClinic = await ctx.SeedClinicUserAsync("Veteriner", "Baska Klinik", assignToClinic: false);

        foreach (var userId in new[] { secretary.UserId, vetOtherClinic.UserId, Guid.NewGuid(), Guid.Empty })
        {
            var response = await ctx.Http.GetAsync(
                $"/api/v1/visits/today?clinicId={ctx.ClinicId}&responsibleVeterinarianUserId={userId}");
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{userId} hekim değil");
            (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.Validation");
        }
    }

    [Fact]
    public async Task Today_Responsible_Filter_Should_Respect_Clinic_Assignment_And_Combine_With_Voided_View()
    {
        var ctx = await SeedAsync();
        var vet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Ali Veli");
        var otherPet = await ctx.SeedPetAsync();
        var mine = await VoidAsync(ctx, (await ctx.PostVisitAsync(new
            { clinicId = ctx.ClinicId, petId = ctx.PetId, responsibleVeterinarianUserId = vet.UserId })).Result!.Visit.Id);
        await VoidAsync(ctx, (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = otherPet })).Result!.Visit.Id);

        var voidedMine = await ctx.GetTodayAsync(voided: true, responsibleVeterinarianUserId: vet.UserId);
        voidedMine.Items.Should().ContainSingle(i => i.VisitId == mine && i.IsVoided);

        var otherClinic = await ctx.SeedForeignAssignedClinicAsync();
        (await ctx.Http.GetAsync(
                $"/api/v1/visits/today?clinicId={otherClinic}&responsibleVeterinarianUserId={vet.UserId}"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- Muayene bağlantısı ----

    [Fact]
    public async Task Examination_With_VisitId_Should_Start_Visit_Link_Examination_And_Block_Mistaken_Marking()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var create = await ctx.PostRawAsync("/api/v1/examinations", new
        {
            visitId,
            examinedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            visitReason = "Kontrol",
            findings = "Bulgu",
        });

        create.StatusCode.Should().Be(HttpStatusCode.Created);
        var examinationId = (await create.Content.ReadFromJsonAsync<ExaminationWriteResultDto>())!.Id;

        var detail = await ctx.Http.GetFromJsonAsync<ExaminationDetailDto>($"/api/v1/examinations/{examinationId}");
        detail!.VisitId.Should().Be(visitId);
        detail.PetId.Should().Be(ctx.PetId, "hasta tekrar seçilmedi, Visit'ten türetildi");

        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{visitId}"))!
            .CareStatus.Should().Be(VisitCareStatus.InProgress);

        var mistaken = await ctx.PostRawAsync(
            $"/api/v1/visits/{visitId}/corrections", new { reason = Reason, markAsMistaken = true });
        mistaken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(mistaken)).Should().Be("Visits.HasExaminations");
    }

    [Fact]
    public async Task Examination_With_Appointment_Visit_Should_Keep_Appointment_Completion_Behavior()
    {
        var ctx = await SeedAsync();
        var appointmentId = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30));
        var visitId = (await ctx.PostVisitAsync(new { appointmentId })).Result!.Visit.Id;

        var create = await ctx.PostRawAsync("/api/v1/examinations", new
        {
            visitId,
            examinedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            visitReason = "Kontrol",
        });

        create.StatusCode.Should().Be(HttpStatusCode.Created);
        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == appointmentId))
            .Status.Should().Be(AppointmentStatus.Completed);
        (await db.Examinations.AsNoTracking().SingleAsync(e => e.VisitId == visitId))
            .AppointmentId.Should().Be(appointmentId);
    }

    [Fact]
    public async Task Examination_Should_Reject_Completed_Visit_And_Mismatched_Pet()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var otherPet = await IntegrationTestAuthHelper.SeedPetInClinicAsync(_factory.Services, ctx.ClinicId);
        var mismatch = await ctx.PostRawAsync("/api/v1/examinations", new
        {
            visitId,
            petId = otherPet,
            examinedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            visitReason = "Kontrol",
        });
        mismatch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(mismatch)).Should().Be("Examinations.VisitMismatch");

        await ctx.PostRawAsync($"/api/v1/visits/{visitId}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{visitId}/complete");
        var closed = await ctx.PostRawAsync("/api/v1/examinations", new
        {
            visitId,
            examinedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            visitReason = "Kontrol",
        });
        closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IntegrationTestProblemDetails.ReadCodeAsync(closed)).Should().Be("Visits.NotOpen");
    }

    // ---- Bugün ----

    [Fact]
    public async Task Today_Should_Merge_Visits_And_Planned_Appointments_Into_Single_Ordered_List()
    {
        var ctx = await SeedAsync();

        var walkinPet = ctx.PetId;
        var walkin = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = walkinPet })).Result!.Visit;

        var apptPet = await ctx.SeedPetAsync();
        var apptWithVisit = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(20), apptPet);
        var apptVisit = (await ctx.PostVisitAsync(new { appointmentId = apptWithVisit })).Result!.Visit;
        await ctx.PostRawAsync($"/api/v1/visits/{apptVisit.Id}/start");

        var plannedPet = await ctx.SeedPetAsync();
        var planned = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(45), plannedPet, notes: "Kusma, iştahsızlık");

        var cancelledPet = await ctx.SeedPetAsync();
        var cancelled = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(50), cancelledPet);
        await ctx.UpdateAppointmentAsync(cancelled, a => a.Cancel());

        var completedPet = await ctx.SeedPetAsync();
        var completedVisit = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = completedPet })).Result!.Visit;
        await ctx.PostRawAsync($"/api/v1/visits/{completedVisit.Id}/start");
        await ctx.PostRawAsync($"/api/v1/visits/{completedVisit.Id}/complete");

        var today = await ctx.GetTodayAsync();

        today.Items.Should().HaveCount(4, "iptal edilen randevu ve randevulu Visit'in randevusu ayrı satır üretmez");
        today.Items.Select(i => i.VisitId).Should().Equal(walkin.Id, apptVisit.Id, null, completedVisit.Id);
        today.Items[0].CareStatus.Should().Be(VisitCareStatus.Waiting);
        today.Items[0].AppointmentId.Should().BeNull();
        today.Items[1].CareStatus.Should().Be(VisitCareStatus.InProgress);
        today.Items[1].AppointmentId.Should().Be(apptWithVisit);
        today.Items[2].AppointmentId.Should().Be(planned);
        today.Items[2].CareStatus.Should().BeNull();
        today.Items[2].AppointmentStatus.Should().Be(AppointmentStatus.Scheduled);
        today.Items[2].AppointmentNotes.Should().Be("Kusma, iştahsızlık", "Geldi penceresi geliş nedenine önerir (süreç denetimi 9)");
        today.Items[0].AppointmentNotes.Should().BeNull("randevusuz geliş");
        today.Items.Should().NotContain(i => i.AppointmentId == cancelled);
        today.Items.Count(i => i.AppointmentId == apptWithVisit).Should().Be(1);
        today.Items.Should().OnlyContain(i => !string.IsNullOrEmpty(i.PetName) && !string.IsNullOrEmpty(i.ClientName));
    }

    [Fact]
    public async Task Today_Payment_Indicator_And_Hospitalization_Should_Be_Separate_From_Care_Status()
    {
        var ctx = await SeedAsync();
        var apptPet = await ctx.SeedPetAsync();
        var appointmentId = await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(20), apptPet);
        var visit = (await ctx.PostVisitAsync(new { appointmentId })).Result!.Visit;
        var unpaid = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit;

        await ctx.SeedPaymentAsync(appointmentId, apptPet);
        await ctx.SeedActiveHospitalizationAsync(ctx.PetId);

        var today = await ctx.GetTodayAsync();

        var paidRow = today.Items.Single(i => i.VisitId == visit.Id);
        paidRow.PaymentIndicator.Should().Be(TodayPaymentIndicator.PaymentRecorded);
        paidRow.CareStatus.Should().Be(VisitCareStatus.Waiting, "ödeme bakım durumunu etkilemez");
        var unpaidRow = today.Items.Single(i => i.VisitId == unpaid.Id);
        unpaidRow.PaymentIndicator.Should().Be(TodayPaymentIndicator.NoPaymentRecorded);
        unpaidRow.HasActiveHospitalization.Should().BeTrue();
        today.ActiveHospitalizations.Should().ContainSingle(h => h.PetId == ctx.PetId);
    }

    [Fact]
    public async Task Today_Payment_Indicator_Should_Follow_Examination_Linked_To_Visit()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        var create = await ctx.PostRawAsync("/api/v1/examinations", new
        {
            visitId,
            examinedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            visitReason = "Kontrol",
        });
        var examinationId = (await create.Content.ReadFromJsonAsync<ExaminationWriteResultDto>())!.Id;

        (await ctx.GetTodayAsync()).Items.Single(i => i.VisitId == visitId)
            .PaymentIndicator.Should().Be(TodayPaymentIndicator.NoPaymentRecorded);

        await ctx.SeedPaymentAsync(null, ctx.PetId, examinationId);

        (await ctx.GetTodayAsync()).Items.Single(i => i.VisitId == visitId)
            .PaymentIndicator.Should().Be(TodayPaymentIndicator.PaymentRecorded);
    }

    [Fact]
    public async Task Today_Should_Carry_Over_Open_Visits_From_Previous_Day_Only_For_Today()
    {
        var ctx = await SeedAsync();
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Visits.Add(ctx.NewVisit(arrivedAtUtc: DateTime.UtcNow.AddDays(-1)));
            await db.SaveChangesAsync();
        }

        var today = await ctx.GetTodayAsync();
        today.Items.Should().ContainSingle();
        today.Items[0].IsCarriedOver.Should().BeTrue();
        today.Items[0].CareStatus.Should().Be(VisitCareStatus.Waiting);

        var yesterday = OperationDayBounds.ToLocalDate(DateTime.UtcNow.AddDays(-1));
        var past = await ctx.GetTodayAsync(yesterday);
        past.Items.Should().ContainSingle("geliş o günün kaydıdır; devralınma yalnızca bugün için eklenir");
        past.Items[0].IsCarriedOver.Should().BeFalse();
    }

    [Fact]
    public async Task Today_Should_Exclude_Voided_Visits()
    {
        var ctx = await SeedAsync();
        var id = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        await ctx.PostRawAsync($"/api/v1/visits/{id}/corrections", new { reason = Reason, markAsMistaken = true });

        (await ctx.GetTodayAsync()).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Today_Voided_View_Should_List_Only_Voided_Visits_Of_The_Day_With_Reason()
    {
        var ctx = await SeedAsync();
        var otherPet = await ctx.SeedPetAsync();
        var voidedId = await VoidAsync(ctx,
            (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id);
        var activeId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = otherPet })).Result!.Visit.Id;
        await ctx.SeedAppointmentAsync(TimeSpan.FromMinutes(30), otherPet);
        await ctx.SeedActiveHospitalizationAsync(otherPet);

        var voided = await ctx.GetTodayAsync(voided: true);

        voided.Items.Should().ContainSingle();
        voided.Items[0].VisitId.Should().Be(voidedId);
        voided.Items[0].IsVoided.Should().BeTrue();
        voided.Items[0].VoidReason.Should().Be(Reason);
        voided.ActiveHospitalizations.Should().BeEmpty();
        var normal = await ctx.GetTodayAsync();
        normal.Items.Should().Contain(i => i.VisitId == activeId);
        normal.Items.Should().OnlyContain(i => !i.IsVoided);
    }

    [Fact]
    public async Task Today_Voided_View_Should_Not_Include_Previous_Days_And_Should_Respect_Clinic_Assignment()
    {
        var ctx = await SeedAsync();
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var old = ctx.NewVisit(arrivedAtUtc: DateTime.UtcNow.AddDays(-3));
            old.MarkAsMistaken(Reason, DateTime.UtcNow);
            db.Visits.Add(old);
            await db.SaveChangesAsync();
        }

        (await ctx.GetTodayAsync(voided: true)).Items.Should().BeEmpty("devralınma voided görünümünde yoktur");

        var otherClinic = await ctx.SeedForeignAssignedClinicAsync();
        (await ctx.Http.GetAsync($"/api/v1/visits/today?clinicId={otherClinic}&voided=true"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Today_Should_Require_Clinic_And_Respect_Clinic_Assignment()
    {
        var ctx = await SeedAsync();

        var noClinic = await ctx.Http.GetAsync("/api/v1/visits/today");
        noClinic.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IntegrationTestProblemDetails.ReadCodeAsync(noClinic)).Should().Be("Visits.ClinicScopeRequired");

        var otherClinic = await ctx.SeedForeignAssignedClinicAsync();
        var denied = await ctx.Http.GetAsync($"/api/v1/visits/today?clinicId={otherClinic}");
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetById_Should_Return_404_For_Visit_In_Unassigned_Clinic()
    {
        var ctx = await SeedAsync();
        var otherClinic = await ctx.SeedForeignAssignedClinicAsync();
        Guid foreignVisitId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Clinics.Where(c => c.Id == otherClinic).Select(c => c.TenantId).SingleAsync();
            var client = new Client(tenantId, $"Foreign-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110055");
            db.Clients.Add(client);
            await db.SaveChangesAsync();
            var speciesId = await db.Species.Select(s => s.Id).FirstAsync();
            var pet = new Pet(tenantId, client.Id, $"FPet-{Guid.NewGuid():N}"[..12], speciesId);
            db.Pets.Add(pet);
            await db.SaveChangesAsync();
            var visit = new Visit(tenantId, otherClinic, pet.Id, null, null, ctx.UserId, DateTime.UtcNow);
            db.Visits.Add(visit);
            await db.SaveChangesAsync();
            foreignVisitId = visit.Id;
        }

        var response = await ctx.Http.GetAsync($"/api/v1/visits/{foreignVisitId}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.NotFound");
    }

    // ---- Sorumlu hekim ----

    [Fact]
    public async Task Veterinarians_Endpoint_Should_List_Only_Clinic_Veterinarians_With_Display_Names()
    {
        var ctx = await SeedAsync();
        var vet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Ali Veli");
        var vetWithoutName = await ctx.SeedClinicUserAsync("Veteriner", null);
        await ctx.SeedClinicUserAsync("Sekreter", "Ayse Sekreter");
        var vetOtherClinic = await ctx.SeedClinicUserAsync("Veteriner", "Baska Klinik", assignToClinic: false);

        var response = await ctx.Http.GetAsync($"/api/v1/clinics/{ctx.ClinicId}/veterinarians");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var list = (await response.Content.ReadFromJsonAsync<List<ClinicVeterinarianDto>>())!;
        list.Select(v => v.UserId).Should().BeEquivalentTo(new[] { vet.UserId, vetWithoutName.UserId });
        list.Single(v => v.UserId == vet.UserId).Name.Should().Be("Dr. Ali Veli");
        list.Single(v => v.UserId == vetWithoutName.UserId).Name.Should().Be(vetWithoutName.EmailLocalPart);
        list.Should().NotContain(v => v.UserId == vetOtherClinic.UserId);
    }

    [Fact]
    public async Task Veterinarians_Endpoint_Should_Return_403_For_Unassigned_Clinic()
    {
        var ctx = await SeedAsync();
        var other = await ctx.SeedForeignAssignedClinicAsync();

        var response = await ctx.Http.GetAsync($"/api/v1/clinics/{other}/veterinarians");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Visit_Should_Carry_Responsible_Veterinarian_Name_In_Create_Detail_And_Today()
    {
        var ctx = await SeedAsync();
        var vet = await ctx.SeedClinicUserAsync("Veteriner", "Dr. Ali Veli");

        var created = await ctx.PostVisitAsync(new
        {
            clinicId = ctx.ClinicId,
            petId = ctx.PetId,
            responsibleVeterinarianUserId = vet.UserId,
        });

        created.Response.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Result!.Visit.ResponsibleVeterinarianUserId.Should().Be(vet.UserId);
        created.Result.Visit.ResponsibleVeterinarianName.Should().Be("Dr. Ali Veli");

        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{created.Result.Visit.Id}"))!
            .ResponsibleVeterinarianName.Should().Be("Dr. Ali Veli");
        (await ctx.GetTodayAsync()).Items.Single(i => i.VisitId == created.Result.Visit.Id)
            .ResponsibleVeterinarianName.Should().Be("Dr. Ali Veli");
    }

    [Fact]
    public async Task Visit_Should_Reject_Non_Veterinarian_And_Other_Clinic_Veterinarian()
    {
        var ctx = await SeedAsync();
        var secretary = await ctx.SeedClinicUserAsync("Sekreter", "Ayse Sekreter");
        var otherClinicVet = await ctx.SeedClinicUserAsync("Veteriner", "Baska Klinik", assignToClinic: false);

        foreach (var invalid in new[] { secretary.UserId, otherClinicVet.UserId, Guid.NewGuid() })
        {
            var response = await ctx.PostVisitRawAsync(new
            {
                clinicId = ctx.ClinicId,
                petId = ctx.PetId,
                responsibleVeterinarianUserId = invalid,
            });

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await IntegrationTestProblemDetails.ReadCodeAsync(response)).Should().Be("Visits.Validation");
        }

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Visits.CountAsync(v => v.PetId == ctx.PetId)).Should().Be(0);
    }

    [Fact]
    public async Task MyDisplayName_Should_Be_Settable_And_Clearable_And_Show_In_Account_Summary()
    {
        var ctx = await SeedAsync();

        (await ctx.Http.PutAsJsonAsync("/api/v1/me/display-name", new { displayName = "  Dr. Ayse  " }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Users.AsNoTracking().SingleAsync(u => u.Id == ctx.UserId)).DisplayName.Should().Be("Dr. Ayse");
        }

        var tooLong = await ctx.Http.PutAsJsonAsync("/api/v1/me/display-name", new { displayName = new string('a', 121) });
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await ctx.Http.PutAsJsonAsync("/api/v1/me/display-name", new { displayName = "" }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using var scope2 = _factory.Services.CreateSystemScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db2.Users.AsNoTracking().SingleAsync(u => u.Id == ctx.UserId)).DisplayName.Should().BeNull();
    }

    // ---- Muayene listesi visitId filtresi / ikinci muayene ----

    [Fact]
    public async Task ExaminationsList_Should_Filter_By_VisitId()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        var otherPet = await ctx.SeedPetAsync();
        var otherVisitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = otherPet })).Result!.Visit.Id;
        var examinationId = await ctx.CreateExaminationAsync(visitId);
        await ctx.CreateExaminationAsync(otherVisitId);
        // Gelişsiz muayene başka bir hayvanda: kendi gelişini açar, bu gelişin listesine girmez.
        await ctx.CreateExaminationAsync(visitId: null, petId: await ctx.SeedPetAsync());

        var page = await ctx.Http.GetFromJsonAsync<PagedResult<ExaminationListItemDto>>(
            $"/api/v1/examinations?clinicId={ctx.ClinicId}&visitId={visitId}");

        page!.Items.Should().ContainSingle();
        page.Items[0].Id.Should().Be(examinationId);
        page.Items[0].VisitId.Should().Be(visitId);
        page.TotalItems.Should().Be(1);
    }

    [Fact]
    public async Task Examination_Without_Visit_Should_Link_Open_Visit_Or_Open_New_Visit_Today_Only()
    {
        var ctx = await SeedAsync();

        // Hayvanın açık (bekleyen) gelişi varsa muayene ona bağlanır ve geliş başlar.
        var waitingVisit = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;
        var linkedExam = await ctx.CreateExaminationAsync(visitId: null, petId: ctx.PetId);

        // Gelişi olmayan hayvanda bugünkü muayene yeni (randevusuz) geliş açar ve başlatır.
        var newPet = await ctx.SeedPetAsync();
        var openedExam = await ctx.CreateExaminationAsync(visitId: null, petId: newPet);

        // Geçmiş tarihli muayene arşiv kaydıdır: geliş açmaz.
        var oldPet = await ctx.SeedPetAsync();
        var pastExam = await ctx.CreateExaminationAsync(visitId: null, petId: oldPet, examinedAtUtc: DateTime.UtcNow.AddDays(-3));

        await using var scope = _factory.Services.CreateSystemScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = new[] { linkedExam, openedExam, pastExam };
        var exams = await db.Examinations.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id);

        exams[linkedExam].VisitId.Should().Be(waitingVisit);
        (await db.Visits.AsNoTracking().SingleAsync(v => v.Id == waitingVisit)).CareStatus.Should().Be(VisitCareStatus.InProgress);

        var openedVisitId = exams[openedExam].VisitId;
        var opened = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == openedVisitId);
        opened.PetId.Should().Be(newPet);
        opened.AppointmentId.Should().BeNull();
        opened.CareStatus.Should().Be(VisitCareStatus.InProgress);

        exams[pastExam].VisitId.Should().BeNull();
        (await db.Visits.AsNoTracking().AnyAsync(v => v.PetId == oldPet)).Should().BeFalse();
    }

    [Fact]
    public async Task ExaminationsList_Should_Return_Empty_For_Visit_Without_Examination_And_400_For_Empty_Guid()
    {
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var empty = await ctx.Http.GetFromJsonAsync<PagedResult<ExaminationListItemDto>>(
            $"/api/v1/examinations?clinicId={ctx.ClinicId}&visitId={visitId}");
        empty!.Items.Should().BeEmpty();

        var invalid = await ctx.Http.GetAsync($"/api/v1/examinations?clinicId={ctx.ClinicId}&visitId={Guid.Empty}");
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ExaminationsList_VisitId_Filter_Should_Not_Leak_Examinations_From_Unassigned_Clinic()
    {
        var ctx = await SeedAsync();
        var otherClinic = await ctx.SeedForeignAssignedClinicAsync();
        Guid foreignVisitId;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var petId = await IntegrationTestAuthHelper.SeedPetInClinicAsync(_factory.Services, otherClinic);
            var visit = new Visit(ctx.TenantId, otherClinic, petId, null, null, ctx.UserId, DateTime.UtcNow);
            db.Visits.Add(visit);
            db.Examinations.Add(new Backend.Veteriner.Domain.Examinations.Examination(
                ctx.TenantId, otherClinic, petId, null, DateTime.UtcNow.AddHours(-1), "Kontrol", "Bulgu", null, null,
                DateTime.UtcNow,
                visitId: visit.Id));
            await db.SaveChangesAsync();
            foreignVisitId = visit.Id;
        }

        var inOwnClinic = await ctx.Http.GetFromJsonAsync<PagedResult<ExaminationListItemDto>>(
            $"/api/v1/examinations?clinicId={ctx.ClinicId}&visitId={foreignVisitId}");
        inOwnClinic!.Items.Should().BeEmpty("başka klinikteki Visit'in muayeneleri kendi klinik kapsamında görünmez");

        var inForeignClinic = await ctx.Http.GetAsync($"/api/v1/examinations?clinicId={otherClinic}&visitId={foreignVisitId}");
        inForeignClinic.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Second_Examination_On_Same_Visit_Is_Currently_Allowed_Without_Product_Rule()
    {
        // K4 (randevu/Visit başına tek muayene kuralı) bu işin kapsamı dışıdır: mevcut davranış belgelenir.
        var ctx = await SeedAsync();
        var visitId = (await ctx.PostVisitAsync(new { clinicId = ctx.ClinicId, petId = ctx.PetId })).Result!.Visit.Id;

        var first = await ctx.CreateExaminationAsync(visitId);
        var second = await ctx.CreateExaminationAsync(visitId);

        second.Should().NotBe(first);
        var page = await ctx.Http.GetFromJsonAsync<PagedResult<ExaminationListItemDto>>(
            $"/api/v1/examinations?clinicId={ctx.ClinicId}&visitId={visitId}");
        page!.Items.Select(i => i.Id).Should().BeEquivalentTo(new[] { first, second });
        (await ctx.Http.GetFromJsonAsync<VisitDto>($"/api/v1/visits/{visitId}"))!
            .CareStatus.Should().Be(VisitCareStatus.InProgress);
    }

    // ---- Kurulum ----

    private async Task<VisitTestContext> SeedAsync(bool CorrectorOrNot = true, string[]? permissions = null)
    {
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await IntegrationTestAuthHelper.EnsureRolePermissionBindingsAsync(_factory.Services);

        Guid tenantId;
        Guid clinicId;
        Guid userId;
        string email;
        await using (var scope = _factory.Services.CreateSystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenant = await db.Tenants.SingleAsync(t => t.Name == DataSeeder.DefaultTenantName);
            var clinic = new Clinic(tenant.Id, $"Visit-{Guid.NewGuid():N}"[..14], "Izmir");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();

            var claim = await db.OperationClaims.SingleAsync(c => c.Name == "ClinicAdmin");
            email = $"visit-user-{Guid.NewGuid():N}@example.com";
            var user = new User(email, hasher.Hash("123456"), DateTime.UtcNow);
            db.Users.Add(user);
            await db.SaveChangesAsync();

            db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claim.Id));
            db.UserTenants.Add(new UserTenant(user.Id, tenant.Id, DateTime.UtcNow));
            db.UserClinics.Add(new UserClinic(user.Id, clinic.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();

            tenantId = tenant.Id;
            clinicId = clinic.Id;
            userId = user.Id;
        }

        var token = await IntegrationTestAuthHelper.IssueUserAccessTokenAsync(
            _factory.Services, email, permissions ?? (CorrectorOrNot ? CorrectorPermissions : OperatorPermissions));
        var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var ctx = new VisitTestContext(_factory.Services, http, tenantId, clinicId, userId);
        ctx.PetId = await ctx.SeedPetAsync();
        return ctx;
    }

    private sealed class VisitTestContext
    {
        private readonly IServiceProvider _services;

        public VisitTestContext(IServiceProvider services, HttpClient http, Guid tenantId, Guid clinicId, Guid userId)
        {
            _services = services;
            Http = http;
            TenantId = tenantId;
            ClinicId = clinicId;
            UserId = userId;
        }

        public HttpClient Http { get; }
        public Guid TenantId { get; }
        public Guid ClinicId { get; }
        public Guid UserId { get; }
        public Guid PetId { get; set; }

        public Visit NewVisit(Guid? appointmentId = null, DateTime? arrivedAtUtc = null)
            => new(TenantId, ClinicId, PetId, appointmentId, null, UserId, arrivedAtUtc ?? DateTime.UtcNow);

        public async Task<(HttpResponseMessage Response, VisitCreateResultDto? Result)> PostVisitAsync(object body)
        {
            var response = await Http.PostAsJsonAsync("/api/v1/visits", body);
            var result = response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<VisitCreateResultDto>()
                : null;
            return (response, result);
        }

        public Task<HttpResponseMessage> PostVisitRawAsync(object body) => Http.PostAsJsonAsync("/api/v1/visits", body);

        public Task<HttpResponseMessage> PostRawAsync(string url, object? body = null)
            => body is null ? Http.PostAsync(url, null) : Http.PostAsJsonAsync(url, body);

        public async Task<VisitDto> ReadVisitAsync(HttpResponseMessage response)
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<VisitDto>())!;
        }

        public async Task<TodayDto> GetTodayAsync(
            DateOnly? localDate = null, bool voided = false, Guid? responsibleVeterinarianUserId = null)
        {
            var url = $"/api/v1/visits/today?clinicId={ClinicId}";
            if (localDate is { } d)
                url += $"&localDate={d:yyyy-MM-dd}";
            if (voided)
                url += "&voided=true";
            if (responsibleVeterinarianUserId is { } vetId)
                url += $"&responsibleVeterinarianUserId={vetId}";

            var response = await Http.GetAsync(url);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<TodayDto>())!;
        }

        public async Task<Guid> CreateExaminationAsync(Guid? visitId, Guid? petId = null, DateTime? examinedAtUtc = null)
        {
            var response = await Http.PostAsJsonAsync("/api/v1/examinations", new
            {
                visitId,
                clinicId = visitId is null ? ClinicId : (Guid?)null,
                petId,
                examinedAtUtc = examinedAtUtc ?? DateTime.UtcNow.AddMinutes(-5),
                visitReason = "Kontrol",
            });
            response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<ExaminationWriteResultDto>())!.Id;
        }

        public async Task<Guid> SeedPetAsync()
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var client = new Client(TenantId, $"VClient-{Guid.NewGuid():N}"[..14], DateTime.UtcNow, "905551110077");
            db.Clients.Add(client);
            await db.SaveChangesAsync();
            var speciesId = await db.Species.OrderBy(s => s.DisplayOrder).Select(s => s.Id).FirstAsync();
            var pet = new Pet(TenantId, client.Id, $"VPet-{Guid.NewGuid():N}"[..12], speciesId);
            db.Pets.Add(pet);
            await db.SaveChangesAsync();
            return pet.Id;
        }

        public async Task<Guid> SeedAppointmentAsync(TimeSpan fromNow, Guid? petId = null, Guid? veterinarianUserId = null, string? notes = null)
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var appointment = new Appointment(
                TenantId, ClinicId, petId ?? PetId, TodaySlot.FromNow(fromNow), 30,
                AppointmentType.Consultation, AppointmentStatus.Scheduled, notes, veterinarianUserId: veterinarianUserId);
            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();
            return appointment.Id;
        }

        public async Task UpdateAppointmentAsync(Guid appointmentId, Func<Appointment, Backend.Veteriner.Domain.Shared.Result> change)
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var appointment = await db.Appointments.SingleAsync(a => a.Id == appointmentId);
            change(appointment).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
        }

        public async Task SeedPaymentAsync(Guid? appointmentId, Guid petId, Guid? examinationId = null)
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var clientId = await db.Pets.Where(p => p.Id == petId).Select(p => p.ClientId).SingleAsync();
            db.Payments.Add(new Payment(
                TenantId, ClinicId, clientId, petId, appointmentId, examinationId,
                150m, "TRY", PaymentMethod.Cash, DateTime.UtcNow.AddMinutes(-1), "Visit test"));
            await db.SaveChangesAsync();
        }

        public async Task SeedActiveHospitalizationAsync(Guid petId)
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Hospitalizations.Add(new Hospitalization(
                TenantId, ClinicId, petId, null, DateTime.UtcNow.AddHours(-3),
                DateTime.UtcNow.AddDays(1), "Gozlem", null, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        public sealed record SeededUser(Guid UserId, string Email)
        {
            public string EmailLocalPart => Email[..Email.IndexOf('@')];
        }

        /// <summary>Verilen operasyon claim'li kullanıcı; isteğe bağlı olarak test kliniğine atanır.</summary>
        public async Task<SeededUser> SeedClinicUserAsync(string claimName, string? displayName, bool assignToClinic = true)
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

            var claim = await db.OperationClaims.SingleAsync(c => c.Name == claimName);
            var email = $"visit-{claimName.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
            var user = new User(email, hasher.Hash("123456"), DateTime.UtcNow);
            user.SetDisplayName(displayName, DateTime.UtcNow);
            db.Users.Add(user);
            await db.SaveChangesAsync();

            db.UserOperationClaims.Add(new UserOperationClaim(user.Id, claim.Id));
            db.UserTenants.Add(new UserTenant(user.Id, TenantId, DateTime.UtcNow));
            if (assignToClinic)
                db.UserClinics.Add(new UserClinic(user.Id, ClinicId, DateTime.UtcNow));
            await db.SaveChangesAsync();

            return new SeededUser(user.Id, email);
        }

        /// <summary>Kullanıcıya atanmamış, aynı kiracıda ikinci klinik.</summary>
        public async Task<Guid> SeedForeignAssignedClinicAsync()
        {
            await using var scope = _services.CreateSystemScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var clinic = new Clinic(TenantId, $"Other-{Guid.NewGuid():N}"[..14], "Bursa");
            db.Clinics.Add(clinic);
            await db.SaveChangesAsync();
            return clinic.Id;
        }
    }
}
