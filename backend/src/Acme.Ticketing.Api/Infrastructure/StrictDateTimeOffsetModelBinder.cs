using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// Query-string binding for <see cref="DateTimeOffset"/> with the same rules as the JSON converter
/// (research R5). Note that a <c>+</c> in a query string must be sent as <c>%2B</c>.
/// </summary>
public sealed class StrictDateTimeOffsetModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        ArgumentNullException.ThrowIfNull(bindingContext);

        var result = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (result == ValueProviderResult.None)
        {
            return Task.CompletedTask;
        }

        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, result);
        var text = result.FirstValue;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.CompletedTask;
        }

        if (StrictTimestamp.TryParse(text, out var value))
        {
            bindingContext.Result = ModelBindingResult.Success(value);
        }
        else
        {
            bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, StrictTimestamp.ErrorMessage);
            bindingContext.Result = ModelBindingResult.Failed();
        }

        return Task.CompletedTask;
    }
}

public sealed class StrictDateTimeOffsetModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var type = Nullable.GetUnderlyingType(context.Metadata.ModelType) ?? context.Metadata.ModelType;
        return type == typeof(DateTimeOffset) && context.BindingInfo.BindingSource != BindingSource.Body
            ? new StrictDateTimeOffsetModelBinder()
            : null;
    }
}
