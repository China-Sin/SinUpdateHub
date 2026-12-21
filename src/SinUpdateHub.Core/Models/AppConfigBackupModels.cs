using System.Text.Json.Serialization;

namespace SinUpdateHub.Core.Models;

/// <summary>单条软件配置目录规则（支持环境变量占位符与包含/排除通配）。</summary>
public sealed class AppConfigPathRule
{
    /// <summary>
    /// 逻辑根路径：支持 %APPDATA%、%LOCALAPPDATA%、%DOCUMENTS%、%USERPROFILE%、%PROGRAMDATA%、%PROGRAMFILES%
    /// 以及普通绝对路径（如便携软件目录）。
    /// </summary>
    public string Root { get; set; } = string.Empty;

    /// <summary>相对 Root 的包含通配（支持 *、**、?）；为空时默认包含 Root 下所有非排除文件。</summary>
    public List<string> Include { get; set; } = new();

    /// <summary>相对 Root 的排除通配（与全局默认缓存/日志排除规则叠加）。</summary>
    public List<string> Exclude { get; set; } = new();

    /// <summary>
    /// 是否对类似 Adobe Premiere Pro 的 "Profile-&lt;用户名&gt;" 子目录启用跨机器用户名自动映射。
    /// </summary>
    public bool MapUserProfileSubdir { get; set; }

    /// <summary>单文件体积上限（MB），0 表示使用全局默认（50 MB）。</summary>
    public int MaxFileSizeMb { get; set; }

    public AppConfigPathRule Clone() => new()
    {
        Root = Root,
        Include = new List<string>(Include),
        Exclude = new List<string>(Exclude),
        MapUserProfileSubdir = MapUserProfileSubdir,
        MaxFileSizeMb = MaxFileSizeMb,
    };
}

/// <summary>单个软件的配置备份规则档案。</summary>
public sealed class AppConfigProfile
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Category { get; set; } = "自定义";

    public bool IsBuiltIn { get; set; }

    /// <summary>相关进程名（不含 .exe），用于在备份/还原前检测软件是否正在运行。</summary>
    public List<string> ProcessNames { get; set; } = new();

    /// <summary>需要备份的文件/目录规则列表。</summary>
    public List<AppConfigPathRule> Paths { get; set; } = new();

    /// <summary>需要备份的注册表路径（目前支持 HKCU\...）。</summary>
    public List<string> RegistryKeys { get; set; } = new();

    /// <summary>相对路径敏感文件匹配模式（如推流码、订阅节点、登录 Token），用户勾选“排除敏感凭证”时跳过。</summary>
    public List<string> SensitivePatterns { get; set; } = new();

    /// <summary>向用户展示的说明/避坑提示。</summary>
    public string Notes { get; set; } = string.Empty;

    public AppConfigProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        Category = Category,
        IsBuiltIn = IsBuiltIn,
        ProcessNames = new List<string>(ProcessNames),
        Paths = Paths.Select(p => p.Clone()).ToList(),
        RegistryKeys = new List<string>(RegistryKeys),
        SensitivePatterns = new List<string>(SensitivePatterns),
        Notes = Notes,
    };
}

/// <summary>扫描某条软件配置规则在本机的匹配结果。</summary>
public sealed class AppConfigScanResult
{
    public AppConfigProfile Profile { get; set; } = new();

    public bool IsDetected => FileCount > 0 || DetectedRegistryKeys.Count > 0;

    public int FileCount { get; set; }

    public long TotalBytes { get; set; }

    public int SkippedLargeFileCount { get; set; }

    public List<string> DetectedRoots { get; set; } = new();

    public List<string> DetectedRegistryKeys { get; set; } = new();

    public List<string> RunningProcesses { get; set; } = new();

    public bool IsRunning => RunningProcesses.Count > 0;
}

/// <summary>备份包内单文件记录。</summary>
public sealed class AppConfigArchivedFile
{
    public string ArchiveEntryPath { get; set; } = string.Empty;

    public string LogicalRoot { get; set; } = string.Empty;

    public string RelativePath { get; set; } = string.Empty;

    public bool MapUserProfileSubdir { get; set; }

    public long Size { get; set; }

    public string Sha256 { get; set; } = string.Empty;

    public DateTimeOffset LastWriteTimeUtc { get; set; }
}

/// <summary>备份包内单条注册表快照记录。</summary>
public sealed class AppConfigArchivedRegistry
{
    public string KeyPath { get; set; } = string.Empty;

    public string ArchiveEntryPath { get; set; } = string.Empty;

    public int ValueCount { get; set; }
}

/// <summary>备份包内单个软件的清单项。</summary>
public sealed class AppConfigArchiveItem
{
    public string ProfileId { get; set; } = string.Empty;

    public string ProfileName { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string Notes { get; set; } = string.Empty;

    public List<string> ProcessNames { get; set; } = new();

    public int FileCount { get; set; }

    public long TotalBytes { get; set; }

    public List<AppConfigArchivedFile> Files { get; set; } = new();

    public List<AppConfigArchivedRegistry> RegistrySnapshots { get; set; } = new();
}

/// <summary>写入 ZIP 根目录的 manifest.json 结构。</summary>
public sealed class AppConfigArchiveManifest
{
    public const string ManifestFileName = "manifest.json";

    public string App { get; set; } = "SinUpdateHub.AppConfigBackup";

    public int SchemaVersion { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public string MachineName { get; set; } = Environment.MachineName;

    public string UserName { get; set; } = Environment.UserName;

    public bool SensitiveExcluded { get; set; }

    public List<AppConfigArchiveItem> Items { get; set; } = new();
}

/// <summary>注册表快照（JSON 序列化，避免 reg.exe 编码/权限坑）。</summary>
public sealed class RegistryKeySnapshot
{
    public string KeyPath { get; set; } = string.Empty;

    public List<RegistryValueSnapshot> Values { get; set; } = new();

    public List<RegistryKeySnapshot> SubKeys { get; set; } = new();
}

public sealed class RegistryValueSnapshot
{
    public string Name { get; set; } = string.Empty;

    public string Kind { get; set; } = "String";

    public string? StringValue { get; set; }

    public long? NumberValue { get; set; }

    public List<string>? MultiStringValue { get; set; }

    public string? Base64Value { get; set; }
}

/// <summary>本地、WebDAV 云端或回滚区中的一个配置备份包。</summary>
public sealed class AppConfigBackupPackageInfo
{
    public string FileName { get; set; } = string.Empty;

    public string Location { get; set; } = string.Empty;

    public long Size { get; set; }

    public DateTimeOffset? LastModified { get; set; }

    public bool IsRemote { get; set; }

    public bool IsRollback { get; set; }

    public string Summary { get; set; } = string.Empty;

    [JsonIgnore]
    public string Display
    {
        get
        {
            var time = LastModified is null ? string.Empty : $"  {LastModified.Value.LocalDateTime:yyyy-MM-dd HH:mm}";
            var sizeText = Size >= 1024 * 1024
                ? $"{Size / 1024d / 1024d:0.00} MB"
                : $"{Math.Max(1, Size / 1024d):0.#} KB";
            return string.IsNullOrWhiteSpace(Summary)
                ? $"{FileName}{time}  ({sizeText})"
                : $"{FileName}{time}  ({sizeText}) · {Summary}";
        }
    }
}

/// <summary>执行一次打包备份的结果。</summary>
public sealed class AppConfigBackupResult
{
    public bool Ok { get; set; }

    public string Message { get; set; } = string.Empty;

    public string ArchivePath { get; set; } = string.Empty;

    public int ProfileCount { get; set; }

    public int FileCount { get; set; }

    public int RegistryKeyCount { get; set; }

    public long ArchiveBytes { get; set; }

    public List<string> Warnings { get; set; } = new();
}

/// <summary>执行一次还原的结果。</summary>
public sealed class AppConfigRestoreResult
{
    public bool Ok { get; set; }

    public string Message { get; set; } = string.Empty;

    public int RestoredProfileCount { get; set; }

    public int RestoredFileCount { get; set; }

    public int RestoredRegistryKeyCount { get; set; }

    public string? RollbackArchivePath { get; set; }

    public List<string> Warnings { get; set; } = new();
}
