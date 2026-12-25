using Backend.Veteriner.Application.Common.Auditing;
using Serilog.Core;
using Serilog.Events;

namespace Backend.Veteriner.Api.Observability;

/// <summary>
/// İstek yolu taşıyan log özelliklerinde (<c>RequestPath</c>: istek logu ve ASP.NET kapsamı; <c>Path</c>: istisna logu) gizli yol
/// parçasını maskeler. Kök logger zenginleştiricisidir; kapsam özellikleri eklendikten sonra çalışır.
/// </summary>
public sealed class SecretRoutePathEnricher : ILogEventEnricher
{
    private static readonly string[] PathProperties = ["RequestPath", "Path"];

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var name in PathProperties)
        {
            if (!logEvent.Properties.TryGetValue(name, out var value) || value is not ScalarValue { Value: { } raw })
                continue;

            var path = raw.ToString();
            var masked = SecretRoutePath.Mask(path);
            if (!string.Equals(path, masked, StringComparison.Ordinal))
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, new ScalarValue(masked)));
        }
    }
}
