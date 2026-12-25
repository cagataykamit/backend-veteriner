using AwesomeAssertions;
using Backend.Veteriner.Api.Observability;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Backend.IntegrationTests.Middleware;

/// <summary>Davet anahtarı uygulama loguna yazılmaz; anahtar taşımayan yollar olduğu gibi kalır.</summary>
public sealed class SecretRoutePathEnricherTests
{
    [Theory]
    [InlineData("/api/portal/v1/invites/ham-anahtar", "/api/portal/v1/invites/***")]
    [InlineData("/api/v1/public/invites/ham-anahtar/signup-and-accept", "/api/v1/public/invites/***/signup-and-accept")]
    [InlineData("/api/v1/tenants/1/invites/42/cancel", "/api/v1/tenants/1/invites/42/cancel")]
    public void Request_Path_Should_Be_Logged_Without_Invite_Token(string path, string expected)
    {
        var sink = new CollectingSink();
        using var root = new LoggerConfiguration().Enrich.With<SecretRoutePathEnricher>().WriteTo.Sink(sink).CreateLogger();

        root.Information("HTTP {RequestMethod} {RequestPath}", "GET", path);
        root.ForContext("RequestPath", path).Information("Kapsamdan gelen yol");
        root.Information("Path={Path}", path);

        sink.Events.Select(e => e.Properties.GetValueOrDefault("RequestPath") ?? e.Properties["Path"])
            .Should().AllSatisfy(v => ((ScalarValue)v).Value.Should().Be(expected));
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
