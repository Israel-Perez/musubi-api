using System.Diagnostics;
using Microsoft.Extensions.Options;
using Musubi.Api.Platform.Observability;
using OpenTelemetry.Trace;

namespace UnitTest.Platform;

/// <summary>
/// 02-06 (SCRUM-131): el muestreo de las trazas. Apagado no guarda nada; encendido guarda una fraccion por
/// <c>TraceId</c> (la misma decision para todos los spans de una peticion) y la fraccion se acota a [0, 1].
/// </summary>
public sealed class TracingTests
{
    private static SamplingDecision Decide(TracingOptions options, ActivityTraceId traceId) =>
        new MusubiSampler(new StaticMonitor(options))
            .ShouldSample(new SamplingParameters(default, traceId, "GET api/v1/ping", ActivityKind.Server))
            .Decision;

    [Fact]
    public void Defaults_AreOff_AndTenPercent()
    {
        var options = new TracingOptions();

        Assert.False(options.Enabled);
        Assert.Equal(0.1, options.SampleRatio);
        Assert.Equal("Observability:Tracing", TracingOptions.Section);
    }

    [Fact]
    public void Disabled_DropsEverything_EvenWithFullRatio()
    {
        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(SamplingDecision.Drop, Decide(new TracingOptions { Enabled = false, SampleRatio = 1 }, ActivityTraceId.CreateRandom()));
        }
    }

    [Fact]
    public void Enabled_FullRatio_KeepsEverything_AndZeroKeepsNothing()
    {
        for (var i = 0; i < 50; i++)
        {
            var traceId = ActivityTraceId.CreateRandom();
            Assert.Equal(SamplingDecision.RecordAndSample, Decide(new TracingOptions { Enabled = true, SampleRatio = 1 }, traceId));
            Assert.Equal(SamplingDecision.Drop, Decide(new TracingOptions { Enabled = true, SampleRatio = 0 }, traceId));
        }
    }

    [Fact]
    public void Ratio_OutOfRange_IsClamped()
    {
        var traceId = ActivityTraceId.CreateRandom();

        Assert.Equal(SamplingDecision.RecordAndSample, Decide(new TracingOptions { Enabled = true, SampleRatio = 7 }, traceId));
        Assert.Equal(SamplingDecision.Drop, Decide(new TracingOptions { Enabled = true, SampleRatio = -1 }, traceId));
    }

    [Fact]
    public void SameTraceId_SameDecision_SoARequestIsKeptWhole()
    {
        var options = new TracingOptions { Enabled = true, SampleRatio = 0.5 };
        for (var i = 0; i < 50; i++)
        {
            var traceId = ActivityTraceId.CreateRandom();
            Assert.Equal(Decide(options, traceId), Decide(options, traceId));
        }
    }

    [Fact]
    public void HalfRatio_KeepsRoughlyHalf()
    {
        var options = new TracingOptions { Enabled = true, SampleRatio = 0.5 };
        var kept = Enumerable.Range(0, 2000).Count(_ => Decide(options, ActivityTraceId.CreateRandom()) == SamplingDecision.RecordAndSample);

        Assert.InRange(kept, 800, 1200);
    }

    private sealed class StaticMonitor(TracingOptions value) : IOptionsMonitor<TracingOptions>
    {
        public TracingOptions CurrentValue => value;

        public TracingOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<TracingOptions, string?> listener) => null;
    }
}
