namespace SinUpdateHub.Core.Services;

/// <summary>应用的本地路径约定（便携与安装位置统一走这里）。</summary>
public static class AppPaths
{
    public const string ProductName = "SinUpdateHub";

    private static string? _resolvedRoot;

    /// <summary>
    /// 配置根目录：优先使用程序同级 Data\（绿色便携）；目录不可写时自动回退至 %APPDATA%\SinUpdateHub。
    /// 首次切换到便携 Data\ 时，自动从旧 %APPDATA%\SinUpdateHub 迁移 data.json 与 settings.json。
    /// </summary>
    public static string Root => _resolvedRoot ??= ResolveRoot();

    private static string ResolveRoot()
    {
        var legacyDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductName);
        var portableDir = Path.Combine(AppContext.BaseDirectory, "Data");

        try
        {
            Directory.CreateDirectory(portableDir);
            var probe = Path.Combine(portableDir, ".write-probe");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);

            MigrateLegacyFiles(legacyDir, portableDir);
            return portableDir;
        }
        catch
        {
            Ensure(legacyDir);
            return legacyDir;
        }
    }

    private static void MigrateLegacyFiles(string legacyDir, string portableDir)
    {
        if (!Directory.Exists(legacyDir)) return;
        foreach (var name in new[] { "data.json", "data.json.bak", "settings.json" })
        {
            try
            {
                var src = Path.Combine(legacyDir, name);
                var dst = Path.Combine(portableDir, name);
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Copy(src, dst, overwrite: false);
                }
            }
            catch
            {
                // 单文件迁移失败不影响启动
            }
        }
    }

    public static string DataFile => Path.Combine(Root, "data.json");

    public static string SettingsFile => Path.Combine(Root, "settings.json");

    public static string LogFile => Path.Combine(Root, "logs", "app.log");

    public static string DefaultDownloadDir => Path.Combine(Root, "downloads");

    public static string ConfigBackupsDir => Path.Combine(Root, "config-backups");

    public static string ConfigRollbacksDir => Path.Combine(Root, "config-rollbacks");

    public static string DownloadDir(string? configured)
        => string.IsNullOrWhiteSpace(configured) ? DefaultDownloadDir : Environment.ExpandEnvironmentVariables(configured.Trim());

    /// <summary>确保目录存在。</summary>
    public static void Ensure(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }
        catch
        {
            // 目录创建失败时由调用方处理（例如回退到默认目录）
        }
    }

    public static void EnsureAll(string? downloadDir = null)
    {
        Ensure(Root);
        Ensure(Path.GetDirectoryName(LogFile)!);
        Ensure(DownloadDir(downloadDir));
        Ensure(ConfigBackupsDir);
        Ensure(ConfigRollbacksDir);
    }
}

/// <summary>极简文件日志（不抛异常，失败就静默）。</summary>
public static class AppLog
{
    private static readonly object Gate = new();

    public static void Write(string message, Exception? ex = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(AppPaths.LogFile);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            if (ex is not null)
            {
                line += Environment.NewLine + ex;
            }

            lock (Gate)
            {
                File.AppendAllText(AppPaths.LogFile, line + Environment.NewLine);
            }
        }
        catch
        {
            // ignore
        }
    }
}
