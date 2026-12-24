using System.Text;

namespace Kanjo.Core;

internal static class AtomicFile
{
    /// <summary>
    /// 替换目标文件失败时（Windows 上目标被别的进程以不带 FILE_SHARE_DELETE 打开，会报共享冲突）的重试间隔。
    /// 总共不到 0.5 秒：保存可能在 UI 线程上调用。
    /// </summary>
    internal static readonly int[] ReplaceRetryDelaysMs = [25, 50, 100, 150];

    internal static void WriteAllText(string path, string content, Action<string, string>? write = null)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            (write ?? ((p, text) => File.WriteAllText(p, text, new UTF8Encoding(false))))(temporary, content);
            ReplaceWithRetry(temporary, fullPath);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>
    /// 原子替换，最后一次的异常照样抛出。目标被别的进程打开时，Windows 上 <c>File.Move</c> 抛的是
    /// <see cref="UnauthorizedAccessException"/>（拒绝访问），不是 <see cref="IOException"/>，两种都要重试。
    /// </summary>
    private static void ReplaceWithRetry(string temporary, string fullPath)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporary, fullPath, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < ReplaceRetryDelaysMs.Length)
            {
                Thread.Sleep(ReplaceRetryDelaysMs[attempt]);
            }
        }
    }
}
