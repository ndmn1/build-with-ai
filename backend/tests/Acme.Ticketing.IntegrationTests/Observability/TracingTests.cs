using System.Diagnostics;
using System.Reflection;
using Acme.Ticketing.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

namespace Acme.Ticketing.IntegrationTests.Observability;

/// <summary>US6-6, OBS-05, FR-050: one trace with the HTTP server span and a child database span.</summary>
public sealed class TracingTests
{
    [Fact]
    public async Task A_get_by_id_produces_a_server_span_with_a_child_database_span()
    {
        var exported = new List<Activity>();
        await using var factory = new ApiFactory(new ApiFactoryOptions
        {
            ConfigureServices = services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(exported)),
        });
        using var client = factory.CreateClient(TestTokens.DefaultAdmin());
        await factory.ResetDatabaseAsync();
        var id = await TestData.InsertEventAsync(factory.ConnectionString);
        lock (exported)
        {
            exported.Clear();
        }

        (await client.GetAsync($"/api/v1/events/{id}")).EnsureSuccessStatusCode();

        Activity? server = null;
        Activity? database = null;
        var deadline = Stopwatch.StartNew();
        while ((server is null || database is null) && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(50);
            var snapshot = Snapshot(exported);

            server = snapshot.FirstOrDefault(a => a.Kind == ActivityKind.Server && a.GetTagItem("url.path")?.ToString() == $"/api/v1/events/{id}");
            database = server is null ? null : snapshot.FirstOrDefault(a => a.Source.Name == "Npgsql" && a.ParentSpanId == server.SpanId);
        }

        string Describe()
        {
            {
                return string.Join(Environment.NewLine, Snapshot(exported).Select(a => $"{a.Source.Name} | {a.DisplayName} | {a.Kind} | span {a.SpanId} parent {a.ParentSpanId} | {a.GetTagItem("url.path")}"));
            }
        }

        server.ShouldNotBeNull("no ASP.NET Core server span was exported: " + Describe());
        database.ShouldNotBeNull("no Npgsql span was exported as a child of the server span: " + Describe());
        database.TraceId.ShouldBe(server.TraceId);
        database.Kind.ShouldBe(ActivityKind.Client);
    }

    // The exporter adds to the list from other threads without our lock, so a copy is retried when it races an add.
    private static Activity[] Snapshot(List<Activity> exported)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return [.. exported];
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException && attempt < 20)
            {
                Thread.Sleep(1);
            }
        }
    }

    [Fact]
    public async Task No_otlp_exporter_is_registered_without_an_endpoint()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions());
        factory.CreateClient().Dispose();

        ExporterTypeNames(factory).ShouldNotContain(name => name.Contains("OtlpTraceExporter", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_otlp_exporter_is_registered_when_an_endpoint_is_set()
    {
        await using var factory = new ApiFactory(new ApiFactoryOptions
        {
            Settings = new Dictionary<string, string?> { ["OpenTelemetry:OtlpEndpoint"] = "http://localhost:4317" },
        });
        factory.CreateClient().Dispose();

        ExporterTypeNames(factory).ShouldContain(name => name.Contains("OtlpTraceExporter", StringComparison.Ordinal));
    }

    // A collection inside the provider can change while it is walked (a background thread adds to it), so it is copied, retrying on a race.
    private static object[] CopyOf(System.Collections.IEnumerable items)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return [.. items.Cast<object>()];
            }
            catch (InvalidOperationException) when (attempt < 20)
            {
                Thread.Sleep(1);
            }
        }
    }

    /// <summary>Type names reachable from the tracer provider's fields (its processor and exporter chain).</summary>
    private static HashSet<string> ExporterTypeNames(ApiFactory factory)
    {
        var provider = factory.Services.GetRequiredService<TracerProvider>();
        var names = new HashSet<string>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Walk(provider, depth: 0);
        return names;

        void Walk(object? value, int depth)
        {
            if (value is null || depth > 6 || value is string || value.GetType().IsPrimitive || !visited.Add(value))
            {
                return;
            }

            names.Add(value.GetType().FullName ?? value.GetType().Name);
            if (value is System.Collections.IEnumerable items and not System.Collections.IDictionary)
            {
                foreach (var item in CopyOf(items))
                {
                    Walk(item, depth + 1);
                }

                return;
            }

            for (var type = value.GetType(); type is not null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsValueType || field.FieldType.IsGenericType)
                    {
                        Walk(field.GetValue(value), depth + 1);
                    }
                }
            }
        }
    }
}
