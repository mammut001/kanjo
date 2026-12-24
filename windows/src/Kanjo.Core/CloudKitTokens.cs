using System.Runtime.InteropServices;
using System.Text;

namespace Kanjo.Core;

/// <summary>
/// CloudKit 的 API token：Apple 开发者团队在 CloudKit Console 里建的，不进代码库。
/// 读环境变量 <c>KANJO_CLOUDKIT_API_TOKEN</c>，其次 <c>%APPDATA%\Kanjo\cloudkit-api-token</c>。
/// 两处都没有时什么都不发，也不提供登录。
/// </summary>
public static class CloudKitApiToken
{
    public const string EnvironmentVariable = "KANJO_CLOUDKIT_API_TOKEN";
    public const string FileName = "cloudkit-api-token";

    public static string? Load(Func<string, string?>? environment = null, string? directory = null)
    {
        var env = environment ?? Environment.GetEnvironmentVariable;
        if (env(EnvironmentVariable)?.Trim() is { Length: > 0 } value) return value;
        var path = Path.Combine(directory ?? AppSettings.DefaultDirectory(), FileName);
        try
        {
            return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } text ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>登录后拿到的 web auth token 的存储。它一次一换，每个响应都要存一次。</summary>
public interface ICloudKitTokenStorage
{
    string? LoadToken();

    bool SaveToken(string token);

    bool DeleteToken();
}

/// <summary>内存实现：测试和非 Windows 开发运行用。</summary>
public sealed class InMemoryCloudKitTokenStorage(string? initialToken = null) : ICloudKitTokenStorage
{
    private readonly object _lock = new();
    private string? _token = initialToken;

    public string? LoadToken()
    {
        lock (_lock) return _token;
    }

    public bool SaveToken(string token)
    {
        lock (_lock) _token = token;
        return true;
    }

    public bool DeleteToken()
    {
        lock (_lock) _token = null;
        return true;
    }
}

/// <summary>
/// 用 DPAPI（只有当前 Windows 用户解得开）加密后存成一个本机文件。
/// 不用凭据管理器：它单条最多 2560 字节，而令牌多长由 Apple 决定。
/// 放在 <c>%LOCALAPPDATA%</c>：单次令牌不能跟着漫游配置在两台电脑间共用。
/// </summary>
public sealed class DpapiCloudKitTokenStorage : ICloudKitTokenStorage
{
    public const string FileName = "cloudkit-web-auth-token";

    private const int CryptProtectUiForbidden = 0x1;

    private readonly InMemoryCloudKitTokenStorage _fallback = new();

    public string FilePath { get; }

    public DpapiCloudKitTokenStorage(string? directory = null) => FilePath =
        Path.Combine(directory ?? Path.Combine(AppPaths.LocalAppData(), AppPaths.CliDirectoryName), FileName);

    public string? LoadToken()
    {
        if (!OperatingSystem.IsWindows()) return _fallback.LoadToken();
        try
        {
            if (!File.Exists(FilePath)) return null;
            var plain = Transform(Convert.FromBase64String(File.ReadAllText(FilePath)), protect: false);
            return plain is null ? null : Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    public bool SaveToken(string token)
    {
        if (!OperatingSystem.IsWindows()) return _fallback.SaveToken(token);
        try
        {
            if (Transform(Encoding.UTF8.GetBytes(token), protect: true) is not { } sealedBytes) return false;
            AtomicFile.WriteAllText(FilePath, Convert.ToBase64String(sealedBytes));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool DeleteToken()
    {
        if (!OperatingSystem.IsWindows()) return _fallback.DeleteToken();
        try
        {
            File.Delete(FilePath);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static byte[]? Transform(byte[] input, bool protect)
    {
        var pinned = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            var source = new DataBlob { Length = input.Length, Data = pinned.AddrOfPinnedObject() };
            var target = default(DataBlob);
            var ok = protect
                ? CryptProtectData(ref source, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, ref target)
                : CryptUnprotectData(ref source, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, ref target);
            if (!ok) return null;
            try
            {
                var output = new byte[target.Length];
                Marshal.Copy(target.Data, output, 0, output.Length);
                return output;
            }
            finally
            {
                LocalFree(target.Data);
            }
        }
        finally
        {
            pinned.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref DataBlob output);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
