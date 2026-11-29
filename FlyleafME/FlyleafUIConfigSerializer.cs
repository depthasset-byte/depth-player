using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flyleaf.Controls.WPF;

/// <summary>Versioned UI preferences. The application owns file access and error handling.</summary>
public static class FlyleafUIConfigSerializer
{
    const int CurrentVersion = 1;
    static readonly JsonSerializerOptions options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static string Serialize(FlyleafUIConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(new Document { SchemaVersion = CurrentVersion, UIConfig = config }, options);
    }

    public static FlyleafUIConfig Deserialize(string json)
    {
        var document = JsonSerializer.Deserialize<Document>(json, options)
            ?? throw new JsonException("UI 설정은 객체여야 합니다.");
        if (document.SchemaVersion != CurrentVersion)
            throw new JsonException($"지원하지 않는 UI 설정 버전입니다: {document.SchemaVersion}.");
        return document.UIConfig ?? throw new JsonException("UIConfig 항목이 필요합니다.");
    }

    public sealed class Document
    {
        public int SchemaVersion { get; set; }
        public FlyleafUIConfig? UIConfig { get; set; }
    }
}
