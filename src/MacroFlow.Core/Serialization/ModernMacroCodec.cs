using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MacroFlow.Core.Models;

namespace MacroFlow.Core.Serialization;

/// <summary>
/// 现代宏格式 (.mflow.json) 编解码。全部在内存流中完成，不触碰磁盘。
/// </summary>
public static class ModernMacroCodec
{
    public const string FileExtension = ".mflow.json";

    private static readonly JsonSerializerOptions CompactOptions = CreateOptions(false);
    private static readonly JsonSerializerOptions IndentedOptions = CreateOptions(true);

    public static JsonSerializerOptions CreateOptions(bool indented = false)
    {
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
    }

    public static byte[] Serialize(MacroRecording recording, bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return JsonSerializer.SerializeToUtf8Bytes(recording, indented ? IndentedOptions : CompactOptions);
    }

    public static string SerializeToString(MacroRecording recording, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return JsonSerializer.Serialize(recording, indented ? IndentedOptions : CompactOptions);
    }

    public static MacroRecording Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length == 0)
        {
            throw new InvalidDataException("宏数据为空。");
        }

        try
        {
            var recording = JsonSerializer.Deserialize<MacroRecording>(utf8Json, CompactOptions);
            return Normalize(recording ?? throw new InvalidDataException("宏 JSON 内容为空。"));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("宏 JSON 格式无效：" + ex.Message, ex);
        }
    }

    public static MacroRecording Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("宏数据为空。");
        }

        try
        {
            var recording = JsonSerializer.Deserialize<MacroRecording>(json, CompactOptions);
            return Normalize(recording ?? throw new InvalidDataException("宏 JSON 内容为空。"));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("宏 JSON 格式无效：" + ex.Message, ex);
        }
    }

    private static MacroRecording Normalize(MacroRecording recording)
    {
        var events = recording.Events is null
            ? Array.Empty<MacroEvent>()
            : recording.Events.Where(e => e is not null).ToArray();

        var name = string.IsNullOrWhiteSpace(recording.Name) ? "宏" : recording.Name.Trim();
        var screenWidth = recording.ScreenWidth > 0 ? recording.ScreenWidth : 1920;
        var screenHeight = recording.ScreenHeight > 0 ? recording.ScreenHeight : 1080;

        return recording with
        {
            Name = name,
            ScreenWidth = screenWidth,
            ScreenHeight = screenHeight,
            Events = Array.AsReadOnly(events)
        };
    }
}
