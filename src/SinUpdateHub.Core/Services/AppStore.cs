using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SinUpdateHub.Core.Abstractions;
using SinUpdateHub.Core.Models;

namespace SinUpdateHub.Core.Services;

/// <summary>
/// 清单持久化（默认 %APPDATA%\SinUpdateHub\data.json）：
/// - 保存时先把现有文件备份为 data.json.bak（只保留一份），再写 .tmp 后原子替换；
/// - 读取失败时把坏文件复制为 data.corrupt-yyyyMMddHHmmss.json 并回退为空清单，避免启动崩溃；
/// - 支持导出 / 导入与 WebDAV 共用的 BackupDocument 结构；
/// - 内部加锁，可被后台线程（自动检查 / 备份）与 UI 线程同时调用。
/// </summary>
public sealed class AppStore : IAppStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly object _gate = new();

    /// <inheritdoc />
    public string FilePath { get; }

    /// <summary>本地滚动快照目录（默认与 data.json 同级的 local-backups/）。</summary>
    public string LocalBackupDirectory => Path.Combine(Path.GetDirectoryName(FilePath) ?? AppPaths.Root, "local-backups");

    /// <summary>本地滚动快照最多保留份数（默认 5 份；0 = 不写滚动快照）。</summary>
    public int MaxLocalSnapshots { get; set; } = 5;

    /// <summary>两次本地滚动快照的最小时间间隔（默认 5 分钟，避免高频编辑刷爆历史点）。</summary>
    public TimeSpan LocalSnapshotMinInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <param name="filePath">清单路径；null/空 = <see cref="AppPaths.DataFile"/>（测试可传临时文件）。</param>
    public AppStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath) ? AppPaths.DataFile : filePath.Trim();
    }

    /// <summary>读取清单；文件不存在、为空或损坏时返回空 <see cref="AppData"/>（损坏文件会另存备份）。</summary>
    public AppData Load()
    {
        lock (_gate)
        {
            return LoadCore();
        }
    }

    /// <summary>保存清单（先备份旧文件与滚动快照，再 tmp + 原子替换），并刷新 <see cref="AppData.UpdatedAt"/>。</summary>
    public void Save(AppData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            SaveCore(data);
        }
    }

    /// <summary>直接将预序列化的 UTF-8 JSON 字节原子落盘（供后台异步保存使用，不阻塞 UI 线程磁盘 I/O）。</summary>
    public void SaveUtf8Bytes(byte[] utf8Json, string? logSummary = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Json);
        lock (_gate)
        {
            WriteAtomicallyWithBackup(utf8Json, logSummary);
        }
    }

    /// <summary>导出为备份 JSON（UTF-8 无 BOM、缩进），目录不存在时自动创建。</summary>
    public void Export(AppData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (_gate)
        {
            ExportCore(data, path);
        }
    }

    /// <summary>导入备份文件：兼容 <see cref="BackupDocument"/> 与 <see cref="AppData"/> 两种结构。</summary>
    public AppData Import(string path)
    {
        lock (_gate)
        {
            return ImportCore(path);
        }
    }

    private AppData LoadCore()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new AppData();
            }

            var json = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new AppData();
            }

            var data = JsonSerializer.Deserialize<AppData>(json, JsonConfig.Options);
            if (data is null)
            {
                throw new JsonException("清单内容为空");
            }

            data.Entries = (data.Entries ?? new List<AppEntry>()).Where(e => e is not null).ToList();
            data.NoteSections = NoteSection.NormalizeList(data.NoteSections);
            data.NoteTrash = NoteTrashItem.NormalizeList(data.NoteTrash);
            return data;
        }
        catch (Exception ex)
        {
            AppLog.Write($"读取清单失败，已回退为空清单：{FilePath}", ex);
            BackupCorruptFile();
            return new AppData();
        }
    }

    private void SaveCore(AppData data)
    {
        data.UpdatedAt = DateTimeOffset.Now;
        var utf8Bytes = JsonSerializer.SerializeToUtf8Bytes(data, JsonConfig.Options);
        var notePageCount = data.NoteSections.Sum(s => s.Pages.Count);
        var noteSummary = data.NoteSections.Count > 0
            ? $"，SinNote {data.NoteSections.Count} 分区 / {notePageCount} 页"
            : string.Empty;
        WriteAtomicallyWithBackup(utf8Bytes, $"{data.Entries.Count} 条{noteSummary}");
    }

    private void WriteAtomicallyWithBackup(byte[] utf8Bytes, string? logSummary)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(FilePath))
        {
            try
            {
                File.Copy(FilePath, FilePath + ".bak", overwrite: true);
            }
            catch (Exception ex)
            {
                // 备份失败不应阻止保存
                AppLog.Write($"备份旧清单失败（继续保存）：{FilePath}", ex);
            }

            TryWriteRollingSnapshot();
        }

        var tempPath = FilePath + ".tmp";
        File.WriteAllBytes(tempPath, utf8Bytes);
        File.Move(tempPath, FilePath, overwrite: true);

        var suffix = string.IsNullOrWhiteSpace(logSummary) ? string.Empty : $"（{logSummary}）";
        AppLog.Write($"清单已保存：{FilePath}{suffix}");
    }

    /// <summary>按时间间隔保留最多 <see cref="MaxLocalSnapshots"/> 份历史快照，防止连续异常保存覆写唯一 .bak。</summary>
    private void TryWriteRollingSnapshot()
    {
        if (MaxLocalSnapshots <= 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(LocalBackupDirectory);
            var existing = Directory.GetFiles(LocalBackupDirectory, "data-*.json")
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            var nowUtc = DateTime.UtcNow;
            if (existing.Count > 0 && LocalSnapshotMinInterval > TimeSpan.Zero)
            {
                var elapsed = nowUtc - existing[0].LastWriteTimeUtc;
                if (elapsed < LocalSnapshotMinInterval)
                {
                    return;
                }
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var snapshotPath = Path.Combine(LocalBackupDirectory, $"data-{stamp}.json");
            File.Copy(FilePath, snapshotPath, overwrite: true);

            existing.Insert(0, new FileInfo(snapshotPath));
            for (var i = MaxLocalSnapshots; i < existing.Count; i++)
            {
                try
                {
                    existing[i].Delete();
                }
                catch
                {
                    // 单条清理失败不影响主流程
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("写入本地滚动快照失败（继续保存）", ex);
        }
    }

    private void ExportCore(AppData data, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("导出路径不能为空");
        }

        var fullPath = Path.GetFullPath(path.Trim());
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = BackupDocument.From(data);
        var json = JsonSerializer.Serialize(document, JsonConfig.Options);
        File.WriteAllText(fullPath, json, Utf8NoBom);
        AppLog.Write($"清单已导出：{fullPath}");
    }

    private AppData ImportCore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("导入路径不能为空");
        }

        var fullPath = Path.GetFullPath(path.Trim());
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException($"导入文件不存在：{fullPath}");
        }

        string json;
        try
        {
            json = ReadJsonTextMaybeGzip(fullPath);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"无法读取导入文件：{fullPath}（{ex.Message}）", ex);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException($"导入失败：文件内容为空（{Path.GetFileName(fullPath)}）");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException($"导入失败：{Path.GetFileName(fullPath)} 不是有效的 JSON 对象");
            }

            if (root.TryGetProperty("app", out _) || root.TryGetProperty("exportedAt", out _))
            {
                var backup = JsonSerializer.Deserialize<BackupDocument>(json, JsonConfig.Options)
                             ?? throw new InvalidOperationException("备份内容为空");
                return backup.ToAppData();
            }

            if (!root.TryGetProperty("entries", out _))
            {
                throw new InvalidOperationException(
                    $"导入失败：{Path.GetFileName(fullPath)} 不是 SinUpdateHub 的清单或备份文件（缺少 entries 字段）");
            }

            var appData = JsonSerializer.Deserialize<AppData>(json, JsonConfig.Options)
                          ?? throw new InvalidOperationException("清单内容为空");
            appData.Entries = (appData.Entries ?? new List<AppEntry>()).Where(e => e is not null).ToList();
            appData.NoteSections = NoteSection.NormalizeList(appData.NoteSections);
            return appData;
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"导入失败：{Path.GetFileName(fullPath)} 不是有效的 JSON 文件，请选择 SinUpdateHub 导出的清单或备份",
                ex);
        }
    }

    private static string ReadJsonTextMaybeGzip(string fullPath)
    {
        var raw = File.ReadAllBytes(fullPath);
        if (raw.Length >= 2 && raw[0] == 0x1F && raw[1] == 0x8B)
        {
            using var input = new MemoryStream(raw);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        return Encoding.UTF8.GetString(raw).TrimStart('\uFEFF');
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            var directory = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            var name = Path.GetFileNameWithoutExtension(FilePath);
            var corruptPath = Path.Combine(directory, $"{name}.corrupt-{DateTime.Now:yyyyMMddHHmmss}.json");
            File.Copy(FilePath, corruptPath, overwrite: true);
            AppLog.Write($"坏清单已另存：{corruptPath}");
        }
        catch (Exception ex)
        {
            AppLog.Write($"保存坏清单副本失败：{FilePath}", ex);
        }
    }
}
