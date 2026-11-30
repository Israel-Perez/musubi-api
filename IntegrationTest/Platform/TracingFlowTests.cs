using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Musubi.Api.Platform.Observability;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace IntegrationTest.Platform;

/// <summary>
/// Exportador en memoria que agrega bajo el <c>lock</c> de la coleccion. El de OpenTelemetry agrega sin lock y una
/// prueba que la recorre mientras otra peticion termina falla con "Collection was modified".
/// </summary>
internal sealed class LockedListExporter(Collection<Activity> exported) : BaseExporter<Activity>
{
    public override ExportResult Export(in Batch<Activity> batch)
    {
        lock (exported)
        {
            foreach (var activity in batch)
            {
                exported.Add(activity);
            }
        }

        return ExportResult.Success;
    }
}

/// <summary>Fabrica con las trazas encendidas (100 %) y un exportador en memoria en lugar del OTLP.</summary>
public sealed class TracingApiFactory : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
{
    public Collection<Activity> Exported { get; } = [];

    public bool Enabled { get; init; } = true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["UseInMemoryDatabase"] = "true",
            ["Firebase:Provider"] = "InMemory",
            ["GenAi:Provider"] = "InMemory",
            ["Observability:Tracing:Enabled"] = Enabled ? "true" : "false",
            ["Observability:Tracing:SampleRatio"] = "1",
        }));
        builder.ConfigureTestServices(services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(new SimpleActivityExportProcessor(new LockedListExporter(Exported)))));
    }
}

/// <summary>Las trazas apagadas (como en Development y en las pruebas): nada se exporta.</summary>
public sealed class DisabledTracingApiFactory : IDisposable
{
    public TracingApiFactory Factory { get; } = new() { Enabled = false };

    public void Dispose() => Factory.Dispose();
}

/// <summary>
/// 02-06 (SCRUM-131): trazas distribuidas. Cada peticion deja un span de servidor con su ruta y el <c>traceId</c> del
/// <c>problem+json</c>; los health checks del balanceador no; y apagadas no exportan nada.
/// </summary>
public sealed class TracingFlowTests(TracingApiFactory factory) : IClassFixture<TracingApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<List<Activity>> ServerSpansAsync(Func<Activity, bool> match)
    {
        // El span se exporta al terminar la peticion, que puede ser justo despues de la respuesta.
        for (var i = 0; i < 50; i++)
        {
            lock (factory.Exported)
            {
                var found = factory.Exported.Where(a => a.Kind == ActivityKind.Server && match(a)).ToList();
                if (found.Count > 0)
                {
                    return found;
                }
            }

            await Task.Delay(100, Ct).ConfigureAwait(false);
        }

        return [];
    }

    [Fact]
    public async Task ARequest_LeavesAServerSpan_WithItsRoute()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/api/v1/ping", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Otras pruebas de la clase tambien llaman a /ping: basta con que todos sus spans esten completos.
        var spans = await ServerSpansAsync(a => (a.GetTagItem("url.path") as string) == "/api/v1/ping");
        Assert.NotEmpty(spans);
        var span = spans[0];
        Assert.Contains("ping", span.GetTagItem("http.route") as string, StringComparison.Ordinal);
        Assert.Equal(200, Convert.ToInt32(span.GetTagItem("http.response.status_code"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotEqual(default, span.TraceId);
    }

    [Fact]
    public async Task AnError_CarriesTheProblemTraceId_SoAComplaintLeadsToItsTrace()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/api/v1/products/no-es-un-id-" + Guid.NewGuid().ToString("N"), UriKind.Relative), Ct);

        Assert.False(response.IsSuccessStatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var traceId = problem.RootElement.GetProperty("traceId").GetString();
        var span = Assert.Single(await ServerSpansAsync(a => (a.GetTagItem(TracingExtensions.RequestIdTag) as string) == traceId));
        Assert.Equal((int)response.StatusCode, Convert.ToInt32(span.GetTagItem("http.response.status_code"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task HealthChecks_AreNotTraced()
    {
        using var client = factory.CreateClient();

        await client.GetAsync(new Uri("/health", UriKind.Relative), Ct);
        await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);
        await client.GetAsync(new Uri("/api/v1/ping", UriKind.Relative), Ct);
        await ServerSpansAsync(a => (a.GetTagItem("url.path") as string) == "/api/v1/ping");

        lock (factory.Exported)
        {
            Assert.DoesNotContain(factory.Exported, a => (a.GetTagItem("url.path") as string)?.StartsWith("/health", StringComparison.Ordinal) == true);
        }
    }
}

/// <summary>Apagadas (por defecto en Development y en las pruebas): ningun span sale.</summary>
public sealed class DisabledTracingFlowTests(DisabledTracingApiFactory disabled) : IClassFixture<DisabledTracingApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Disabled_ExportsNothing()
    {
        using var client = disabled.Factory.CreateClient();

        await client.GetAsync(new Uri("/api/v1/ping", UriKind.Relative), Ct);
        await Task.Delay(500, Ct);

        lock (disabled.Factory.Exported)
        {
            Assert.Empty(disabled.Factory.Exported);
        }
    }
}
