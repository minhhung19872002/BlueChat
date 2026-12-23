using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace BlueChat.Api.Web;

/// <summary>
/// Times in an address become UTC whatever offset they carry, and one without an offset ("2026-12-01") is UTC, not the server's own zone:
/// the database refuses any other offset (BUG-166).
/// </summary>
public sealed class UtcQueryTimeBinder : IModelBinder, IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context) => context.Metadata.UnderlyingOrModelType == typeof(DateTimeOffset) ? this : null;

    public Task BindModelAsync(ModelBindingContext context)
    {
        var given = context.ValueProvider.GetValue(context.ModelName);
        if (given == ValueProviderResult.None)
        {
            return Task.CompletedTask;
        }

        context.ModelState.SetModelValue(context.ModelName, given);
        if (string.IsNullOrWhiteSpace(given.FirstValue) && context.ModelMetadata.IsReferenceOrNullableType)
        {
            context.Result = ModelBindingResult.Success(null);
        }
        else if (DateTimeOffset.TryParse(given.FirstValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
        {
            context.Result = ModelBindingResult.Success(time);
        }
        else
        {
            context.ModelState.TryAddModelError(context.ModelName, "Not a time.");
        }

        return Task.CompletedTask;
    }
}
