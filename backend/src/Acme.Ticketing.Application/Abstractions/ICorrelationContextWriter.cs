namespace Acme.Ticketing.Application.Abstractions;

/// <summary>Sets the correlation ID of a scope outside an HTTP request, such as one item of a background job (research R80).</summary>
public interface ICorrelationContextWriter
{
    void Use(string correlationId);
}
