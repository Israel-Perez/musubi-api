using System;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Musubi.Api.Platform.Observability;

/// <summary>Trazas distribuidas (02-06, SCRUM-131). Seccion <c>Observability:Tracing</c>.</summary>
internal sealed class TracingOptions
{
    /// <summary>Seccion de configuracion.</summary>
    public const string Section = "Observability:Tracing";

    /// <summary>Si se muestrean trazas. Apagado por defecto (Development y pruebas); en la nube lo enciende user-data.</summary>
    public bool Enabled { get; set; }

    /// <summary>Fraccion de peticiones que se trazan, de 0 a 1 (10 % por defecto: X-Ray cobra por traza).</summary>
    public double SampleRatio { get; set; } = 0.1;
}

/// <summary>
/// Decide que trazas se guardan. Apagado: ninguna. Encendido: una fraccion por <c>TraceId</c>, asi todos los spans
/// de una misma peticion (la peticion y sus llamadas salientes) se guardan o se descartan juntos. Lee las opciones en
/// cada decision: la configuracion de las pruebas llega despues del registro.
/// </summary>
internal sealed class MusubiSampler(IOptionsMonitor<TracingOptions> options) : Sampler
{
    /// <inheritdoc />
    public override SamplingResult ShouldSample(in SamplingParameters samplingParameters)
    {
        var current = options.CurrentValue;
        if (!current.Enabled)
        {
            return new SamplingResult(SamplingDecision.Drop);
        }

        var ratio = Math.Clamp(current.SampleRatio, 0, 1);
        return new TraceIdRatioBasedSampler(ratio).ShouldSample(samplingParameters);
    }
}

/// <summary>Registro de OpenTelemetry.</summary>
internal static class TracingExtensions
{
    /// <summary>Nombre del servicio en X-Ray.</summary>
    public const string ServiceName = "musubi-api";

    /// <summary>Etiqueta del span con el <c>traceId</c> del <c>problem+json</c> (el <c>TraceIdentifier</c> de la peticion).</summary>
    public const string RequestIdTag = "musubi.request_id";

    /// <summary>
    /// Spans de cada peticion HTTP (sin <c>/health</c>) y de las llamadas salientes (Gemini, FCM y AWS), exportados por
    /// OTLP al colector local (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>; en la nube, el contenedor ADOT que los manda a
    /// X-Ray). Sin cuerpos, encabezados ni valores de la query (OpenTelemetry los redacta); el <c>TraceId</c> es el
    /// de los logs, y el <c>traceId</c> del <c>problem+json</c> (02-03) va en la etiqueta <see cref="RequestIdTag"/>. Si el colector no responde, la API sigue igual.
    /// </summary>
    /// <param name="builder">El builder de la aplicacion.</param>
    public static void AddMusubiTracing(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddOptions<TracingOptions>().BindConfiguration(TracingOptions.Section);
        builder.Services.AddSingleton<MusubiSampler>();

        var version = typeof(TracingExtensions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(ServiceName, serviceVersion: version))
            .WithTracing(tracing => tracing
                .SetSampler<MusubiSampler>()
                .AddAspNetCoreInstrumentation(aspnet =>
                {
                    aspnet.Filter = context => !context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);
                    // El traceId del problem+json (TraceIdentifier) lleva de la queja de un error a su traza.
                    aspnet.EnrichWithHttpRequest = (activity, request) => activity.SetTag(RequestIdTag, request.HttpContext.TraceIdentifier);
                })
                .AddHttpClientInstrumentation()
                .AddOtlpExporter());
    }
}
