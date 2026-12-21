using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SinUpdateHub.Core.Models;

namespace SinUpdateHub.Core.Services;

/// <summary>
/// 电脑常用软件配置备份与安全还原核心服务：
/// - 变量化路径解析（%APPDATA%、%LOCALAPPDATA%、%DOCUMENTS%、%USERPROFILE%、%PROGRAMDATA%、%PROGRAMFILES%）
/// - Glob 通配（*、**、?）+ 全局缓存/日志黑名单 + 单文件体积上限保护
/// - 进程运行检测（防止还原时被运行中的软件覆盖回旧配置）
/// - 纯 .NET 注册表 HKCU 递归快照与恢复（无编码与外部进程问题）
/// - ZIP 原子打包（附 manifest.json + SHA256 校验）
/// - 选择性还原 + 还原前自动生成本机回滚快照 + Adobe Profile-&lt;用户名&gt; 跨机器自动映射
/// </summary>
public sealed class AppConfigBackupService
{
    public const int DefaultMaxFileSizeMb = 50;
    public const int MaxRollbackSnapshots = 5;

    private static readonly string[] GlobalDefaultExcludes =
    {
        "**/*.log",
        "**/*.tmp",
        "**/*.lock",
        "**/*.dmp",
        "**/*.hdmp",
        "**/CrashDumps/**",
        "**/GPUCache/**",
        "**/Code Cache/**",
        "**/DawnGraphiteCache/**",
        "**/DawnWebGPUCache/**",
        "**/GrShaderCache/**",
        "**/ShaderCache/**",
    };

    private static readonly Regex ProfileUserSegmentRegex = new(
        @"^(Profile-)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>合并内置规则与用户自定义规则（若自定义规则与内置同 ID，以自定义覆盖）。</summary>
    public IReadOnlyList<AppConfigProfile> GetAllProfiles(IEnumerable<AppConfigProfile>? customProfiles = null)
    {
        var map = new Dictionary<string, AppConfigProfile>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        foreach (var builtIn in BuiltInAppConfigCatalog.GetAll())
        {
            map[builtIn.Id] = builtIn.Clone();
            order.Add(builtIn.Id);
        }

        if (customProfiles is not null)
        {
            foreach (var custom in customProfiles.Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name)))
            {
                var clone = custom.Clone();
                clone.IsBuiltIn = false;
                if (string.IsNullOrWhiteSpace(clone.Id))
                {
                    clone.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
                }

                if (!map.ContainsKey(clone.Id))
                {
                    order.Add(clone.Id);
                }

                map[clone.Id] = clone;
            }
        }

        return order.Select(id => map[id]).ToList();
    }

    /// <summary>展开逻辑根路径（支持 %DOCUMENTS% 等特殊占位符和标准环境变量）。</summary>
    public static string ExpandLogicalRoot(string? logicalRoot)
    {
        if (string.IsNullOrWhiteSpace(logicalRoot))
        {
            return string.Empty;
        }

        var path = logicalRoot.Trim();
        path = ReplaceToken(path, "%APPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        path = ReplaceToken(path, "%LOCALAPPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        path = ReplaceToken(path, "%DOCUMENTS%", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        path = ReplaceToken(path, "%USERPROFILE%", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        path = ReplaceToken(path, "%PROGRAMDATA%", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        path = ReplaceToken(path, "%PROGRAMFILES%", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        path = Environment.ExpandEnvironmentVariables(path);
        return path;
    }

    /// <summary>尝试将本机绝对路径归一化为环境变量形式，方便自定义规则跨电脑迁移。</summary>
    public static string NormalizeToLogicalRoot(string absolutePath)
    {
        if (string.IsNullOrWhiteSpace(absolutePath))
        {
            return string.Empty;
        }

        var full = Path.GetFullPath(absolutePath.Trim()).TrimEnd('\\', '/');
        var candidates = new (string Token, string Dir)[]
        {
            ("%APPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
            ("%LOCALAPPDATA%", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            ("%DOCUMENTS%", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("%PROGRAMDATA%", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
            ("%PROGRAMFILES%", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
            ("%USERPROFILE%", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        };

        foreach (var (token, dir) in candidates)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            var normDir = dir.TrimEnd('\\', '/');
            if (full.Equals(normDir, StringComparison.OrdinalIgnoreCase))
            {
                return token;
            }

            if (full.StartsWith(normDir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return token + full[normDir.Length..];
            }
        }

        return full;
    }

    /// <summary>扫描单个规则在本机的存在情况、文件数、预计体积和运行状态。</summary>
    public AppConfigScanResult ScanProfile(
        AppConfigProfile profile,
        bool excludeSensitive = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var result = new AppConfigScanResult
        {
            Profile = profile,
            RunningProcesses = FindRunningProcesses(profile.ProcessNames),
        };

        var matched = CollectMatchedFiles(profile, excludeSensitive, out var skippedLarge, out var detectedRoots, ct);
        result.FileCount = matched.Count;
        result.TotalBytes = matched.Sum(f => f.Size);
        result.SkippedLargeFileCount = skippedLarge;
        result.DetectedRoots = detectedRoots;

        foreach (var keyPath in profile.RegistryKeys.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            ct.ThrowIfCancellationRequested();
            if (RegistryKeyExists(keyPath))
            {
                result.DetectedRegistryKeys.Add(keyPath.Trim());
            }
        }

        return result;
    }

    /// <summary>异步扫描一批规则。</summary>
    public Task<IReadOnlyList<AppConfigScanResult>> ScanAllAsync(
        IEnumerable<AppConfigProfile> profiles,
        bool excludeSensitive = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var list = profiles.ToList();
        return Task.Run<IReadOnlyList<AppConfigScanResult>>(() =>
        {
            var results = new List<AppConfigScanResult>(list.Count);
            foreach (var p in list)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(ScanProfile(p, excludeSensitive, ct));
            }

            return results;
        }, ct);
    }

    /// <summary>检测哪些目标进程当前正在运行。</summary>
    public static List<string> FindRunningProcesses(IEnumerable<string>? processNames)
    {
        var running = new List<string>();
        if (processNames is null)
        {
            return running;
        }

        foreach (var raw in processNames)
        {
            var name = (raw ?? string.Empty).Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            try
            {
                var procs = Process.GetProcessesByName(name);
                if (procs.Length > 0)
                {
                    running.Add(name);
                }

                foreach (var p in procs)
                {
                    p.Dispose();
                }
            }
            catch
            {
                // 忽略无权访问的进程
            }
        }

        return running.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 将选中的软件配置打包为 ZIP 归档（原子落盘）。
    /// </summary>
    public Task<AppConfigBackupResult> CreateBackupArchiveAsync(
        IEnumerable<AppConfigProfile> profiles,
        string? targetZipPath = null,
        bool excludeSensitive = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var selected = profiles.Where(p => p is not null).ToList();
        return Task.Run(() => CreateBackupArchiveCore(selected, targetZipPath, excludeSensitive, ct), ct);
    }

    private AppConfigBackupResult CreateBackupArchiveCore(
        List<AppConfigProfile> selected,
        string? targetZipPath,
        bool excludeSensitive,
        CancellationToken ct)
    {
        if (selected.Count == 0)
        {
            return new AppConfigBackupResult
            {
                Ok = false,
                Message = "请至少勾选一个要备份的软件配置。",
            };
        }

        var outputDir = string.IsNullOrWhiteSpace(targetZipPath)
            ? AppPaths.ConfigBackupsDir
            : Path.GetDirectoryName(Path.GetFullPath(targetZipPath)) ?? AppPaths.ConfigBackupsDir;
        Directory.CreateDirectory(outputDir);

        var finalPath = string.IsNullOrWhiteSpace(targetZipPath)
            ? Path.Combine(outputDir, $"configs-{DateTime.Now:yyyyMMdd-HHmmss}.zip")
            : Path.GetFullPath(targetZipPath);
        var tempPath = finalPath + ".tmp";

        var manifest = new AppConfigArchiveManifest
        {
            CreatedAt = DateTimeOffset.Now,
            MachineName = Environment.MachineName,
            UserName = Environment.UserName,
            SensitiveExcluded = excludeSensitive,
        };

        var warnings = new List<string>();
        var totalFiles = 0;
        var totalRegKeys = 0;

        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            using (var zip = ZipFile.Open(tempPath, ZipArchiveMode.Create, Encoding.UTF8))
            {
                foreach (var profile in selected)
                {
                    ct.ThrowIfCancellationRequested();

                    var item = new AppConfigArchiveItem
                    {
                        ProfileId = profile.Id,
                        ProfileName = profile.Name,
                        Category = profile.Category,
                        Notes = profile.Notes,
                        ProcessNames = new List<string>(profile.ProcessNames),
                    };

                    var files = CollectMatchedFiles(profile, excludeSensitive, out var skippedLarge, out _, ct);
                    if (skippedLarge > 0)
                    {
                        warnings.Add($"{profile.Name}：已跳过 {skippedLarge} 个超大文件（避免误打包缓存/素材）。");
                    }

                    var safeId = SanitizeArchiveSegment(profile.Id);
                    var fileIndex = 0;
                    foreach (var f in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var entryPath = $"files/{safeId}/{fileIndex:D4}_{SanitizeArchiveSegment(Path.GetFileName(f.FullPath))}";
                        fileIndex++;

                        try
                        {
                            var sha256 = AddFileToZipWithSha256(zip, f.FullPath, entryPath);
                            item.Files.Add(new AppConfigArchivedFile
                            {
                                ArchiveEntryPath = entryPath,
                                LogicalRoot = f.LogicalRoot,
                                RelativePath = f.RelativePath,
                                MapUserProfileSubdir = f.MapUserProfileSubdir,
                                Size = f.Size,
                                Sha256 = sha256,
                                LastWriteTimeUtc = f.LastWriteTimeUtc,
                            });
                            item.FileCount++;
                            item.TotalBytes += f.Size;
                            totalFiles++;
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"{profile.Name}：跳过无法读取的文件 {f.RelativePath}（{ex.Message}）");
                        }
                    }

                    var regIndex = 0;
                    foreach (var keyPath in profile.RegistryKeys.Where(k => !string.IsNullOrWhiteSpace(k)))
                    {
                        ct.ThrowIfCancellationRequested();
                        var snapshot = ExportRegistryKey(keyPath.Trim(), out var valueCount);
                        if (snapshot is null)
                        {
                            continue;
                        }

                        var regEntryPath = $"registry/{safeId}/{regIndex:D2}.json";
                        regIndex++;
                        var regEntry = zip.CreateEntry(regEntryPath, CompressionLevel.Optimal);
                        using (var stream = regEntry.Open())
                        {
                            JsonSerializer.Serialize(stream, snapshot, JsonConfig.Options);
                        }

                        item.RegistrySnapshots.Add(new AppConfigArchivedRegistry
                        {
                            KeyPath = keyPath.Trim(),
                            ArchiveEntryPath = regEntryPath,
                            ValueCount = valueCount,
                        });
                        totalRegKeys++;
                    }

                    if (item.FileCount > 0 || item.RegistrySnapshots.Count > 0)
                    {
                        manifest.Items.Add(item);
                    }
                    else
                    {
                        warnings.Add($"{profile.Name}：本机未找到任何匹配的配置文件或注册表项，已跳过。");
                    }
                }

                if (manifest.Items.Count == 0)
                {
                    throw new InvalidOperationException("所选软件均未在本机找到可备份的配置文件或注册表项。");
                }

                var manifestEntry = zip.CreateEntry(AppConfigArchiveManifest.ManifestFileName, CompressionLevel.Optimal);
                using (var ms = manifestEntry.Open())
                {
                    JsonSerializer.Serialize(ms, manifest, JsonConfig.Options);
                }
            }

            File.Move(tempPath, finalPath, overwrite: true);
            var archiveBytes = new FileInfo(finalPath).Length;

            return new AppConfigBackupResult
            {
                Ok = true,
                Message = $"备份完成：共 {manifest.Items.Count} 款软件，{totalFiles} 个文件"
                          + (totalRegKeys > 0 ? $"，{totalRegKeys} 项注册表" : string.Empty)
                          + $"（{FormatBytes(archiveBytes)}）",
                ArchivePath = finalPath,
                ProfileCount = manifest.Items.Count,
                FileCount = totalFiles,
                RegistryKeyCount = totalRegKeys,
                ArchiveBytes = archiveBytes,
                Warnings = warnings,
            };
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            AppLog.Write("软件配置备份失败", ex);
            return new AppConfigBackupResult
            {
                Ok = false,
                Message = ex.Message,
                Warnings = warnings,
            };
        }
    }

    /// <summary>读取 ZIP 备份包的 manifest 清单（不解压文件）。</summary>
    public AppConfigArchiveManifest InspectArchive(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
        {
            throw new FileNotFoundException("找不到指定的配置备份包", zipPath);
        }

        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(AppConfigArchiveManifest.ManifestFileName)
                    ?? throw new InvalidOperationException("该 ZIP 文件不是 SinUpdateHub 软件配置备份包（缺少 manifest.json）。");
        using var stream = entry.Open();
        var manifest = JsonSerializer.Deserialize<AppConfigArchiveManifest>(stream, JsonConfig.Options)
                       ?? throw new InvalidOperationException("备份包清单 manifest.json 内容为空。");
        return manifest;
    }

    /// <summary>
    /// 从 ZIP 备份包选择性还原指定软件配置。
    /// 还原前会自动为本机将被覆盖的软件创建一份回滚快照（存放在 Data\config-rollbacks\）。
    /// </summary>
    public Task<AppConfigRestoreResult> RestoreFromArchiveAsync(
        string zipPath,
        IEnumerable<string>? selectedProfileIds = null,
        bool createRollbackSnapshot = true,
        CancellationToken ct = default)
    {
        return Task.Run(() => RestoreFromArchiveCore(zipPath, selectedProfileIds, createRollbackSnapshot, ct), ct);
    }

    private AppConfigRestoreResult RestoreFromArchiveCore(
        string zipPath,
        IEnumerable<string>? selectedProfileIds,
        bool createRollbackSnapshot,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        try
        {
            var manifest = InspectArchive(zipPath);
            var idFilter = selectedProfileIds is null
                ? null
                : new HashSet<string>(selectedProfileIds, StringComparer.OrdinalIgnoreCase);

            var itemsToRestore = manifest.Items
                .Where(i => idFilter is null || idFilter.Contains(i.ProfileId))
                .ToList();

            if (itemsToRestore.Count == 0)
            {
                return new AppConfigRestoreResult
                {
                    Ok = false,
                    Message = "没有选中任何可还原的软件配置项。",
                };
            }

            string? rollbackPath = null;
            if (createRollbackSnapshot)
            {
                rollbackPath = TryCreateRollbackSnapshot(itemsToRestore, manifest.UserName, ct);
            }

            var restoredFiles = 0;
            var restoredRegKeys = 0;

            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var item in itemsToRestore)
            {
                ct.ThrowIfCancellationRequested();

                foreach (var fileRec in item.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = zip.GetEntry(fileRec.ArchiveEntryPath);
                    if (entry is null)
                    {
                        warnings.Add($"{item.ProfileName}：压缩包内缺少文件 {fileRec.RelativePath}");
                        continue;
                    }

                    var targetRoot = ExpandLogicalRoot(fileRec.LogicalRoot);
                    if (string.IsNullOrWhiteSpace(targetRoot))
                    {
                        warnings.Add($"{item.ProfileName}：无法解析目标根目录 {fileRec.LogicalRoot}");
                        continue;
                    }

                    var relPath = fileRec.RelativePath;
                    if (fileRec.MapUserProfileSubdir)
                    {
                        relPath = RemapUserProfileSubdir(relPath, manifest.UserName, Environment.UserName);
                    }

                    var targetPath = ResolveSafeTargetPath(targetRoot, relPath);
                    try
                    {
                        var parent = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }

                        var tmpTarget = targetPath + ".sinrestore.tmp";
                        using (var src = entry.Open())
                        using (var dst = new FileStream(tmpTarget, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            src.CopyTo(dst);
                        }

                        File.Move(tmpTarget, targetPath, overwrite: true);
                        if (fileRec.LastWriteTimeUtc != default)
                        {
                            try
                            {
                                File.SetLastWriteTimeUtc(targetPath, fileRec.LastWriteTimeUtc.UtcDateTime);
                            }
                            catch
                            {
                                // 忽略时间戳设置失败
                            }
                        }

                        restoredFiles++;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"{item.ProfileName}：写入 {targetPath} 失败（{ex.Message}）");
                    }
                }

                foreach (var regRec in item.RegistrySnapshots)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = zip.GetEntry(regRec.ArchiveEntryPath);
                    if (entry is null)
                    {
                        warnings.Add($"{item.ProfileName}：压缩包内缺少注册表快照 {regRec.KeyPath}");
                        continue;
                    }

                    try
                    {
                        using var stream = entry.Open();
                        var snapshot = JsonSerializer.Deserialize<RegistryKeySnapshot>(stream, JsonConfig.Options);
                        if (snapshot is not null)
                        {
                            ImportRegistryKey(snapshot);
                            restoredRegKeys++;
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"{item.ProfileName}：恢复注册表 {regRec.KeyPath} 失败（{ex.Message}）");
                    }
                }
            }

            return new AppConfigRestoreResult
            {
                Ok = true,
                Message = $"还原完成：共 {itemsToRestore.Count} 款软件，{restoredFiles} 个文件"
                          + (restoredRegKeys > 0 ? $"，{restoredRegKeys} 项注册表" : string.Empty)
                          + (rollbackPath is not null ? "（已自动生成还原前回滚快照）" : string.Empty),
                RestoredProfileCount = itemsToRestore.Count,
                RestoredFileCount = restoredFiles,
                RestoredRegistryKeyCount = restoredRegKeys,
                RollbackArchivePath = rollbackPath,
                Warnings = warnings,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Write("软件配置还原失败", ex);
            return new AppConfigRestoreResult
            {
                Ok = false,
                Message = $"还原失败：{ex.Message}",
                Warnings = warnings,
            };
        }
    }

    /// <summary>列出本地备份目录或回滚目录中的 ZIP 配置备份包。</summary>
    public IReadOnlyList<AppConfigBackupPackageInfo> ListLocalPackages(bool rollback = false)
    {
        var dir = rollback ? AppPaths.ConfigRollbacksDir : AppPaths.ConfigBackupsDir;
        if (!Directory.Exists(dir))
        {
            return Array.Empty<AppConfigBackupPackageInfo>();
        }

        var list = new List<AppConfigBackupPackageInfo>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.zip", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var fi = new FileInfo(file);
                var summary = string.Empty;
                try
                {
                    var manifest = InspectArchive(file);
                    var names = manifest.Items.Select(i => i.ProfileName).Take(3).ToList();
                    summary = manifest.Items.Count <= 3
                        ? string.Join("、", names)
                        : $"{string.Join("、", names)} 等 {manifest.Items.Count} 款";
                }
                catch
                {
                    // 列表扫描时忽略损坏包解析错误
                }

                list.Add(new AppConfigBackupPackageInfo
                {
                    FileName = fi.Name,
                    Location = fi.FullName,
                    Size = fi.Length,
                    LastModified = fi.LastWriteTime,
                    IsRemote = false,
                    IsRollback = rollback,
                    Summary = summary,
                });
            }
            catch
            {
                // 忽略单文件访问错误
            }
        }

        return list
            .OrderByDescending(p => p.LastModified ?? DateTimeOffset.MinValue)
            .ThenByDescending(p => p.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---------------- 内部核心辅助 ----------------

    private string? TryCreateRollbackSnapshot(
        List<AppConfigArchiveItem> itemsToRestore,
        string sourceUserName,
        CancellationToken ct)
    {
        try
        {
            var rollbackProfiles = new List<AppConfigProfile>();
            foreach (var item in itemsToRestore)
            {
                var byRoot = item.Files
                    .GroupBy(f => f.LogicalRoot, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new AppConfigPathRule
                    {
                        Root = g.Key,
                        Include = g.Select(f => f.MapUserProfileSubdir
                                ? RemapUserProfileSubdir(f.RelativePath, sourceUserName, Environment.UserName)
                                : f.RelativePath)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList(),
                        MapUserProfileSubdir = g.Any(f => f.MapUserProfileSubdir),
                    })
                    .ToList();

                rollbackProfiles.Add(new AppConfigProfile
                {
                    Id = item.ProfileId,
                    Name = item.ProfileName,
                    Category = item.Category,
                    ProcessNames = new List<string>(item.ProcessNames),
                    Paths = byRoot,
                    RegistryKeys = item.RegistrySnapshots.Select(r => r.KeyPath).ToList(),
                    Notes = "还原前自动生成的本机回滚快照",
                });
            }

            Directory.CreateDirectory(AppPaths.ConfigRollbacksDir);
            var target = Path.Combine(AppPaths.ConfigRollbacksDir, $"rollback-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            var res = CreateBackupArchiveCore(rollbackProfiles, target, excludeSensitive: false, ct);
            if (!res.Ok)
            {
                return null;
            }

            PruneRollbacks();
            return res.ArchivePath;
        }
        catch (Exception ex)
        {
            AppLog.Write("创建还原前回滚快照失败（继续还原）", ex);
            return null;
        }
    }

    private static void PruneRollbacks()
    {
        try
        {
            var files = Directory.EnumerateFiles(AppPaths.ConfigRollbacksDir, "rollback-*.zip")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            for (var i = MaxRollbackSnapshots; i < files.Count; i++)
            {
                TryDeleteFile(files[i].FullName);
            }
        }
        catch
        {
            // ignore
        }
    }

    private sealed record MatchedFile(
        string FullPath,
        string LogicalRoot,
        string RelativePath,
        bool MapUserProfileSubdir,
        long Size,
        DateTimeOffset LastWriteTimeUtc);

    private static List<MatchedFile> CollectMatchedFiles(
        AppConfigProfile profile,
        bool excludeSensitive,
        out int skippedLargeFileCount,
        out List<string> detectedRoots,
        CancellationToken ct)
    {
        skippedLargeFileCount = 0;
        detectedRoots = new List<string>();
        var collected = new List<MatchedFile>();
        var seenFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in profile.Paths)
        {
            ct.ThrowIfCancellationRequested();
            var expandedRoot = ExpandLogicalRoot(rule.Root);
            if (string.IsNullOrWhiteSpace(expandedRoot) || !Directory.Exists(expandedRoot))
            {
                continue;
            }

            var rootFull = Path.GetFullPath(expandedRoot);
            var maxBytes = (long)(rule.MaxFileSizeMb > 0 ? rule.MaxFileSizeMb : DefaultMaxFileSizeMb) * 1024 * 1024;
            var rootMatchedAny = false;

            IEnumerable<string> enumFiles;
            try
            {
                enumFiles = Directory.EnumerateFiles(rootFull, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                });
            }
            catch
            {
                continue;
            }

            foreach (var filePath in enumFiles)
            {
                ct.ThrowIfCancellationRequested();
                if (!seenFullPaths.Add(filePath))
                {
                    continue;
                }

                var rel = Path.GetRelativePath(rootFull, filePath);
                var relNorm = NormalizeSlash(rel);

                if (rule.Include.Count > 0 && !MatchesAnyGlob(relNorm, rule.Include))
                {
                    continue;
                }

                if (MatchesAnyGlob(relNorm, GlobalDefaultExcludes) || MatchesAnyGlob(relNorm, rule.Exclude))
                {
                    continue;
                }

                if (excludeSensitive && profile.SensitivePatterns.Count > 0 && MatchesAnyGlob(relNorm, profile.SensitivePatterns))
                {
                    continue;
                }

                FileInfo fi;
                try
                {
                    fi = new FileInfo(filePath);
                }
                catch
                {
                    continue;
                }

                if (fi.Length > maxBytes)
                {
                    skippedLargeFileCount++;
                    continue;
                }

                rootMatchedAny = true;
                collected.Add(new MatchedFile(
                    filePath,
                    rule.Root.Trim(),
                    rel.Replace('/', '\\'),
                    rule.MapUserProfileSubdir,
                    fi.Length,
                    fi.LastWriteTimeUtc));
            }

            if (rootMatchedAny)
            {
                detectedRoots.Add(rootFull);
            }
        }

        return collected;
    }

    public static bool MatchesAnyGlob(string relativePathSlash, IEnumerable<string> patterns)
    {
        foreach (var raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (GlobMatch(relativePathSlash, raw))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>支持 *、**、? 的路径通配匹配（Windows 不区分大小写）。</summary>
    public static bool GlobMatch(string relativePath, string pattern)
    {
        var path = NormalizeSlash(relativePath).TrimStart('/');
        var pat = NormalizeSlash(pattern).TrimStart('/');

        var sb = new StringBuilder("^");
        for (var i = 0; i < pat.Length; i++)
        {
            var c = pat[i];
            if (c == '*')
            {
                if (i + 1 < pat.Length && pat[i + 1] == '*')
                {
                    if (i + 2 < pat.Length && pat[i + 2] == '/')
                    {
                        sb.Append("(?:.*/)?");
                        i += 2;
                    }
                    else
                    {
                        sb.Append(".*");
                        i++;
                    }
                }
                else
                {
                    sb.Append("[^/]*");
                }
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        sb.Append('$');
        return Regex.IsMatch(path, sb.ToString(), RegexOptions.IgnoreCase);
    }

    /// <summary>将 Adobe 类 "Profile-&lt;原用户名&gt;" 路径段映射为当前机器用户名。</summary>
    public static string RemapUserProfileSubdir(string relativePath, string sourceUserName, string targetUserName)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || string.IsNullOrWhiteSpace(targetUserName)
            || string.Equals(sourceUserName, targetUserName, StringComparison.OrdinalIgnoreCase))
        {
            return relativePath;
        }

        var parts = relativePath.Replace('/', '\\').Split('\\');
        for (var i = 0; i < parts.Length; i++)
        {
            var m = ProfileUserSegmentRegex.Match(parts[i]);
            if (m.Success && (string.IsNullOrWhiteSpace(sourceUserName)
                              || m.Groups[2].Value.Equals(sourceUserName, StringComparison.OrdinalIgnoreCase)))
            {
                parts[i] = m.Groups[1].Value + targetUserName;
            }
        }

        return string.Join("\\", parts);
    }

    private static string ResolveSafeTargetPath(string rootDir, string relativePath)
    {
        var fullRoot = Path.GetFullPath(rootDir).TrimEnd('\\', '/') + "\\";
        var combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath.TrimStart('\\', '/')));
        if (!combined.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"检测到非法路径穿越：{relativePath}");
        }

        return combined;
    }

    private static string AddFileToZipWithSha256(ZipArchive zip, string sourceFilePath, string entryPath)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var sha = SHA256.Create();
        using var src = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = entry.Open();

        var buffer = new byte[64 * 1024];
        int read;
        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha.TransformBlock(buffer, 0, read, null, 0);
            dst.Write(buffer, 0, read);
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()).ToLowerInvariant();
    }

    // ---------------- 注册表导出与恢复（仅 HKCU 安全区） ----------------

    private static bool TryParseHkcuSubPath(string keyPath, out string subPath)
    {
        subPath = string.Empty;
        var norm = keyPath.Trim().Replace('/', '\\');
        if (norm.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
        {
            subPath = norm[5..];
            return subPath.Length > 0;
        }

        if (norm.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase))
        {
            subPath = norm[18..];
            return subPath.Length > 0;
        }

        return false;
    }

    public static bool RegistryKeyExists(string keyPath)
    {
        if (!TryParseHkcuSubPath(keyPath, out var subPath))
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subPath, writable: false);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static RegistryKeySnapshot? ExportRegistryKey(string keyPath, out int totalValues)
    {
        totalValues = 0;
        if (!TryParseHkcuSubPath(keyPath, out var subPath))
        {
            return null;
        }

        using var key = Registry.CurrentUser.OpenSubKey(subPath, writable: false);
        if (key is null)
        {
            return null;
        }

        return ExportRegistryKeyRecursive(key, @"HKCU\" + subPath, ref totalValues);
    }

    private static RegistryKeySnapshot ExportRegistryKeyRecursive(RegistryKey key, string fullPath, ref int totalValues)
    {
        var snap = new RegistryKeySnapshot { KeyPath = fullPath };
        foreach (var valName in key.GetValueNames())
        {
            var kind = key.GetValueKind(valName);
            var raw = key.GetValue(valName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var item = new RegistryValueSnapshot
            {
                Name = valName,
                Kind = kind.ToString(),
            };

            switch (kind)
            {
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString:
                    item.StringValue = raw?.ToString() ?? string.Empty;
                    break;
                case RegistryValueKind.DWord:
                    item.NumberValue = raw is int i ? i : Convert.ToInt64(raw ?? 0);
                    break;
                case RegistryValueKind.QWord:
                    item.NumberValue = raw is long l ? l : Convert.ToInt64(raw ?? 0L);
                    break;
                case RegistryValueKind.MultiString:
                    item.MultiStringValue = raw is string[] arr ? arr.ToList() : new List<string>();
                    break;
                case RegistryValueKind.Binary:
                    item.Base64Value = raw is byte[] bytes ? Convert.ToBase64String(bytes) : string.Empty;
                    break;
                default:
                    continue;
            }

            snap.Values.Add(item);
            totalValues++;
        }

        foreach (var subName in key.GetSubKeyNames())
        {
            try
            {
                using var sub = key.OpenSubKey(subName, writable: false);
                if (sub is not null)
                {
                    snap.SubKeys.Add(ExportRegistryKeyRecursive(sub, fullPath + "\\" + subName, ref totalValues));
                }
            }
            catch
            {
                // 忽略无权读取的子键
            }
        }

        return snap;
    }

    public static void ImportRegistryKey(RegistryKeySnapshot snapshot)
    {
        if (!TryParseHkcuSubPath(snapshot.KeyPath, out var subPath))
        {
            throw new InvalidOperationException($"仅支持还原当前用户注册表（HKCU）：{snapshot.KeyPath}");
        }

        using var key = Registry.CurrentUser.CreateSubKey(subPath, writable: true)
                        ?? throw new InvalidOperationException($"无法创建注册表项：{snapshot.KeyPath}");

        foreach (var val in snapshot.Values)
        {
            if (!Enum.TryParse<RegistryValueKind>(val.Kind, ignoreCase: true, out var kind))
            {
                continue;
            }

            switch (kind)
            {
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString:
                    key.SetValue(val.Name, val.StringValue ?? string.Empty, kind);
                    break;
                case RegistryValueKind.DWord:
                    key.SetValue(val.Name, unchecked((int)(val.NumberValue ?? 0)), RegistryValueKind.DWord);
                    break;
                case RegistryValueKind.QWord:
                    key.SetValue(val.Name, val.NumberValue ?? 0L, RegistryValueKind.QWord);
                    break;
                case RegistryValueKind.MultiString:
                    key.SetValue(val.Name, (val.MultiStringValue ?? new List<string>()).ToArray(), RegistryValueKind.MultiString);
                    break;
                case RegistryValueKind.Binary:
                    var bytes = string.IsNullOrEmpty(val.Base64Value)
                        ? Array.Empty<byte>()
                        : Convert.FromBase64String(val.Base64Value);
                    key.SetValue(val.Name, bytes, RegistryValueKind.Binary);
                    break;
            }
        }

        foreach (var sub in snapshot.SubKeys)
        {
            ImportRegistryKey(sub);
        }
    }

    private static string ReplaceToken(string input, string token, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return input;
        }

        return Regex.Replace(input, Regex.Escape(token), value.Replace("$", "$$"), RegexOptions.IgnoreCase);
    }

    private static string NormalizeSlash(string path) => path.Replace('\\', '/');

    private static string SanitizeArchiveSegment(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        }

        var result = sb.ToString().Trim('_');
        return result.Length == 0 ? "item" : result;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / 1024d / 1024d / 1024d:0.00} GB";
        }

        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / 1024d / 1024d:0.00} MB";
        }

        if (bytes >= 1024L)
        {
            return $"{bytes / 1024d:0.#} KB";
        }

        return $"{bytes} B";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // ignore
        }
    }
}
