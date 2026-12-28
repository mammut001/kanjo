namespace Kanjo.Core;

/// <summary>
/// 设置里的自定义 CLI 命令（Mac 的 <c>cliCommand</c>）。Mac 经 <c>/bin/zsh -l -c</c> 执行；
/// Windows 经 <c>cmd.exe /d /s /v:off /c</c>。导出以外的子命令和 Mac 一样从导出命令推导：
/// 替换最后一个独立的 <c>export</c>，前面的解释器 / 环境设置原样保留。
/// </summary>
public static class CustomCliCommand
{
    /// <summary>
    /// 设置值里真正需要经 shell 执行的命令。留空或等于默认命令时返回 null：
    /// 默认走内置 Python 直接起进程。
    /// </summary>
    public static string? Effective(string? configured)
    {
        var trimmed = configured?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return string.Equals(trimmed, DefaultPaths.DefaultCliCommand, StringComparison.Ordinal) ? null : trimmed;
    }

    /// <summary>
    /// 0.6.22 及以前的 Windows 版只保存命令框里的值，从不执行。升级后第一次启动把它挪到
    /// <see cref="SettingsKeys.CliCommandBeforeUpgrade"/>：没人确认过的旧命令不能突然开始经 cmd 执行。
    /// 只做一次，之后填的命令照常生效。
    /// </summary>
    public static void SetAsideStoredCommand(AppSettings settings)
    {
        if (settings.Bool(SettingsKeys.CliCommandMigrationDone, false)) return;
        var stored = settings.GetString(SettingsKeys.CliCommand);
        if (Effective(stored) is not null)
        {
            settings.Set(SettingsKeys.CliCommandBeforeUpgrade, stored);
            settings.Remove(SettingsKeys.CliCommand);
        }
        settings.Set(SettingsKeys.CliCommandMigrationDone, true);
    }

    /// <summary>
    /// `kanjo &lt;arguments&gt;` 对应的完整命令行。返回 null 表示这一条改用内置 Python
    /// （Mac：导出命令不以 export 结尾时，`config plans` 退回默认命令）。
    /// </summary>
    public static string? Line(string command, IReadOnlyList<string> arguments)
    {
        if (arguments is ["export"]) return command;
        // Mac：从自定义命令推导不出切换账号的命令时（没有 export），退回默认命令。
        if (arguments is ["agy-account", ..] && DiskCommand.LastExportToken(command) is null) return null;
        if (arguments is ["config", ..] && !ConfigCommand.EndsWithExport(command))
        {
            if (arguments is ["config", "plans", ..]) return null;
            throw DataSourceError.LaunchFailed(ConfigCommand.NeedsExportMessage);
        }
        // 没有 export 可换时不能原样执行：那会把清理 / 发布的参数接到导出命令后面。
        var token = DiskCommand.LastExportToken(command)
                    ?? throw DataSourceError.LaunchFailed($"This action needs a CLI command containing export: {command}");
        // export 写在引号里（`wsl bash -lc "kanjo export"`）时，再加引号会把外层引号提前收掉，
        // 参数里的 & | 就成了活的：这种位置只接受不需要引号的值。
        var quoted = InsideQuotes(command, token.Start);
        var replacement = string.Join(" ", arguments.Select(a => !quoted || IsPlain(a) ? Quote(a) : throw Rejected(a)));
        return command[..token.Start] + replacement + command[(token.Start + token.Length)..];
    }

    /// <summary>cmd 读到 <paramref name="index"/> 时是否还在引号里（引号外的 <c>^</c> 转义下一个字符）。</summary>
    private static bool InsideQuotes(string command, int index)
    {
        var quoted = false;
        for (var i = 0; i < index; i++)
        {
            if (command[i] == '"') quoted = !quoted;
            else if (command[i] == '^' && !quoted) i++;
        }
        return quoted;
    }

    /// <summary>不加引号也原样传过去的值。`=`、`,`、`;` 会被批处理包装脚本当分隔符，所以不算。</summary>
    private static bool IsPlain(string argument)
    {
        const string plain = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_:./\\";
        return argument.Length > 0 && argument.All(c => plain.Contains(c, StringComparison.Ordinal));
    }

    private static DataSourceError Rejected(string argument) =>
        DataSourceError.LaunchFailed($"This value cannot be passed to a custom CLI command: {argument}");

    /// <summary>
    /// 追加到命令行里的一个参数。Windows 上用双引号（引号里的 <c>&amp; | &lt; &gt; ^ ( )</c> 是字面量）；
    /// cmd 无法可靠转义的内容（引号、控制字符、成对的 %）直接拒绝，不拼进命令行。
    /// </summary>
    public static string Quote(string argument)
    {
        if (!OperatingSystem.IsWindows()) return DiskCommand.ShellWord(argument);
        if (IsPlain(argument)) return argument;
        if (argument.Any(c => c == '"' || char.IsControl(c)) || argument.Count(c => c == '%') > 1)
        {
            throw Rejected(argument);
        }
        // 结尾的反斜杠要成对，否则会把收尾引号转义掉。
        var trailing = argument.Length - argument.TrimEnd('\\').Length;
        return "\"" + argument + new string('\\', trailing) + "\"";
    }

    /// <summary>经系统 shell 执行一整行命令（stdin / 超时 / 进程树终止和直接执行一致）。</summary>
    public static CliResult Run(string line, string? workingDirectory, TimeSpan timeout,
        IReadOnlyDictionary<string, string>? environment, string? stdinText, CancellationToken cancellationToken,
        bool binaryStdout = false, bool background = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            return ProcessRunner.Run("/bin/sh", ["-c", line], workingDirectory, timeout, environment, stdinText,
                cancellationToken, binaryStdout: binaryStdout, background: background);
        }
        var shell = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "cmd.exe");
        // /s：只去掉最外层这对引号，里面原样执行；/d：不跑 AutoRun；/v:off：`!` 保持字面量。
        return ProcessRunner.Run(shell, [], workingDirectory, timeout, environment, stdinText, cancellationToken,
            commandLine: $"/d /s /v:off /c \"{line}\"", binaryStdout: binaryStdout, background: background);
    }
}
