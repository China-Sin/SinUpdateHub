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
    // ---------- 增删改 ----------

    public Task AddEntryAsync()
    {
        var defaultSource = _currentPage == MainPage.Official ? SourceKind.Custom : SourceKind.GitHub;
        var created = EditEntryRequested?.Invoke(null, defaultSource);
        if (created is null)
        {
            return Task.CompletedTask;
        }

        if (string.IsNullOrWhiteSpace(created.Id))
        {
            created.Id = Guid.NewGuid().ToString("N");
        }

        var vm = new EntryViewModel(this, created);
        Entries.Add(vm);
        _services.Data.Entries.Add(created);
        Persist();
        RefreshStats();
        StatusText = created.Source.IsDownloadSource()
            ? $"已添加「{vm.Name}」到软件下载列表"
            : $"已添加「{vm.Name}」，点它卡片上的「检查」获取新版本";

        return Task.CompletedTask;
    }


    public void EditEntry(EntryViewModel vm)
    {
        var edited = EditEntryRequested?.Invoke(vm.Entry.Clone(), vm.Entry.Source);
        if (edited is null)
        {
            return;
        }

        var sourceChanged = edited.Source != vm.Entry.Source
                            || !string.Equals(edited.Package, vm.Entry.Package, StringComparison.Ordinal)
                            || edited.PackageIsRegex != vm.Entry.PackageIsRegex
                            || !string.Equals(edited.RepoUrl, vm.Entry.RepoUrl, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(edited.HomepageUrl, vm.Entry.HomepageUrl, StringComparison.OrdinalIgnoreCase);

        vm.Entry.CopyEditableFrom(edited);
        if (sourceChanged)
        {
            vm.Entry.LatestVersion = null;
            vm.Entry.MatchedAssetName = null;
            vm.Entry.DownloadUrl = null;
            vm.Entry.ReleasePageUrl = null;
            vm.Entry.LastError = null;
        }

        vm.RefreshFromEntry();
        vm.EvaluateState();
        UpdateEntryReference(vm);
        Persist();
        RefreshStats();
        StatusText = $"已保存「{vm.Name}」的修改";
    }

    public void DeleteEntry(EntryViewModel vm)
    {
        var ok = Confirm?.Invoke("删除条目", $"确定删除「{vm.Name}」吗？\n（只从清单移除，不会卸载软件）") ?? false;
        if (!ok)
        {
            return;
        }

        Entries.Remove(vm);
        _services.Data.Entries.RemoveAll(e => e.Id == vm.Entry.Id);
        Persist();
        RefreshStats();
        BackupPage.RefreshSummaryTexts();
        RaisePropertyChanged(nameof(IsEmpty));
        (CheckAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        StatusText = $"已删除「{vm.Name}」";
    }

    // ---------- 其他操作 ----------

    public void OpenInstallDir(EntryViewModel vm)
    {
        var dir = vm.Entry.InstallDir;
        if (string.IsNullOrWhiteSpace(dir) && vm.Entry.Source == SourceKind.BaiduPan)
        {
            var saveRoot = ResolveBaiduDownloadDir();
            var remotePath = BaiduPanService.NormalizeRemoteDir(vm.Entry.RepoUrl);
            var itemName = remotePath == "/" ? string.Empty : AssetMatcher.Sanitize(Path.GetFileName(remotePath.TrimEnd('/')));
            var isFile = string.Equals(vm.Entry.Package, "file", StringComparison.OrdinalIgnoreCase);
            var candidate = !isFile && !string.IsNullOrWhiteSpace(itemName)
                ? Path.Combine(saveRoot, itemName)
                : saveRoot;
            if (Directory.Exists(candidate))
            {
                dir = candidate;
            }
            else if (Directory.Exists(saveRoot))
            {
                dir = saveRoot;
            }
        }

        if (string.IsNullOrWhiteSpace(dir))
        {
            ShowMessage?.Invoke("没有安装目录", $"「{vm.Name}」还没有设置安装目录。\n可以点「编辑」→「自动识别」补上。");
            return;
        }

        if (!Directory.Exists(dir))
        {
            ShowMessage?.Invoke("目录不存在", $"目录不存在：\n{dir}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Write("打开安装目录失败", ex);
            ShowMessage?.Invoke("打开失败", ex.Message);
        }
    }

    /// <summary>
    /// 解析「下载页 / 发布页」地址：WinGet 优先官网（HomepageUrl）；GitHub 用 Releases；再兜底清单页。
    /// </summary>
    private static string? ResolvePageUrl(EntryViewModel vm)
    {
        var url = !string.IsNullOrWhiteSpace(vm.Entry.HomepageUrl)
            ? vm.Entry.HomepageUrl
            : vm.Entry.ReleasePageUrl;

        if (string.IsNullOrWhiteSpace(url) && vm.Entry.Source == SourceKind.GitHub)
        {
            var parsed = AssetMatcher.ParseGitHubRepo(vm.Entry.RepoUrl);
            if (parsed is not null)
            {
                url = $"https://github.com/{parsed.Value.Owner}/{parsed.Value.Repo}/releases";
            }
        }

        if (string.IsNullOrWhiteSpace(url) && vm.Entry.Source == SourceKind.WinGet
            && !string.IsNullOrWhiteSpace(vm.Entry.Package))
        {
            var segments = vm.Entry.Package.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length > 0)
            {
                var path = "manifests/" + char.ToLowerInvariant(segments[0][0]) + "/" + string.Join("/", segments);
                url = "https://github.com/microsoft/winget-pkgs/tree/master/" + path;
            }
        }

        return string.IsNullOrWhiteSpace(url) ? null : url;
    }

    /// <summary>静默打开下载页（更新失败后自动调用）。</summary>
    private void OpenDownloadPageQuietly(EntryViewModel vm)
    {
        var url = ResolvePageUrl(vm);
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            AppLog.Write($"更新失败后已自动打开下载页：{url}");
        }
        catch (Exception ex)
        {
            AppLog.Write("自动打开下载页失败", ex);
        }
    }

    public void OpenReleasePage(EntryViewModel vm)
    {
        if (vm.Entry.Source == SourceKind.BaiduPan)
        {
            var rawPath = vm.Entry.RepoUrl?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                ShowMessage?.Invoke("没有网盘路径", $"「{vm.Name}」还没有填写百度网盘路径，请点「编辑」补上。");
                return;
            }

            var normalized = BaiduPanService.NormalizeRemoteDir(rawPath);
            var targetDir = string.Equals(vm.Entry.Package, "file", StringComparison.OrdinalIgnoreCase)
                ? BaiduPanService.GetParentDir(normalized)
                : normalized;
            SetPage(MainPage.BaiduPan);
            _ = NavigateBaiduPanDirAsync(targetDir);
            return;
        }

        // WinGet 条目：优先打开软件官网（清单链接过期时可直接手动下载）；GitHub 用 Releases
        var url = ResolvePageUrl(vm);

        // WinGet 来源：直接打开该包在 winget-pkgs 里的清单目录（没检查过也能打开）
        if (string.IsNullOrWhiteSpace(url) && vm.Entry.Source == SourceKind.WinGet
            && !string.IsNullOrWhiteSpace(vm.Entry.Package))
        {
            var id = vm.Entry.Package.Trim();
            var segments = id.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (segments.Length > 0)
            {
                var path = "manifests/" + char.ToLowerInvariant(segments[0][0]) + "/" + string.Join("/", segments);
                url = "https://github.com/microsoft/winget-pkgs/tree/master/" + path;
            }
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            ShowMessage?.Invoke("没有发布页", "还没有检查过该软件，或来源不支持发布页。");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Write("打开发布页失败", ex);
            ShowMessage?.Invoke("打开失败", ex.Message);
        }
    }

    public void CopyInfo(EntryViewModel vm)
    {
        var e = vm.Entry;
        var text = string.Join(Environment.NewLine,
            $"项目名称：{e.Name}",
            $"包：{e.Package}",
            $"版本：{e.CurrentVersion}",
            $"新版本：{e.LatestVersion}",
            $"安装目录：{e.InstallDir}",
            $"来源：{vm.SourceText}",
            e.Source switch
            {
                SourceKind.GitHub => $"仓库：{e.RepoUrl}",
                SourceKind.BaiduPan => $"网盘路径：{e.RepoUrl}",
                SourceKind.Custom => $"下载页：{e.HomepageUrl}",
                _ => string.Empty,
            });

        try
        {
            Clipboard.SetText(text.TrimEnd());
            StatusText = $"已复制「{e.Name}」的信息到剪贴板";
        }
        catch (Exception ex)
        {
            AppLog.Write("复制失败", ex);
        }
    }

    /// <summary>改选 GitHub Assets 里的安装包。</summary>
    public async Task ChooseAssetAsync(EntryViewModel vm)
    {
        if (vm.Entry.Source.IsDownloadSource())
        {
            var msg = vm.Entry.Source == SourceKind.BaiduPan
                ? $"「{vm.Name}」是百度网盘来源，请直接点「网盘下载」下载到本地，或点「更多操作 → 打开网盘目录」查看。"
                : $"「{vm.Name}」是官网/手动来源，没有可选的安装包；请直接点「打开网页」前往官网下载。";
            ShowMessage?.Invoke("无需改选安装包", msg);
            return;
        }

        try
        {
            IsBusy = true;
            BusyText = "正在获取候选安装包…";
            IUpdateSourceProvider provider = vm.Entry.Source == SourceKind.GitHub ? _services.GitHub : _services.Winget;
            AvailableUpdate update;
            try
            {
                update = await provider.GetLatestAsync(vm.Entry);
            }
            catch (UpdateSourceException) when (vm.Entry.Source == SourceKind.GitHub && !string.IsNullOrWhiteSpace(vm.Entry.Package))
            {
                var fallbackEntry = vm.Entry.Clone();
                fallbackEntry.Package = string.Empty;
                fallbackEntry.PackageIsRegex = false;
                update = await provider.GetLatestAsync(fallbackEntry);
            }

            if (update.Candidates.Count == 0)
            {
                ShowMessage?.Invoke("没有候选安装包", "没有解析到任何候选安装包。");
                return;
            }

            var picked = ChooseAssetRequested?.Invoke(update);
            if (picked is null)
            {
                return;
            }

            vm.Entry.MatchedAssetName = picked.Name;
            vm.Entry.DownloadUrl = picked.Url;
            vm.ExpectedAssetSha256 = picked.Sha256;
            vm.Entry.LatestVersion = update.Version;
            vm.Entry.ReleasePageUrl = update.ReleasePageUrl;
            vm.Entry.LastError = null;
            vm.Entry.LastCheckedAt = DateTimeOffset.Now;
            vm.RefreshFromEntry();
            vm.EvaluateState();
            UpdateEntryReference(vm);
            Persist();
            RefreshStats();
            StatusText = $"已改用安装包：{picked.Name}";
        }
        catch (Exception ex)
        {
            AppLog.Write("改选安装包失败", ex);
            ShowMessage?.Invoke("获取候选包失败", ex.Message);
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    private void SelectFilter(object? parameter)
    {
        if (parameter is not FilterChip chip)
        {
            return;
        }

        _filter = chip.Value;
        foreach (var item in Filters)
        {
            item.IsSelected = item.Value == _filter;
        }

        EntriesView.Refresh();
    }

    /// <summary>来源筛选（全部 / GitHub / WinGet）。</summary>
    private void SelectSource(object? parameter)
    {
        if (parameter is not SourceFilterChip chip)
        {
            return;
        }

        _sourceFilter = chip.Value;
        foreach (var item in SourceFilters)
        {
            item.IsSelected = item.Value == _sourceFilter;
        }

        EntriesView.Refresh();
    }

    /// <summary>软件下载页来源筛选（全部来源 / 官网 / 网盘）。</summary>
    private void SelectDownloadSource(object? parameter)
    {
        if (parameter is not SourceFilterChip chip)
        {
            return;
        }

        _downloadSourceFilter = chip.Value;
        foreach (var item in DownloadSourceFilters)
        {
            item.IsSelected = item.Value == _downloadSourceFilter;
        }

        EntriesView.Refresh();
    }

    /// <summary>按指定列与方向排序软件列表（支持项目名称、状态、来源；direction=null 恢复默认顺序）。</summary>
    public void ApplySort(string? sortMember, ListSortDirection? direction)
    {
        if (EntriesView is ListCollectionView lcv)
        {
            lcv.CustomSort = string.IsNullOrWhiteSpace(sortMember) || direction is null
                ? null
                : new EntrySortComparer(sortMember, direction.Value);
            return;
        }

        EntriesView.SortDescriptions.Clear();
        if (!string.IsNullOrWhiteSpace(sortMember) && direction is not null)
        {
            EntriesView.SortDescriptions.Add(new SortDescription(sortMember, direction.Value));
        }
    }

    private sealed class EntrySortComparer : System.Collections.IComparer
    {
        private readonly string _member;
        private readonly int _sign;

        public EntrySortComparer(string member, ListSortDirection direction)
        {
            _member = member;
            _sign = direction == ListSortDirection.Ascending ? 1 : -1;
        }

        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is not EntryViewModel a || y is not EntryViewModel b)
            {
                return 0;
            }

            var cmp = _member switch
            {
                nameof(EntryViewModel.Name) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
                nameof(EntryViewModel.SourceText) => StringComparer.CurrentCultureIgnoreCase.Compare(a.SourceText, b.SourceText),
                nameof(EntryViewModel.StateSortOrder) => a.StateSortOrder.CompareTo(b.StateSortOrder),
                _ => 0,
            };

            if (cmp != 0)
            {
                return cmp * _sign;
            }

            // 同来源/同状态时按项目名称升序保持稳定整齐
            return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        }
    }

    // ---------- 内部 ----------

    private bool FilterPredicate(object obj)
    {
        if (obj is not EntryViewModel vm)
        {
            return false;
        }

        if (!BelongsToCurrentListPage(vm))
        {
            return false;
        }

        var stateOk = _filter switch
        {
            AppFilter.All => true,
            AppFilter.Updatable => vm.State == UpdateState.UpdateAvailable,
            AppFilter.Latest => vm.State == UpdateState.UpToDate,
            AppFilter.Failed => vm.State == UpdateState.Failed,
            AppFilter.Unknown => vm.State == UpdateState.Unknown,
            _ => true,
        };

        if (!stateOk)
        {
            return false;
        }

        if (ShowSourceFilters && _sourceFilter is not null && vm.Entry.Source != _sourceFilter.Value)
        {
            return false;
        }

        if (_currentPage == MainPage.Official && _downloadSourceFilter is not null && vm.Entry.Source != _downloadSourceFilter.Value)
        {
            return false;
        }

        var search = _searchText.Trim().ToLowerInvariant();
        return search.Length == 0 || vm.SearchBlob.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshStats()
    {
        var pageEntries = Entries.Where(BelongsToCurrentListPage).ToList();

        TotalCount = pageEntries.Count;
        UpdatableCount = pageEntries.Count(e => e.State == UpdateState.UpdateAvailable);
        LatestCount = pageEntries.Count(e => e.State == UpdateState.UpToDate);
        FailedCount = pageEntries.Count(e => e.State == UpdateState.Failed);
        UnknownCount = pageEntries.Count(e => e.State == UpdateState.Unknown);
        InstalledCount = pageEntries.Count(e => !e.IsNotInstalled);
        NotInstalledCount = pageEntries.Count(e => e.IsNotInstalled);

        Filters[0].Count = TotalCount;
        Filters[1].Count = UpdatableCount;
        Filters[2].Count = LatestCount;
        Filters[3].Count = FailedCount;
        Filters[4].Count = UnknownCount;

        var last = pageEntries.Select(e => e.Entry.LastCheckedAt).Where(t => t is not null).Max();
        LastCheckText = last is null ? "尚未检查" : "上次检查 " + last.Value.LocalDateTime.ToString("MM-dd HH:mm");

        RaisePropertyChanged(nameof(IsEmpty));
        (CheckAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        EntriesView.Refresh();
    }

    private void Persist()
    {
        try
        {
            _services.SaveData();
        }
        catch (Exception ex)
        {
            AppLog.Write("保存清单失败", ex);
        }
    }

    /// <summary>把界面上的快照同步回数据集合里的对象（EntryViewModel.Entry 与 AppData.Entries 中的引用可能已不一致）。</summary>
    private void UpdateEntryReference(EntryViewModel vm)
    {
        var index = _services.Data.Entries.FindIndex(e => e.Id == vm.Entry.Id);
        if (index < 0)
        {
            _services.Data.Entries.Add(vm.Entry);
            return;
        }

        _services.Data.Entries[index] = vm.Entry;
    }

    internal static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }
}