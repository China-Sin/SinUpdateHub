using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SinUpdateHub.Core.Abstractions;
using SinUpdateHub.Core.Models;
using SinUpdateHub.Core.Services;

namespace SinUpdateHub.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>从百度网盘页批量添加选中的文件夹/文件到「软件下载」列表（按网盘路径去重）。</summary>
    private async Task<(int Added, int Skipped)> AddBaiduEntriesToDownloadListAsync(IReadOnlyList<BaiduFileEntry> items)
    {
        var existingPaths = new HashSet<string>(
            Entries
                .Where(e => e.Entry.Source == SourceKind.BaiduPan && !string.IsNullOrWhiteSpace(e.Entry.RepoUrl))
                .Select(e => BaiduPanService.NormalizeRemoteDir(e.Entry.RepoUrl)),
            StringComparer.OrdinalIgnoreCase);

        var addedVms = new List<EntryViewModel>();
        var skipped = 0;

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Path))
            {
                continue;
            }

            var normalized = BaiduPanService.NormalizeRemoteDir(item.Path);
            if (!existingPaths.Add(normalized))
            {
                skipped++;
                continue;
            }

            var name = !string.IsNullOrWhiteSpace(item.Name)
                ? item.Name.Trim()
                : normalized == "/" ? "百度网盘" : Path.GetFileName(normalized.TrimEnd('/'));

            var entry = new AppEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                Source = SourceKind.BaiduPan,
                RepoUrl = normalized,
                Package = item.IsDir ? "dir" : "file",
                Remark = item.IsDir ? "百度网盘文件夹" : "百度网盘文件",
            };

            var vm = new EntryViewModel(this, entry);
            Entries.Add(vm);
            _services.Data.Entries.Add(entry);
            addedVms.Add(vm);
        }

        if (addedVms.Count > 0)
        {
            try
            {
                await _services.Detector.ScanInstalledAsync(forceRefresh: false);
                foreach (var vm in addedVms)
                {
                    await RefreshCurrentVersionFromInstalledAsync(vm, forceScan: false, clearWhenMissing: false);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write("批量添加网盘条目时自动识别本机安装状态失败（不影响添加）", ex);
            }

            Persist();
            RefreshStats();
            BackupPage.RefreshSummaryTexts();
            StatusText = skipped > 0
                ? $"已添加 {addedVms.Count} 个百度网盘项目到「软件下载」列表（跳过 {skipped} 个已存在）"
                : $"已添加 {addedVms.Count} 个百度网盘项目到「软件下载」列表";
        }

        return (addedVms.Count, skipped);
    }

    private string ResolveBaiduDownloadDir()
    {
        if (!string.IsNullOrWhiteSpace(_services.Settings.BaiduDownloadDir))
        {
            return _services.Settings.BaiduDownloadDir.Trim();
        }

        if (!string.IsNullOrWhiteSpace(_services.Settings.DownloadDir))
        {
            return _services.Settings.DownloadDir.Trim();
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SinUpdateHub",
            "downloads");
    }

    /// <summary>在「软件下载」页一键下载百度网盘条目（支持整个文件夹递归下载、断点续传、已存在跳过与行内进度）。</summary>
    private async Task DownloadBaiduEntryAsync(EntryViewModel vm)
    {
        var rawPath = vm.Entry.RepoUrl?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            ShowMessage?.Invoke("没有网盘路径", $"「{vm.Name}」还没有填写百度网盘路径，请点「编辑」补上。");
            return;
        }

        if (string.IsNullOrWhiteSpace(_services.Settings.BaiduAccessToken))
        {
            var goLogin = Confirm?.Invoke(
                "尚未登录百度网盘",
                $"下载「{vm.Name}」需要先登录百度网盘。\n是否立即跳转到「百度网盘」页面进行登录？") ?? false;
            if (goLogin)
            {
                await OpenBaiduPanAsync();
            }

            return;
        }

        if (!_activeBaiduDownloadIds.Add(vm.Entry.Id))
        {
            StatusText = $"「{vm.Name}」正在下载中，请稍候…";
            return;
        }

        var remotePath = BaiduPanService.NormalizeRemoteDir(rawPath);
        var isSingleFile = string.Equals(vm.Entry.Package, "file", StringComparison.OrdinalIgnoreCase);
        var saveRoot = ResolveBaiduDownloadDir();
        Directory.CreateDirectory(saveRoot);

        vm.MarkDownloading(true);
        vm.SetProgress(0, "正在读取网盘目录…");
        StatusText = $"正在扫描百度网盘「{vm.Name}」({remotePath})…";

        try
        {
            var parentDir = BaiduPanService.GetParentDir(remotePath);
            var itemName = remotePath == "/" ? "百度网盘" : Path.GetFileName(remotePath.TrimEnd('/'));
            List<BaiduDownloadTaskItem> tasks;

            if (isSingleFile)
            {
                var siblings = await _services.BaiduPan.ListFilesAsync(
                    _services.Settings,
                    parentDir,
                    () => _services.SaveSettings());
                var matched = siblings.FirstOrDefault(f =>
                                  string.Equals(BaiduPanService.NormalizeRemoteDir(f.Path), remotePath, StringComparison.OrdinalIgnoreCase))
                              ?? siblings.FirstOrDefault(f =>
                                  !f.IsDir && string.Equals(f.Name, itemName, StringComparison.OrdinalIgnoreCase));
                if (matched is null)
                {
                    throw new InvalidOperationException($"在百度网盘未找到文件：{remotePath}\n可能已被移动或删除。");
                }

                tasks = await _services.BaiduPan.CollectFilesRecursiveAsync(
                    _services.Settings,
                    new[] { matched },
                    parentDir,
                    () => _services.SaveSettings());
            }
            else
            {
                var dirEntry = new BaiduFileEntry
                {
                    Path = remotePath,
                    Name = itemName,
                    IsDir = true,
                };

                try
                {
                    tasks = await _services.BaiduPan.CollectFilesRecursiveAsync(
                        _services.Settings,
                        new[] { dirEntry },
                        parentDir,
                        () => _services.SaveSettings());
                }
                catch (InvalidOperationException) when (remotePath != "/")
                {
                    // 兼容用户手动填写的是单个文件路径：回退到父目录查找该文件
                    var siblings = await _services.BaiduPan.ListFilesAsync(
                        _services.Settings,
                        parentDir,
                        () => _services.SaveSettings());
                    var matched = siblings.FirstOrDefault(f =>
                        !f.IsDir && string.Equals(BaiduPanService.NormalizeRemoteDir(f.Path), remotePath, StringComparison.OrdinalIgnoreCase));
                    if (matched is null)
                    {
                        throw;
                    }

                    isSingleFile = true;
                    vm.Entry.Package = "file";
                    vm.RefreshFromEntry();
                    UpdateEntryReference(vm);
                    Persist();
                    tasks = await _services.BaiduPan.CollectFilesRecursiveAsync(
                        _services.Settings,
                        new[] { matched },
                        parentDir,
                        () => _services.SaveSettings());
                }
            }

            if (tasks.Count == 0)
            {
                StatusText = $"「{vm.Name}」对应的网盘目录下没有可下载的文件";
                ShowMessage?.Invoke("目录为空", $"网盘路径 {remotePath} 下没有找到可下载的文件。");
                return;
            }

            vm.SetProgress(0, $"获取 {tasks.Count} 个文件链接…");
            StatusText = $"正在获取「{vm.Name}」的 {tasks.Count} 个文件下载链接…";

            var dlinks = await _services.BaiduPan.GetDownloadLinksAsync(
                _services.Settings,
                tasks.Select(t => t.File.FsId).ToList(),
                () => _services.SaveSettings());

            var succeeded = 0;
            var skipped = 0;
            var failedList = new List<string>();

            for (var i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i];
                var fileIndex = i + 1;
                if (!dlinks.TryGetValue(task.File.FsId, out var dlink) || string.IsNullOrWhiteSpace(dlink))
                {
                    failedList.Add($"{task.File.Name}（未获取到下载链接）");
                    continue;
                }

                var targetPath = Path.Combine(saveRoot, task.RelativeLocalPath);
                var fileProgress = new Progress<BaiduTransferProgress>(p =>
                {
                    var overall = Math.Clamp(((fileIndex - 1) + p.Fraction) / tasks.Count, 0.0, 1.0);
                    if (!string.IsNullOrWhiteSpace(p.Message))
                    {
                        vm.SetProgress(overall, $"{fileIndex}/{tasks.Count} · {p.Message}");
                        StatusText = $"网盘下载「{vm.Name}」[{fileIndex}/{tasks.Count}] {task.File.Name} · {p.Message}";
                        return;
                    }

                    var speed = BaiduFileItemViewModel.FormatSpeed(p.BytesPerSecond);
                    var eta = BaiduFileItemViewModel.FormatEta(p.EstimatedRemaining);
                    var sizeInfo = p.TotalBytes is > 0
                        ? $"{BaiduFileItemViewModel.FormatSize(p.TransferredBytes)} / {BaiduFileItemViewModel.FormatSize(p.TotalBytes.Value)}"
                        : BaiduFileItemViewModel.FormatSize(p.TransferredBytes);
                    var rowSummary = string.IsNullOrWhiteSpace(speed)
                        ? $"{fileIndex}/{tasks.Count} · {p.Fraction:P0}"
                        : $"{fileIndex}/{tasks.Count} · {p.Fraction:P0} · {speed}";
                    vm.SetProgress(overall, rowSummary);

                    var detailTail = string.Join(" · ", new[] { sizeInfo, speed, eta }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    var resumeTag = p.IsResumed ? "续传 · " : string.Empty;
                    StatusText = $"网盘下载「{vm.Name}」[{fileIndex}/{tasks.Count}] {task.File.Name} ({resumeTag}{p.Fraction:P0} · {detailTail})";
                });

                StatusText = $"网盘下载「{vm.Name}」[{fileIndex}/{tasks.Count}] {task.File.Name} …";
                try
                {
                    var dlRes = await _services.BaiduPan.DownloadFileAsync(
                        _services.Settings,
                        dlink,
                        targetPath,
                        task.File.Size,
                        fileProgress,
                        () => _services.SaveSettings());
                    if (dlRes.SkippedExisting)
                    {
                        skipped++;
                    }
                    else
                    {
                        succeeded++;
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Write($"软件下载页下载百度网盘文件失败：{task.File.Path}", ex);
                    failedList.Add($"{task.File.Name}（{ex.Message}）");
                }
            }

            var safeFolderName = AssetMatcher.Sanitize(itemName);
            var folderLocalDir = !isSingleFile && !string.IsNullOrWhiteSpace(safeFolderName)
                ? Path.Combine(saveRoot, safeFolderName)
                : saveRoot;
            var openDir = Directory.Exists(folderLocalDir) ? folderLocalDir : saveRoot;
            var skippedText = skipped > 0 ? $"，跳过已存在 {skipped} 个" : string.Empty;

            if (failedList.Count == 0)
            {
                StatusText = $"「{vm.Name}」网盘下载完成：新下载 {succeeded} 个{skippedText}（{openDir}）";
                var openNow = Confirm?.Invoke(
                    "网盘下载完成",
                    $"「{vm.Name}」已下载完成（新下载 {succeeded} 个{skippedText}）。\n\n保存位置：\n{openDir}\n\n是否立即打开下载文件夹？") ?? false;
                if (openNow)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo { FileName = openDir, UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write("打开网盘下载目录失败", ex);
                    }
                }
            }
            else
            {
                StatusText = $"「{vm.Name}」网盘下载结束：成功 {succeeded} 个{skippedText}，失败 {failedList.Count} 个";
                ShowMessage?.Invoke(
                    "部分文件下载失败",
                    $"「{vm.Name}」成功 {succeeded} 个{skippedText}，失败 {failedList.Count} 个：\n" + string.Join("\n", failedList.Take(8)));
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"软件下载页百度网盘下载失败：{vm.Name} ({remotePath})", ex);
            StatusText = $"「{vm.Name}」网盘下载失败：{ex.Message}";
            ShowMessage?.Invoke("网盘下载失败", ex.Message);
        }
        finally
        {
            vm.MarkDownloading(false);
            _activeBaiduDownloadIds.Remove(vm.Entry.Id);
        }
    }

}