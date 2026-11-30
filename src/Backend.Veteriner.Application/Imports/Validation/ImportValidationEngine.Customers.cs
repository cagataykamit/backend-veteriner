using Backend.Veteriner.Application.Imports.Mapping;
using Backend.Veteriner.Domain.Clients;
using Backend.Veteriner.Domain.Imports;
using Backend.Veteriner.Domain.Shared;

namespace Backend.Veteriner.Application.Imports.Validation;

public sealed partial class ImportValidationEngine
{
    private const int MaxClientNameLength = 300;
    private const int MinClientNameLength = 2;
    private const int MaxAddressLength = 500;

    /// <summary>Adı çok kısa ama bağlı kaydı olan müşterinin aktarıldığı ad (ardına müşteri no eklenir).</summary>
    private const string ShortNamePlaceholder = "İsimsiz müşteri";

    private HashSet<string>? _customerRefsWithRecords;

    /// <summary>Hasta ya da hesap hareketi satırı bu müşteri numarasına bağlanıyor mu.</summary>
    private bool HasLinkedCustomerRecords(string reference)
    {
        _customerRefsWithRecords ??= new[] { ImportTable.Pets, ImportTable.AccountEntries }
            .Where(_input.Tables.ContainsKey)
            .SelectMany(t => _input.Tables[t].Select(row => new ImportRowReader(_input.Mapping.ColumnsOf(t), row).Raw("MusteriNo")))
            .Select(ImportValueParsers.NormalizeText)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _customerRefsWithRecords.Contains(reference);
    }

    /// <summary>Müşteri bağlantı noktası: dosyada yeni oluşacak (<c>file:satır</c>) veya mevcut kayıt (<c>db:id</c>).</summary>
    private sealed record OwnerRef(string Key, Guid? ClientId, bool HasEmail);

    private sealed class CustomerNode
    {
        public CustomerNode(int row) => Row = row;

        public int Row { get; }
        public ImportRowValidationStatus Status { get; set; }

        /// <summary>Hastaların bağlanacağı müşteri; hatalı satırda null.</summary>
        public OwnerRef? Owner { get; set; }

        /// <summary>Satır hatalıysa ilk hatanın mesajı (bağlı satırlarda asıl neden olarak gösterilir).</summary>
        public string? Reason { get; set; }
    }

    private readonly Dictionary<string, CustomerNode> _customerByRef = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Name, string Phone), CustomerNode> _customerByNamePhone = new();
    private readonly Dictionary<(string Name, string Email), CustomerNode> _customerByNameEmail = new();
    private readonly Dictionary<string, List<CustomerNode>> _customerByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _fileNamesByPhone = new(StringComparer.Ordinal);

    private ImportRowResult ProcessCustomer(ImportRowReader reader)
    {
        var issues = new List<ImportIssue>();

        var reference = ImportValueParsers.NormalizeText(reader.Raw("MusteriNo"));
        var fullName = ImportValueParsers.NormalizeText(reader.Raw("AdSoyad"));
        string? shortName = null;
        if (fullName is null)
        {
            issues.Add(ImportRules.RequiredMissing.At("AdSoyad"));
        }
        else if (fullName.Length < MinClientNameLength)
        {
            // Çok kısa ad (eski programda "." gibi): bağlı kaydı varsa yer tutucu adla aktarılır, yoksa atlanır (aşağıda).
            shortName = fullName;
            fullName = reference is null ? ShortNamePlaceholder : $"{ShortNamePlaceholder} ({reference})";
        }
        else if (fullName.Length > MaxClientNameLength)
            issues.Add(ImportRules.FieldTooLong.At("AdSoyad", $"Ad soyad en fazla {MaxClientNameLength} karakter olabilir."));

        var rawPhone = reader.Raw("Telefon");
        var (phone, phoneInvalid) = ImportValueParsers.ParsePhone(rawPhone);
        if (phoneInvalid)
            issues.Add(ImportRules.PhoneInvalid.At("Telefon", value: rawPhone));

        string? email = null;
        var rawEmail = reader.Raw("Eposta");
        if (rawEmail is not null)
        {
            if (ImportValueParsers.IsValidEmail(rawEmail))
                email = rawEmail.ToLowerInvariant();
            else
                issues.Add(ImportRules.EmailInvalid.At("Eposta", value: rawEmail));
        }

        var address = reader.Raw("Adres");
        if (address is { Length: > MaxAddressLength })
            issues.Add(ImportRules.FieldTooLong.At("Adres", $"Adres en fazla {MaxAddressLength} karakter olabilir."));

        var notes = ReadText(reader, "Not", Client.MaxNotesLength, issues);

        // Cep olmayan numara (sabit hat, yurt dışı) telefon alanına girmez; kaybolmasın diye müşteri notuna yazılır.
        if (phoneInvalid)
            notes = string.Join('\n', new[] { notes, $"Dosyadaki telefon: {rawPhone!.Trim()} (cep numarası değil, telefon alanına alınmadı)" }.Where(s => s is not null));

        var (openingBalance, balanceDate) = ReadOpeningBalance(reader, issues);
        var (nationalId, taxNumber, taxOffice) = ReadInvoicingIdentity(reader, issues);
        // Geçersiz kimlik / vergi no fatura bilgisine girmez; kaybolmasın diye müşteri notuna yazılır (K-14).
        if (issues.Any(i => i.Code == ImportRules.TaxIdInvalid.Code) && reader.Raw("KimlikNo") is { } rawTaxId)
            notes = string.Join('\n', new[] { notes, $"Dosyadaki kimlik no: {rawTaxId.Trim()} (geçersiz, fatura bilgisine alınmadı)" }.Where(s => s is not null));
        var remindersOptedOut = ReadClientInactive(reader, issues);

        // Çok kısa adlı müşteri: bağlı hastası, hesap hareketi ya da bakiyesi yoksa büyük olasılıkla deneme kaydıdır, atlanır;
        // varsa yer tutucu adla uyarıyla aktarılır ve dosyadaki ad notta kalır.
        if (shortName is not null)
        {
            if ((reference is null || !HasLinkedCustomerRecords(reference)) && openingBalance is null or 0)
            {
                issues.Clear();
                issues.Add(ImportRules.ShortNameCustomerSkipped.At("AdSoyad", value: shortName));
                return Finish(ImportTable.Customers, reader.RowNumber, issues, new ImportNormalizedCustomer(reference, shortName, null, null, null), ImportRowAction.Skip);
            }

            issues.Add(ImportRules.ShortNameCustomerKept.At("AdSoyad", $"Ad çok kısa ('{shortName}'); '{fullName}' adıyla aktarılacak, kontrol edin.", shortName));
            notes = string.Join('\n', new[] { notes, $"Dosyadaki ad: {shortName} (çok kısa, yer tutucu adla aktarıldı)" }.Where(s => s is not null));
        }

        var node = new CustomerNode(reader.RowNumber);
        if (reference is not null)
        {
            if (_customerByRef.TryGetValue(reference, out var first))
            {
                issues.Add(ImportRules.DuplicateReference.At(
                    "MusteriNo", $"Bu müşteri numarası {first.Row}. satırda da kullanılmış.", reference));
            }
            else
            {
                _customerByRef[reference] = node;
            }
        }

        var normalized = new ImportNormalizedCustomer(
            reference, fullName, phone, email, address, openingBalance, balanceDate, nationalId, taxNumber, taxOffice, remindersOptedOut, notes);
        if (HasError(issues))
            return Complete(node, Finish(ImportTable.Customers, reader.RowNumber, issues, normalized));

        var nameKey = NameKey(fullName!);

        // Dosya içi mükerrer: ilk görülen kazanır, bağlı hastalar ona bağlanır.
        var canonical = FindFileCustomer(nameKey, phone, email);
        if (canonical is not null)
        {
            node.Owner = canonical.Owner;
            issues.Add(ImportRules.DuplicateInFile.At(null, $"Aynı müşteri {canonical.Row}. satırda da var; bu satır atlanacak."));
            var merged = MergeBalanceIntoCanonical(canonical.Row, reader.RowNumber, normalized, issues);
            return Complete(node, Finish(
                ImportTable.Customers, reader.RowNumber, issues, merged ? normalized with { OpeningBalance = null, BalanceDate = null } : WithoutBalance(normalized, issues),
                ImportRowAction.Skip, mergedIntoRow: canonical.Row));
        }

        // Kiracıda mevcut müşteri: önce kaynak kimliği (ADR-051; adı ya da telefonu değişmiş olabilir), sonra ad + telefon / e-posta (K4).
        var bySource = FindLinkedClient(reference);
        var existing = bySource ?? FindExistingClient(nameKey, phone, email);
        if (existing is not null)
        {
            if (_onDuplicateClient == ImportOptionsDocument.Error)
            {
                issues.Add(ImportRules.DuplicateClient.At());
                return Complete(node, Finish(ImportTable.Customers, reader.RowNumber, issues, normalized));
            }

            node.Owner = new OwnerRef($"db:{existing.Id}", existing.Id, existing.Email is not null);
            RegisterFileCustomer(node, nameKey, phone, email);
            issues.Add(bySource is not null ? ImportRules.MatchedBySourceId.At("MusteriNo", value: reference) : ImportRules.MatchedExisting.At());
            if (_onDuplicateClient == ImportOptionsDocument.Skip)
            {
                return Complete(node, Finish(
                    ImportTable.Customers, reader.RowNumber, issues, WithoutBalance(normalized, issues), ImportRowAction.Skip, existing.Id));
            }

            return Complete(node, Finish(
                ImportTable.Customers, reader.RowNumber, issues, WithBalanceDifference(normalized, issues, existing.Id), ImportRowAction.Match,
                existing.Id));
        }

        // Yeni müşteri: ayırt edilemeyen/benzer kayıtlar için bilgi ve uyarı.
        if (phone is not null && IsPhoneShared(nameKey, phone))
            issues.Add(ImportRules.SharedPhone.At("Telefon"));

        if (phone is null && email is null
            && (_customerByName.ContainsKey(nameKey) || _dbClientNames.Contains(nameKey)))
        {
            issues.Add(ImportRules.PossibleDuplicate.At("AdSoyad"));
        }

        node.Owner = new OwnerRef($"file:{reader.RowNumber}", null, email is not null);
        RegisterFileCustomer(node, nameKey, phone, email);
        return Complete(node, Finish(ImportTable.Customers, reader.RowNumber, issues, normalized, ImportRowAction.Create));
    }

    /// <summary>
    /// Açık bakiye (ADR-048 T3): artı tutar devir borcu, eksi tutar devir alacağıdır; okunamayan tutar uyarıdır (müşteri yine
    /// aktarılır). Bakiye tarihi yalnız devir ücretinin açıklaması içindir.
    /// </summary>
    private (decimal? Balance, DateOnly? BalanceDate) ReadOpeningBalance(ImportRowReader reader, List<ImportIssue> issues)
    {
        var raw = reader.Raw("AcikBakiye");
        var (amount, valid) = ImportValueParsers.ParseAmount(raw);
        if (!valid)
        {
            issues.Add(ImportRules.AmountInvalid.At("AcikBakiye", value: raw));
            return (null, null);
        }

        if (amount is null or 0)
            return (null, null);

        DateOnly? balanceDate = null;
        if (reader.Raw("BakiyeTarihi") is { } rawDate)
        {
            var parsed = ImportValueParsers.ParseDate(rawDate).Value;
            if (parsed is { } date && date <= _today)
                balanceDate = date;
            else
                issues.Add(ImportRules.BalanceDateIgnored.At("BakiyeTarihi", value: rawDate));
        }

        return (amount, balanceDate);
    }

    /// <summary>
    /// Fatura kimliği: 11 hane geçerli TCKN → bireysel, 10 hane geçerli VKN → kurumsal (vergi dairesiyle). Geçersiz numara
    /// uyarıdır, müşteri kimliksiz aktarılır; kural <see cref="TurkishTaxIdentity"/> ve <c>Client.ApplyInvoicingIdentity</c>'dedir.
    /// </summary>
    private static (string? NationalId, string? TaxNumber, string? TaxOffice) ReadInvoicingIdentity(
        ImportRowReader reader, List<ImportIssue> issues)
    {
        var raw = reader.Raw("KimlikNo");
        if (raw is null)
            return (null, null, null);

        var digits = TurkishTaxIdentity.Normalize(raw.Replace(" ", string.Empty));
        if (TurkishTaxIdentity.IsValidNationalId(digits))
            return (digits, null, null);

        if (TurkishTaxIdentity.IsValidTaxNumber(digits))
        {
            var office = ImportValueParsers.NormalizeText(reader.Raw("VergiDairesi"));
            if (office is { Length: > Client.MaxTaxOfficeLength })
                issues.Add(ImportRules.FieldTooLong.At("VergiDairesi", $"Vergi dairesi en fazla {Client.MaxTaxOfficeLength} karakter olabilir."));
            return (null, digits, office);
        }

        issues.Add(ImportRules.TaxIdInvalid.At("KimlikNo", value: raw));
        return (null, null, null);
    }

    /// <summary>Durum: boş/Aktif → false; Pasif → hatırlatma istemiyor (bilgi); tanınmayan → uyarı, aktif.</summary>
    private static bool ReadClientInactive(ImportRowReader reader, List<ImportIssue> issues)
    {
        var raw = reader.Raw("Durum");
        switch (ImportTextFolding.Fold(raw))
        {
            case "" or "aktif" or "active":
                return false;
            case "pasif" or "inactive":
                issues.Add(ImportRules.InactiveClient.At("Durum"));
                return true;
            default:
                issues.Add(ImportRules.StatusUnrecognized.At("Durum", value: raw));
                return false;
        }
    }

    /// <summary>
    /// Dosyada aynı müşterinin ikinci kartı (eski programda mükerrer kart): bakiyesi kaybolmasın diye yeni oluşacak ilk kartın bakiyesine
    /// eklenir; iki satıra da tutarıyla bilgi yazılır. İlk kart mevcut müşteriyle eşleştiyse ya da hatalıysa eklenmez (false; bakiye
    /// <see cref="WithoutBalance"/> ile uyarıya düşer).
    /// </summary>
    private bool MergeBalanceIntoCanonical(int canonicalRow, int row, ImportNormalizedCustomer duplicate, List<ImportIssue> issues)
    {
        if (duplicate.OpeningBalance is not { } amount || amount == 0)
            return false;

        var index = _results.FindLastIndex(r => r.Table == ImportTable.Customers && r.RowNumber == canonicalRow);
        if (index < 0 || _results[index] is not { Normalized: ImportNormalizedCustomer { Action: ImportRowAction.Create } first } result)
            return false;

        var total = (first.OpeningBalance ?? 0m) + amount;
        _results[index] = result with
        {
            Normalized = first with { OpeningBalance = total == 0 ? null : total, BalanceDate = first.BalanceDate ?? duplicate.BalanceDate },
            Issues = [.. result.Issues, ImportRules.BalanceMergedFromDuplicate.At(
                "AcikBakiye", $"Aynı müşterinin {row}. satırdaki kartının bakiyesi ({Money(amount)}) eklendi; toplam {Money(total)}.")],
        };
        issues.Add(ImportRules.BalanceMergedFromDuplicate.At(
            "AcikBakiye", $"Bu kartın bakiyesi ({Money(amount)}) {canonicalRow}. satırdaki aynı müşterinin bakiyesine eklendi."));
        return true;
    }

    /// <summary>Eşleşen veya mükerrer müşteri satırına bakiye eklenmez (mevcut veri ezilmez, K4).</summary>
    private static ImportNormalizedCustomer WithoutBalance(ImportNormalizedCustomer normalized, List<ImportIssue> issues)
    {
        if (normalized.OpeningBalance is null)
            return normalized;

        issues.Add(ImportRules.BalanceNotAppliedToExisting.At("AcikBakiye"));
        return normalized with { OpeningBalance = null, BalanceDate = null };
    }

    /// <summary>
    /// Eşleşen müşteride bakiye farkı (ADR-051): dosyadaki bakiye (boş = 0) Vetinity'deki net bakiyeden farklıysa fark satıra yazılır
    /// ve uyarı eklenir; otomatik uygulanmaz (commit seçimi <c>balanceDifferences</c>). Bakiye okunmadıysa (açık bakiye eşlenmemiş)
    /// eski kural (<see cref="WithoutBalance"/>), okunamayan tutarda fark hesaplanmaz.
    /// </summary>
    private ImportNormalizedCustomer WithBalanceDifference(ImportNormalizedCustomer normalized, List<ImportIssue> issues, Guid clientId)
    {
        if (_input.Existing.ClientBalances is not { } balances)
            return WithoutBalance(normalized, issues);

        var stripped = normalized with { OpeningBalance = null, BalanceDate = null };
        if (issues.Any(i => i.Code == ImportRules.AmountInvalid.Code && i.Field == "AcikBakiye"))
            return stripped;

        var current = balances.GetValueOrDefault(clientId);
        var file = normalized.OpeningBalance ?? 0m;
        if (file == current)
            return stripped;

        issues.Add(ImportRules.BalanceDifference.At(
            "AcikBakiye",
            $"Dosyadaki bakiye {Money(file)}, Vetinity'de {Money(current)}; fark {Money(file - current)}. Uygularken farkı devir olarak açabilir ya da atlayabilirsiniz."));
        return stripped with { BalanceDate = normalized.BalanceDate, ExistingBalance = current, BalanceDifference = file - current };
    }

    private static string Money(decimal amount) => amount.ToString("N2", TurkishCulture) + " TL";

    private static readonly System.Globalization.CultureInfo TurkishCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Kaynak kimliğiyle bağlı mevcut müşteri (ADR-051); bağ yoksa ya da hedefi okunmadıysa null.</summary>
    private ImportExistingClient? FindLinkedClient(string? reference)
        => reference is not null
           && _input.Existing.ClientLinks.TryGetValue(reference, out var clientId)
           && _dbClientsById.TryGetValue(clientId, out var client)
            ? client
            : null;

    private static ImportRowResult Complete(CustomerNode node, ImportRowResult result)
    {
        node.Status = result.Status;
        if (result.Status == ImportRowValidationStatus.Error)
        {
            node.Owner = null;
            node.Reason = FirstError(result);
        }

        return result;
    }

    private CustomerNode? FindFileCustomer(string nameKey, string? phone, string? email)
    {
        if (phone is not null && _customerByNamePhone.TryGetValue((nameKey, phone), out var byPhone))
            return byPhone;
        if (email is not null && _customerByNameEmail.TryGetValue((nameKey, email), out var byEmail))
            return byEmail;
        return null;
    }

    private ImportExistingClient? FindExistingClient(string nameKey, string? phone, string? email)
    {
        if (phone is not null && _dbClientByNamePhone.TryGetValue((nameKey, phone), out var byPhone))
            return byPhone;
        if (email is not null && _dbClientByNameEmail.TryGetValue((nameKey, email), out var byEmail))
            return byEmail;
        return null;
    }

    private void RegisterFileCustomer(CustomerNode node, string nameKey, string? phone, string? email)
    {
        if (phone is not null)
        {
            _customerByNamePhone.TryAdd((nameKey, phone), node);
            if (!_fileNamesByPhone.TryGetValue(phone, out var names))
                _fileNamesByPhone[phone] = names = new HashSet<string>(StringComparer.Ordinal);
            names.Add(nameKey);
        }

        if (email is not null)
            _customerByNameEmail.TryAdd((nameKey, email), node);

        if (!_customerByName.TryGetValue(nameKey, out var sameName))
            _customerByName[nameKey] = sameName = new List<CustomerNode>();
        sameName.Add(node);
    }

    /// <summary>Aynı telefon başka adlı bir müşteride (dosyada veya kiracıda) var mı.</summary>
    private bool IsPhoneShared(string nameKey, string phone)
        => (_fileNamesByPhone.TryGetValue(phone, out var fileNames) && fileNames.Any(n => n != nameKey))
           || (_dbClientsByPhone.TryGetValue(phone, out var dbClients) && dbClients.Any(c => NameKey(c.FullName) != nameKey));
}
