using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kanjo.Core;

/// <summary>
/// 手机快照在 CloudKit 里的记录（对应 Mac 的 <c>SnapshotRecord</c>）。
/// 名字必须一字不差：iOS 端按这些读，谁上传的取最新那份。
/// </summary>
public sealed record SnapshotRecord(
    string DeviceID,
    string DeviceName,
    DateTimeOffset GeneratedAt,
    int SchemaVersion,
    byte[] Payload)
{
    public const string ContainerIdentifier = "iCloud.com.lanshuagent.kanjo";
    public const string RecordType = "Snapshot";
    public const string LatestRecordName = "latest";

    public const string FieldDeviceName = "deviceName";
    public const string FieldGeneratedAt = "generatedAt";
    public const string FieldSchemaVersion = "schemaVersion";
    public const string FieldPayload = "payload";
}

/// <summary>快照内容的解压和去重指纹（对应 Mac 的 <c>SnapshotPayload</c>）。</summary>
public static class SnapshotPayload
{
    public static byte[] Decompress(byte[] gzip)
    {
        using var input = new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>去掉顶层 generated_at、键按序排好的 JSON；不是 JSON 对象时返回 null。</summary>
    public static byte[]? CanonicalData(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                Write(writer, document.RootElement, skip: "generated_at");
            }
            return stream.ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>内容指纹：只有导出时间不同的两份算同一份。只和本机上次的值比，不需要和 Mac 逐字节一致。</summary>
    public static string ContentHash(byte[] json, byte[] fallback) =>
        Convert.ToHexStringLower(SHA256.HashData(CanonicalData(json) ?? fallback));

    private static void Write(Utf8JsonWriter writer, JsonElement element, string? skip = null)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (property.Name == skip) continue;
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}

/// <summary>这台电脑在快照记录里的身份（对应 Mac 的 <c>SnapshotDevice</c>）。</summary>
public static class SnapshotDevice
{
    public static string DeviceID(AppSettings settings)
    {
        if (settings.GetString(SettingsKeys.CloudSyncDeviceID) is { Length: > 0 } existing) return existing;
        // Mac 的 UUID().uuidString 是大写带连字符。
        var generated = Guid.NewGuid().ToString("D").ToUpperInvariant();
        settings.Set(SettingsKeys.CloudSyncDeviceID, generated);
        return generated;
    }

    /// <summary>手机上显示的设备名。</summary>
    public static string DeviceName
    {
        get
        {
            try
            {
                if (Dns.GetHostName() is { Length: > 0 } host) return host;
            }
            catch (SocketException)
            {
                // 拿不到主机名就用 NetBIOS 名。
            }
            return Environment.MachineName;
        }
    }
}

/// <summary>
/// iCloud 账户识别码：CloudKit 用户记录名的 SHA-256 前 3 字节（6 位十六进制）。
/// 和 Mac 设置页、手机上的算法一致，用来核对是不是同一个账户；推不回原 ID。
/// </summary>
public static class ICloudAccountCode
{
    public static string Make(string userRecordName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(userRecordName)).AsSpan(0, 3));
}
