using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.Common;

internal static class Snapshots
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
