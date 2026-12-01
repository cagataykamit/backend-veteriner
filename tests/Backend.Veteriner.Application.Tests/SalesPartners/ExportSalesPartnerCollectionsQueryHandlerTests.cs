using System.Text;
using Ardalis.Specification;
using AwesomeAssertions;
using Backend.Veteriner.Application.Common.Abstractions;
using Backend.Veteriner.Application.SalesPartners.Queries.ExportCollections;
using Backend.Veteriner.Application.SalesPartners.Specs;
using Backend.Veteriner.Domain.SalesPartners;
using Backend.Veteriner.Domain.Tenants;
using Moq;

namespace Backend.Veteriner.Application.Tests.SalesPartners;

/// <summary>CSV'de tahsilatın paketi ve uygulanan komisyon oranı (ADR-037 2026-12-01 ikinci eki).</summary>
public sealed class ExportSalesPartnerCollectionsQueryHandlerTests
{
    [Fact]
    public async Task Export_Should_Write_Plan_And_Applied_Rate_Columns()
    {
        var now = new DateTime(2027, 3, 1, 9, 0, 0, DateTimeKind.Utc);
        var partner = SalesPartner.Create("Ali Ortak", null, null, null, now);
        var code = DiscountCode.Create(partner.Id, "ISIK10", 10m, PlanCommissionRates.Default, null, null, null, now).Value!;
        var redemption = DiscountRedemption.Redeem(Guid.NewGuid(), null, code, partner, 0, now).Value!;
        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Monthly, SubscriptionPlanCode.Basic, 99_900, 9_990,
            ChargeSpan.For(now, BillingPeriodKind.Monthly), now);
        redemption.RecordCollection(Guid.NewGuid(), BillingPeriodKind.Monthly, SubscriptionPlanCode.Pro, 179_000, 17_900,
            ChargeSpan.For(now.AddMonths(1), BillingPeriodKind.Monthly), now.AddMonths(1));

        var partners = new Mock<IReadRepository<SalesPartner>>();
        partners.Setup(x => x.ListAsync(It.IsAny<SalesPartnersOrderedSpec>(), It.IsAny<CancellationToken>())).ReturnsAsync([partner]);
        var redemptions = new Mock<IReadRepository<DiscountRedemption>>();
        redemptions.Setup(x => x.ListAsync(It.IsAny<DiscountRedemptionsByPartnerSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([redemption]);
        var tenants = new Mock<IReadRepository<Tenant>>();
        tenants.Setup(x => x.ListAsync(It.IsAny<ISpecification<Tenant>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var result = await new ExportSalesPartnerCollectionsQueryHandler(partners.Object, redemptions.Object, tenants.Object)
            .Handle(new ExportSalesPartnerCollectionsQuery(null), CancellationToken.None);

        var lines = Encoding.UTF8.GetString(result.Value!.ContentUtf8Bom).TrimStart('﻿')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
        lines[0].Should().Be(
            "Ortak;Kod;Klinik;Tahsilat tarihi;Dönem;Paket;Brüt (TL);İndirim (TL);Net (TL);Komisyon oranı (%);Komisyon (TL);Durum;Ödendi tarihi;Not");
        lines[1].Should().Be("Ali Ortak;ISIK10;;01.03.2027;Aylık;Temel;999,00;99,90;899,10;20,00;179,82;Tahakkuk;;");
        lines[2].Should().Be("Ali Ortak;ISIK10;;01.04.2027;Aylık;Profesyonel;1790,00;179,00;1611,00;15,00;241,65;Tahakkuk;;");
    }
}
