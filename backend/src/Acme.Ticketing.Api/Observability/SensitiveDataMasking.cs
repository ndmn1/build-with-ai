using System.Reflection;
using Acme.Ticketing.Api.Options;
using Serilog.Core;
using Serilog.Events;

namespace Acme.Ticketing.Api.Observability;

/// <summary>
/// Destructures any object that has a sensitive-named property, writing that property as <c>***</c>
/// (SEC-05, research R12). Other properties are destructured normally, so nested objects are checked too.
/// </summary>
public sealed class SensitiveDataDestructuringPolicy(LoggingMaskOptions options) : IDestructuringPolicy
{
    public bool TryDestructure(object value, ILogEventPropertyValueFactory propertyValueFactory, out LogEventPropertyValue result)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(propertyValueFactory);
        result = null!;

        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || value is string or decimal or DateTime or DateTimeOffset or TimeSpan or Guid or Uri
            || value is System.Collections.IEnumerable)
        {
            return false;
        }

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .ToList();
        if (!properties.Any(p => options.IsSensitive(p.Name)))
        {
            return false;
        }

        var logProperties = new List<LogEventProperty>(properties.Count);
        foreach (var property in properties)
        {
            LogEventPropertyValue propertyValue;
            if (options.IsSensitive(property.Name))
            {
                propertyValue = new ScalarValue(LoggingMaskOptions.Mask);
            }
            else
            {
                object? raw;
                try
                {
                    raw = property.GetValue(value);
                }
                catch (TargetInvocationException ex)
                {
                    raw = $"The property accessor threw an exception: {ex.InnerException?.GetType().Name}";
                }

                propertyValue = propertyValueFactory.CreatePropertyValue(raw, destructureObjects: true);
            }

            logProperties.Add(new LogEventProperty(property.Name, propertyValue));
        }

        result = new StructureValue(logProperties, type.Name);
        return true;
    }
}

/// <summary>
/// Masks sensitive-named properties on every log event, at the top level and inside structures and
/// dictionaries that were captured without the destructuring policy. Added last, after all other enrichers.
/// </summary>
public sealed class SensitivePropertyMaskingEnricher(LoggingMaskOptions options) : ILogEventEnricher
{
    private static readonly ScalarValue Masked = new(LoggingMaskOptions.Mask);

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        foreach (var (name, value) in logEvent.Properties.ToList())
        {
            var masked = options.IsSensitive(name) ? Masked : MaskNested(value);
            if (!ReferenceEquals(masked, value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, masked));
            }
        }
    }

    private LogEventPropertyValue MaskNested(LogEventPropertyValue value) => value switch
    {
        StructureValue structure => MaskStructure(structure),
        DictionaryValue dictionary => MaskDictionary(dictionary),
        SequenceValue sequence => MaskSequence(sequence),
        _ => value,
    };

    private StructureValue MaskStructure(StructureValue structure)
    {
        var changed = false;
        var properties = new List<LogEventProperty>(structure.Properties.Count);
        foreach (var property in structure.Properties)
        {
            var masked = options.IsSensitive(property.Name) ? Masked : MaskNested(property.Value);
            changed |= !ReferenceEquals(masked, property.Value);
            properties.Add(new LogEventProperty(property.Name, masked));
        }

        return changed ? new StructureValue(properties, structure.TypeTag) : structure;
    }

    private DictionaryValue MaskDictionary(DictionaryValue dictionary)
    {
        var changed = false;
        var elements = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>(dictionary.Elements.Count);
        foreach (var (key, element) in dictionary.Elements)
        {
            var masked = key.Value is string name && options.IsSensitive(name) ? Masked : MaskNested(element);
            changed |= !ReferenceEquals(masked, element);
            elements.Add(new KeyValuePair<ScalarValue, LogEventPropertyValue>(key, masked));
        }

        return changed ? new DictionaryValue(elements) : dictionary;
    }

    private SequenceValue MaskSequence(SequenceValue sequence)
    {
        var changed = false;
        var elements = new List<LogEventPropertyValue>(sequence.Elements.Count);
        foreach (var element in sequence.Elements)
        {
            var masked = MaskNested(element);
            changed |= !ReferenceEquals(masked, element);
            elements.Add(masked);
        }

        return changed ? new SequenceValue(elements) : sequence;
    }
}
