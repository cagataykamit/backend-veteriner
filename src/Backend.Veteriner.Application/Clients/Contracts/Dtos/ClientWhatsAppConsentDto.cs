using System.Text.Json.Serialization;
using Backend.Veteriner.Domain.Clients;

namespace Backend.Veteriner.Application.Clients.Contracts.Dtos;

/// <summary>WhatsApp'tan hatırlatma izni (ADR-057 K7) ve son değişikliği.</summary>
/// <param name="Allowed">true ise WhatsApp hatırlatması gidebilir ("Hatırlatma istemiyor" yine önce gelir).</param>
/// <param name="ChangedByUserId">Değiştiren personel; portal ve yanıtla değişince null.</param>
/// <param name="ChangedByName">Değiştiren personelin görünen adı (bulunamazsa null).</param>
/// <param name="Source">Son değişikliğin kaynağı; hiç değişmediyse null.</param>
public sealed record ClientWhatsAppConsentDto(
    bool Allowed,
    DateTime? ChangedAtUtc,
    Guid? ChangedByUserId,
    string? ChangedByName,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] WhatsAppConsentSource? Source);
