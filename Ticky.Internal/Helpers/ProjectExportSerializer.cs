using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Ticky.Base.Converters;
using Ticky.Base.DTOs.ProjectExport;

namespace Ticky.Internal.Helpers;

/// <summary>
/// Writes and reads <see cref="ProjectExportDTO"/> as the export's JSON, with the API's conventions (camelCase names,
/// enums by name, times in server time). Templates are indented, to be read and edited by hand; backups aren't, which
/// makes large ones far smaller.
/// </summary>
/// <remarks>
/// Activities are written as their entities, each with its <c>kind</c>, but only with <see cref="Activity.UserId"/>,
/// <see cref="AbstractDbEntity.CreatedAt"/> and the plain values its kind recorded (names, dates, ids). That is an
/// allow-list, so reading an untrusted file can't set anything else: not ids or navigations, which would lead into the
/// database, and never <see cref="Activity.LegacyText"/>, which is shown as HTML as it is.
/// </remarks>
public static class ProjectExportSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        // The same file whatever system the server runs on.
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // A null where the format has none (a list, a name) is an error rather than a hole the import trips over.
        RespectNullableAnnotations = true,
        // Hand-edited files may put an activity's kind after its other values.
        AllowOutOfOrderMetadataProperties = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false), new ServerTimeJsonConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RestrictActivityProperties } },
    };

    private static readonly JsonSerializerOptions CompactOptions = new(Options) { WriteIndented = false };

    public static Task SerializeAsync(Stream stream, ProjectExportDTO export) =>
        JsonSerializer.SerializeAsync(stream, export, export.Kind == ProjectExportKind.Template ? Options : CompactOptions);

    /// <summary>What tells an export from other files, whatever else its version of the format holds.</summary>
    public sealed record Header(JsonElement? Format, JsonElement? Version);

    /// <summary>Reads only the header, skipping the rest.</summary>
    /// <exception cref="JsonException">It isn't a JSON object.</exception>
    public static async Task<Header> ReadHeaderAsync(Stream stream) =>
        await JsonSerializer.DeserializeAsync<Header>(stream, Options) ?? throw new JsonException("it's empty.");

    /// <exception cref="JsonException">The JSON isn't a project export, e.g. a value of the wrong type.</exception>
    /// <exception cref="NotSupportedException">An activity without a known kind.</exception>
    public static async Task<ProjectExportDTO> DeserializeAsync(Stream stream) =>
        await JsonSerializer.DeserializeAsync<ProjectExportDTO>(stream, Options) ?? throw new JsonException("it's empty.");

    private static void RestrictActivityProperties(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object || !typeof(Activity).IsAssignableFrom(typeInfo.Type))
            return;

        for (var i = typeInfo.Properties.Count - 1; i >= 0; i--)
        {
            var property = typeInfo.Properties[i];
            var member = property.AttributeProvider as PropertyInfo;

            var keep = member?.DeclaringType == typeof(Activity) || member?.DeclaringType == typeof(AbstractDbEntity)
                ? member.Name is nameof(Activity.UserId) or nameof(AbstractDbEntity.CreatedAt)
                : property.Set is not null && IsPlainValue(property.PropertyType);

            if (!keep)
                typeInfo.Properties.RemoveAt(i);
        }
    }

    private static bool IsPlainValue(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        return type == typeof(string)
            || type == typeof(bool)
            || type == typeof(int)
            || type.IsEnum
            || type == typeof(DateTime)
            || type == typeof(TimeSpan);
    }
}
