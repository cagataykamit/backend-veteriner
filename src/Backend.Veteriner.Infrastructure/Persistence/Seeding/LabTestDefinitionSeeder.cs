using Backend.Veteriner.Domain.LabResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Veteriner.Infrastructure.Persistence.Seeding;

/// <summary>
/// Sistem lab şablonları (ADR-055 K5, süreç denetimi 22): Hemogram ve Biyokimya, kedi ve köpek referans aralıklarıyla. Yalnız eksik şablon
/// eklenir (koda göre); var olan satıra dokunulmaz. Aralıklar yaygın analizör referanslarındandır; klinik kopyalayıp kendi cihazının
/// aralıklarıyla düzenler. Kodlar sabittir, adlar Türkçe.
/// </summary>
public static class LabTestDefinitionSeeder
{
    private static readonly Guid Cat = Guid.Parse("2C1C8F3A-6B0B-4D1E-9F2A-111111010001");
    private static readonly Guid Dog = Guid.Parse("2C1C8F3A-6B0B-4D1E-9F2A-111111010002");

    private static LabTestParameterInput P(string code, string name, string unit, decimal dogLow, decimal dogHigh, decimal catLow, decimal catHigh)
        => new(code, name, unit, null, null, [new LabTestSpeciesRangeInput(Dog, dogLow, dogHigh), new LabTestSpeciesRangeInput(Cat, catLow, catHigh)]);

    public static readonly (string Code, string Name, string Category, LabTestParameterInput[] Parameters)[] Catalog =
    [
        ("HEMOGRAM", "Hemogram (tam kan sayımı)", "Hematoloji",
        [
            P("WBC", "Lökosit (WBC)", "10⁹/L", 5.05m, 16.76m, 2.87m, 17.02m),
            P("NEU", "Nötrofil", "10⁹/L", 2.95m, 11.64m, 2.30m, 10.29m),
            P("LYM", "Lenfosit", "10⁹/L", 1.05m, 5.10m, 0.92m, 6.88m),
            P("MONO", "Monosit", "10⁹/L", 0.16m, 1.12m, 0.05m, 0.67m),
            P("EOS", "Eozinofil", "10⁹/L", 0.06m, 1.23m, 0.17m, 1.57m),
            P("RBC", "Eritrosit (RBC)", "10¹²/L", 5.65m, 8.87m, 6.54m, 12.20m),
            P("HGB", "Hemoglobin (HGB)", "g/dL", 13.1m, 20.5m, 9.8m, 16.2m),
            P("HCT", "Hematokrit (HCT)", "%", 37.3m, 61.7m, 30.3m, 52.3m),
            P("MCV", "Ortalama eritrosit hacmi (MCV)", "fL", 61.6m, 73.5m, 35.9m, 53.1m),
            P("MCH", "Ortalama eritrosit hemoglobini (MCH)", "pg", 21.2m, 25.9m, 11.8m, 17.3m),
            P("MCHC", "Ortalama eritrosit hemoglobin konsantrasyonu (MCHC)", "g/dL", 32.0m, 37.9m, 28.1m, 35.8m),
            P("RDW", "Eritrosit dağılım genişliği (RDW)", "%", 13.6m, 21.7m, 15.0m, 27.0m),
            P("PLT", "Trombosit (PLT)", "10⁹/L", 148m, 484m, 151m, 600m),
        ]),
        ("BIYOKIMYA", "Biyokimya paneli", "Biyokimya",
        [
            P("ALT", "Alanin aminotransferaz (ALT)", "U/L", 10m, 125m, 12m, 130m),
            P("AST", "Aspartat aminotransferaz (AST)", "U/L", 0m, 50m, 0m, 48m),
            P("ALP", "Alkalen fosfataz (ALP)", "U/L", 23m, 212m, 14m, 111m),
            P("GGT", "Gama glutamil transferaz (GGT)", "U/L", 0m, 11m, 0m, 4m),
            P("TBIL", "Total bilirubin", "mg/dL", 0m, 0.9m, 0m, 0.9m),
            P("BUN", "Kan üre azotu (BUN)", "mg/dL", 7m, 27m, 16m, 36m),
            P("CREA", "Kreatinin", "mg/dL", 0.5m, 1.8m, 0.8m, 2.4m),
            P("GLU", "Glukoz", "mg/dL", 74m, 143m, 71m, 159m),
            P("TP", "Total protein", "g/dL", 5.2m, 8.2m, 5.7m, 8.9m),
            P("ALB", "Albümin", "g/dL", 2.3m, 4.0m, 2.2m, 4.0m),
            P("GLOB", "Globulin", "g/dL", 2.5m, 4.5m, 2.8m, 5.1m),
            P("CHOL", "Kolesterol", "mg/dL", 110m, 320m, 65m, 225m),
            P("PHOS", "Fosfor", "mg/dL", 2.5m, 6.8m, 3.1m, 7.5m),
            P("CA", "Kalsiyum", "mg/dL", 7.9m, 12.0m, 7.8m, 11.3m),
        ]),
    ];

    public static async Task SeedAsync(AppDbContext db, ILogger? logger = null, CancellationToken ct = default)
    {
        var codes = Catalog.Select(c => c.Code).ToArray();
        var existing = await db.LabTestDefinitions.Where(d => d.TenantId == null && d.Code != null && codes.Contains(d.Code)).Select(d => d.Code!).ToListAsync(ct);
        var utcNow = TimeProvider.System.GetUtcNow().UtcDateTime;
        var added = 0;

        foreach (var (code, name, category, parameters) in Catalog.Where(c => !existing.Contains(c.Code)))
        {
            db.LabTestDefinitions.Add(LabTestDefinition.CreateSystem(code, name, category, parameters, utcNow));
            added++;
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(ct);
            logger?.LogInformation("LabTestDefinitionSeeder: {Added} system lab template(s) added.", added);
        }
    }
}
