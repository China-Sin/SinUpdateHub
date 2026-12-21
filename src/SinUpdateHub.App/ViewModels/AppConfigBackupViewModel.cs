using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using SinUpdateHub.Core.Models;
using SinUpdateHub.Core.Services;

namespace SinUpdateHub.App.ViewModels;

/// <summary>单条软件配置规则在列表中的展示项。</summary>
public sealed class AppConfigProfileRowViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isDetected;
    private int _fileCount;
    private long _totalBytes;
    private int _registryKeyCount;
    private int _skippedLargeFileCount;
    private bool _isRunning;
    private string _runningProcessText = string.Empty;
    private string _primaryRootPath = string.Empty;

    public AppConfigProfileRowViewModel(AppConfigProfile profile)
    {
        Profile = profile;
    }

    public AppConfigProfile Profile { get; }

    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string Category => Profile.Category;
    public bool IsBuiltIn => Profile.IsBuiltIn;
    public bool IsCustom => !Profile.IsBuiltIn;
    public string Notes => Profile.Notes;
    public bool HasNotes => !string.IsNullOrWhiteSpace(Profile.Notes);
    public bool HasSensitivePatterns => Profile.SensitivePatterns.Count > 0;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsDetected
    {
        get => _isDetected;
        set
        {
            if (SetProperty(ref _isDetected, value))
            {
                OnPropertyChanged(nameof(StatusSummary));
            }
        }
    }

    public int FileCount
    {
        get => _fileCount;
        set
        {
            if (SetProperty(ref _fileCount, value))
            {
                OnPropertyChanged(nameof(StatusSummary));
            }
        }
    }

    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            if (SetProperty(ref _totalBytes, value))
            {
                OnPropertyChanged(nameof(StatusSummary));
            }
        }
    }

    public int RegistryKeyCount
    {
        get => _registryKeyCount;
        set
        {
            if (SetProperty(ref _registryKeyCount, value))
            {
                OnPropertyChanged(nameof(StatusSummary));
            }
        }
    }

    public int SkippedLargeFileCount
    {
        get => _skippedLargeFileCount;
        set
        {
            if (SetProperty(ref _skippedLargeFileCount, value))
            {
                OnPropertyChanged(nameof(StatusSummary));
            }
        }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set => SetProperty(ref _isRunning, value);
    }

    public string RunningProcessText
    {
        get => _runningProcessText;
        set => SetProperty(ref _runningProcessText, value);
    }

    public string PrimaryRootPath
    {
        get => _primaryRootPath;
        set
        {
            if (SetProperty(ref _primaryRootPath, value))
            {
                OnPropertyChanged(nameof(CanOpenFolder));
            }
        }
    }

    public bool CanOpenFolder => !string.IsNullOrWhiteSpace(PrimaryRootPath) && Directory.Exists(PrimaryRootPath);

    public string StatusSummary
    {
        get
        {
            if (!IsDetected)
            {
                return "未检测到";
            }

            var parts = new List<string>();
            if (FileCount > 0)
            {
                parts.Add($"{FileCount} 文件 · {AppConfigBackupService.FormatBytes(TotalBytes)}");
            }

            if (RegistryKeyCount > 0)
            {
                parts.Add($"{RegistryKeyCount} 注册表");
            }

            if (SkippedLargeFileCount > 0)
            {
                parts.Add($"跳过 {SkippedLargeFileCount} 大文件");
            }

            return string.Join(" · ", parts);
        }
    }

    public string RowToolTip => HasNotes ? $"{Name}\n{StatusSummary}\n\n说明：{Notes}" : $"{Name}\n{StatusSummary}";

    public void ApplyScan(AppConfigScanResult scan)
    {
        IsDetected = scan.IsDetected;
        FileCount = scan.FileCount;
        TotalBytes = scan.TotalBytes;
        RegistryKeyCount = scan.DetectedRegistryKeys.Count;
        SkippedLargeFileCount = scan.SkippedLargeFileCount;
        IsRunning = scan.IsRunning;
        RunningProcessText = scan.IsRunning ? $"运行中：{string.Join(", ", scan.RunningProcesses)}" : string.Empty;
        PrimaryRootPath = scan.DetectedRoots.FirstOrDefault()
                          ?? scan.Profile.Paths.Select(p => AppConfigBackupService.ExpandLogicalRoot(p.Root))
                              .FirstOrDefault(Directory.Exists)
                          ?? string.Empty;
    }
}

/// <summary>备份包内单款软件的选择性还原行。</summary>
public sealed class ArchiveRestoreItemRow : ObservableObject
{
    private bool _isSelected = true;

    public ArchiveRestoreItemRow(AppConfigArchiveItem item)
    {
        Item = item;
    }

    public AppConfigArchiveItem Item { get; }

    public string ProfileId => Item.ProfileId;
    public string ProfileName => Item.ProfileName;
    public string Notes => Item.Notes;
    public bool HasNotes => !string.IsNullOrWhiteSpace(Item.Notes);

    public string DetailText
    {
        get
        {
            var parts = new List<string>();
            if (Item.FileCount > 0)
            {
                parts.Add($"{Item.FileCount} 文件 ({AppConfigBackupService.FormatBytes(Item.TotalBytes)})");
            }

            if (Item.RegistrySnapshots.Count > 0)
            {
                parts.Add($"{Item.RegistrySnapshots.Count} 注册表");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>软件配置备份与安全还原页面 ViewModel。</summary>
public sealed class AppConfigBackupViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly List<AppConfigProfileRowViewModel> _allRows = new();

    private bool _isBusy;
    private string _statusMessage = "点击「扫描本机」自动检测 OBS、PR、Wave Link 等常用软件配置。";
    private string _searchText = string.Empty;
    private bool _onlyDetected = true;
    private bool _excludeSensitive;
    private int _packageSourceIndex; // 0=本地, 1=WebDAV云端, 2=回滚快照
    private AppConfigBackupPackageInfo? _selectedPackage;
    private string _inspectedArchivePath = string.Empty;
    private string _inspectedManifestHeader = "在上方选择一个备份包后，可查看明细并勾选还原。";
    private bool _hasScannedOnce;

    public AppConfigBackupViewModel(AppServices services)
    {
        _services = services;

        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsBusy);
        SelectAllVisibleCommand = new RelayCommand(() => SetAllVisibleSelected(true));
        ClearSelectionCommand = new RelayCommand(() => SetAllVisibleSelected(false));
        AddCustomProfileCommand = new RelayCommand(AddCustomProfile, () => !IsBusy);
        EditCustomProfileCommand = new RelayCommand(EditCustomProfile, p => !IsBusy && p is AppConfigProfileRowViewModel { IsCustom: true });
        DeleteCustomProfileCommand = new RelayCommand(DeleteCustomProfile, p => !IsBusy && p is AppConfigProfileRowViewModel { IsCustom: true });
        OpenProfileFolderCommand = new RelayCommand(OpenProfileFolder);

        BackupLocalCommand = new AsyncRelayCommand(BackupLocalAsync, () => !IsBusy && SelectedRowCount > 0);
        BackupExportToFileCommand = new AsyncRelayCommand(BackupExportToFileAsync, () => !IsBusy && SelectedRowCount > 0);
        BackupWebDavCommand = new AsyncRelayCommand(BackupWebDavAsync, () => !IsBusy && SelectedRowCount > 0);

        RefreshPackagesCommand = new AsyncRelayCommand(RefreshPackagesAsync, () => !IsBusy);
        ImportExternalZipCommand = new AsyncRelayCommand(ImportExternalZipAsync, () => !IsBusy);
        RestoreSelectedCommand = new AsyncRelayCommand(RestoreSelectedAsync, () => !IsBusy && ArchiveItems.Any(i => i.IsSelected));
        DeletePackageCommand = new AsyncRelayCommand(DeletePackageAsync, () => !IsBusy && SelectedPackage is not null);
        OpenBackupFolderCommand = new RelayCommand(OpenBackupFolder);

        ReloadProfilesFromCatalog();
        RefreshLocalPackagesOnly();
    }

    // ---------- 界面弹窗回调（由 MainWindow 注入） ----------

    public Action<string, string>? ShowMessage { get; set; }
    public Func<string, string, bool>? Confirm { get; set; }
    public Func<AppConfigProfile?, AppConfigProfile?>? EditProfileRequested { get; set; }
    public Func<string, string?>? PickSaveZipRequested { get; set; }
    public Func<string?>? PickOpenZipRequested { get; set; }

    // ---------- 集合与绑定属性 ----------

    public ObservableCollection<AppConfigProfileRowViewModel> VisibleProfiles { get; } = new();
    public ObservableCollection<AppConfigBackupPackageInfo> Packages { get; } = new();
    public ObservableCollection<ArchiveRestoreItemRow> ArchiveItems { get; } = new();

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseCanExecuteAll();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyProfileFilter();
            }
        }
    }

    public bool OnlyDetected
    {
        get => _onlyDetected;
        set
        {
            if (SetProperty(ref _onlyDetected, value))
            {
                ApplyProfileFilter();
            }
        }
    }

    public bool ExcludeSensitive
    {
        get => _excludeSensitive;
        set
        {
            if (SetProperty(ref _excludeSensitive, value) && _hasScannedOnce && !IsBusy)
            {
                _ = ScanAsync();
            }
        }
    }

    /// <summary>0=本地备份, 1=WebDAV 云端, 2=还原前回滚快照。</summary>
    public int PackageSourceIndex
    {
        get => _packageSourceIndex;
        set
        {
            if (SetProperty(ref _packageSourceIndex, value))
            {
                _ = RefreshPackagesAsync();
            }
        }
    }

    public AppConfigBackupPackageInfo? SelectedPackage
    {
        get => _selectedPackage;
        set
        {
            if (SetProperty(ref _selectedPackage, value))
            {
                RaiseCanExecuteAll();
                _ = InspectSelectedPackageAsync();
            }
        }
    }

    public string InspectedManifestHeader
    {
        get => _inspectedManifestHeader;
        private set => SetProperty(ref _inspectedManifestHeader, value);
    }

    public int SelectedRowCount => _allRows.Count(r => r.IsSelected);

    public string SelectionSummaryText
    {
        get
        {
            var selected = _allRows.Where(r => r.IsSelected).ToList();
            var detectedCount = _allRows.Count(r => r.IsDetected);
            var bytes = selected.Sum(r => r.TotalBytes);
            return $"已检测到 {detectedCount} / {_allRows.Count} 款软件 · 已勾选 {selected.Count} 项（预计 {AppConfigBackupService.FormatBytes(bytes)}）";
        }
    }

    // ---------- 命令 ----------

    public ICommand ScanCommand { get; }
    public ICommand SelectAllVisibleCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand AddCustomProfileCommand { get; }
    public ICommand EditCustomProfileCommand { get; }
    public ICommand DeleteCustomProfileCommand { get; }
    public ICommand OpenProfileFolderCommand { get; }

    public ICommand BackupLocalCommand { get; }
    public ICommand BackupExportToFileCommand { get; }
    public ICommand BackupWebDavCommand { get; }

    public ICommand RefreshPackagesCommand { get; }
    public ICommand ImportExternalZipCommand { get; }
    public ICommand RestoreSelectedCommand { get; }
    public ICommand DeletePackageCommand { get; }
    public ICommand OpenBackupFolderCommand { get; }

    // ---------- 页面生命周期 ----------

    public async Task OnNavigatedToAsync()
    {
        if (!_hasScannedOnce && !IsBusy)
        {
            await ScanAsync();
        }
    }

    public void ReloadProfilesFromCatalog()
    {
        var prevSelected = _allRows.Where(r => r.IsSelected).Select(r => r.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _allRows.Clear();
        var profiles = _services.AppConfigBackup.GetAllProfiles(_services.Data.CustomConfigProfiles);
        foreach (var p in profiles)
        {
            var row = new AppConfigProfileRowViewModel(p)
            {
                IsSelected = prevSelected.Contains(p.Id),
            };
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppConfigProfileRowViewModel.IsSelected))
                {
                    OnPropertyChanged(nameof(SelectedRowCount));
                    OnPropertyChanged(nameof(SelectionSummaryText));
                    RaiseCanExecuteAll();
                }
            };
            _allRows.Add(row);
        }

        ApplyProfileFilter();
    }

    public async Task ScanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = "正在扫描本机常用软件配置文件与注册表…";
        try
        {
            ReloadProfilesFromCatalog();
            var profiles = _allRows.Select(r => r.Profile).ToList();
            var results = await _services.AppConfigBackup.ScanAllAsync(profiles, ExcludeSensitive);
            var map = results.ToDictionary(r => r.Profile.Id, StringComparer.OrdinalIgnoreCase);

            foreach (var row in _allRows)
            {
                if (map.TryGetValue(row.Id, out var scan))
                {
                    row.ApplyScan(scan);
                    if (!_hasScannedOnce)
                    {
                        row.IsSelected = scan.IsDetected;
                    }
                    else if (!scan.IsDetected)
                    {
                        row.IsSelected = false;
                    }
                }
            }

            _hasScannedOnce = true;
            ApplyProfileFilter();
            var detected = _allRows.Count(r => r.IsDetected);
            var running = _allRows.Where(r => r.IsDetected && r.IsRunning).Select(r => r.Name).ToList();
            StatusMessage = running.Count > 0
                ? $"扫描完成：检测到 {detected} 款软件配置（注意：{string.Join("、", running)} 正在运行，还原前建议先关闭）"
                : $"扫描完成：检测到 {detected} 款软件配置，已自动勾选。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"扫描失败：{ex.Message}";
            AppLog.Write("扫描软件配置失败", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyProfileFilter()
    {
        var query = (SearchText ?? string.Empty).Trim();
        VisibleProfiles.Clear();

        foreach (var row in _allRows)
        {
            if (OnlyDetected && _hasScannedOnce && !row.IsDetected && !row.IsCustom)
            {
                continue;
            }

            if (query.Length > 0
                && !row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !row.Notes.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            VisibleProfiles.Add(row);
        }

        OnPropertyChanged(nameof(SelectedRowCount));
        OnPropertyChanged(nameof(SelectionSummaryText));
        RaiseCanExecuteAll();
    }

    private void SetAllVisibleSelected(bool value)
    {
        foreach (var row in VisibleProfiles)
        {
            if (!value || row.IsDetected || !_hasScannedOnce)
            {
                row.IsSelected = value;
            }
        }
    }

    // ---------- 自定义规则增删改 ----------

    private void AddCustomProfile()
    {
        var edited = EditProfileRequested?.Invoke(null);
        if (edited is null)
        {
            return;
        }

        edited.IsBuiltIn = false;
        if (string.IsNullOrWhiteSpace(edited.Id))
        {
            edited.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        }

        _services.Data.CustomConfigProfiles.Add(edited);
        _services.SaveData();
        _ = ScanAsync();
    }

    private void EditCustomProfile(object? param)
    {
        if (param is not AppConfigProfileRowViewModel row || !row.IsCustom)
        {
            return;
        }

        var edited = EditProfileRequested?.Invoke(row.Profile.Clone());
        if (edited is null)
        {
            return;
        }

        edited.IsBuiltIn = false;
        var idx = _services.Data.CustomConfigProfiles.FindIndex(
            p => p.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _services.Data.CustomConfigProfiles[idx] = edited;
            _services.SaveData();
            _ = ScanAsync();
        }
    }

    private void DeleteCustomProfile(object? param)
    {
        if (param is not AppConfigProfileRowViewModel row || !row.IsCustom)
        {
            return;
        }

        var ok = Confirm?.Invoke("删除自定义规则", $"确定删除自定义配置规则「{row.Name}」吗？（不会删除已生成的备份包）") ?? false;
        if (!ok)
        {
            return;
        }

        _services.Data.CustomConfigProfiles.RemoveAll(
            p => p.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        _services.SaveData();
        _ = ScanAsync();
    }

    private static void OpenProfileFolder(object? param)
    {
        if (param is not AppConfigProfileRowViewModel row || !row.CanOpenFolder)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = row.PrimaryRootPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Write("打开配置目录失败", ex);
        }
    }

    // ---------- 备份执行 ----------

    private List<AppConfigProfile> GetSelectedProfiles()
        => _allRows.Where(r => r.IsSelected).Select(r => r.Profile).ToList();

    private async Task BackupLocalAsync()
    {
        await RunBackupCoreAsync(targetZipPath: null, uploadWebDav: false);
    }

    private async Task BackupExportToFileAsync()
    {
        var defaultName = $"configs-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
        var path = PickSaveZipRequested?.Invoke(defaultName);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await RunBackupCoreAsync(targetZipPath: path, uploadWebDav: false);
    }

    private async Task BackupWebDavAsync()
    {
        if (!_services.Settings.IsWebDavConfigured)
        {
            ShowMessage?.Invoke("未配置 WebDAV", "请先在左侧「备份与恢复」页面填好 WebDAV 地址、账号和应用密码后再上传。");
            return;
        }

        await RunBackupCoreAsync(targetZipPath: null, uploadWebDav: true);
    }

    private async Task RunBackupCoreAsync(string? targetZipPath, bool uploadWebDav)
    {
        var selected = GetSelectedProfiles();
        if (selected.Count == 0)
        {
            StatusMessage = "请先勾选至少一个要备份的软件。";
            return;
        }

        IsBusy = true;
        StatusMessage = $"正在打包 {selected.Count} 款软件的配置…";
        try
        {
            var result = await _services.AppConfigBackup.CreateBackupArchiveAsync(
                selected,
                targetZipPath,
                ExcludeSensitive);

            if (!result.Ok)
            {
                StatusMessage = $"备份失败：{result.Message}";
                ShowMessage?.Invoke("配置备份失败", result.Message);
                return;
            }

            if (uploadWebDav)
            {
                StatusMessage = "本地打包完成，正在上传到 WebDAV（app-configs/）…";
                var upload = await _services.WebDav.UploadConfigBackupAsync(_services.Settings, result.ArchivePath);
                if (!upload.Ok)
                {
                    StatusMessage = $"本地备份成功，但 WebDAV 上传失败：{upload.Message}";
                    ShowMessage?.Invoke("WebDAV 上传失败", $"{result.Message}\n\n但上传 WebDAV 失败：{upload.Message}");
                }
                else
                {
                    StatusMessage = $"{result.Message} · {upload.Message}";
                }
            }
            else
            {
                StatusMessage = $"{result.Message} → {result.ArchivePath}";
            }

            if (result.Warnings.Count > 0)
            {
                ShowMessage?.Invoke(
                    "备份完成（含提示）",
                    StatusMessage + "\n\n注意事项：\n• " + string.Join("\n• ", result.Warnings.Take(10)));
            }

            await RefreshPackagesCoreAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"备份异常：{ex.Message}";
            AppLog.Write("执行软件配置备份异常", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------- 备份包列表与还原 ----------

    private void RefreshLocalPackagesOnly()
    {
        Packages.Clear();
        foreach (var pkg in _services.AppConfigBackup.ListLocalPackages(rollback: PackageSourceIndex == 2))
        {
            Packages.Add(pkg);
        }
    }

    public async Task RefreshPackagesAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await RefreshPackagesCoreAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshPackagesCoreAsync()
    {
        Packages.Clear();
        ArchiveItems.Clear();
        _inspectedArchivePath = string.Empty;
        InspectedManifestHeader = "在上方选择一个备份包后，可查看明细并勾选还原。";

        if (PackageSourceIndex == 1)
        {
            if (!_services.Settings.IsWebDavConfigured)
            {
                StatusMessage = "WebDAV 尚未配置，请先在「备份与恢复」页配置连接。";
                return;
            }

            StatusMessage = "正在拉取 WebDAV 云端软件配置备份列表…";
            try
            {
                var remote = await _services.WebDav.ListConfigBackupsAsync(_services.Settings);
                foreach (var pkg in remote)
                {
                    Packages.Add(pkg);
                }

                StatusMessage = remote.Count == 0
                    ? "WebDAV 云端暂无软件配置备份包（app-configs/）。"
                    : $"已加载 {remote.Count} 个 WebDAV 云端配置备份包。";
            }
            catch (Exception ex)
            {
                StatusMessage = $"拉取 WebDAV 列表失败：{ex.Message}";
            }
        }
        else
        {
            var isRollback = PackageSourceIndex == 2;
            var local = _services.AppConfigBackup.ListLocalPackages(rollback: isRollback);
            foreach (var pkg in local)
            {
                Packages.Add(pkg);
            }

            StatusMessage = local.Count == 0
                ? (isRollback ? "暂无还原前回滚快照。" : "本地暂无配置备份包，点击上方「备份到本地」即可创建。")
                : $"已加载 {local.Count} 个{(isRollback ? "回滚快照" : "本地备份包")}。";
        }
    }

    private async Task InspectSelectedPackageAsync()
    {
        ArchiveItems.Clear();
        _inspectedArchivePath = string.Empty;

        var pkg = SelectedPackage;
        if (pkg is null)
        {
            InspectedManifestHeader = "在上方选择一个备份包后，可查看明细并勾选还原。";
            RaiseCanExecuteAll();
            return;
        }

        if (pkg.IsRemote)
        {
            InspectedManifestHeader = $"云端包：{pkg.FileName}（点击下方「还原选中软件」时自动下载并解析，或先下载预览）";
            await DownloadAndInspectRemotePackageAsync(pkg);
            return;
        }

        LoadManifestFromLocalZip(pkg.Location);
    }

    private async Task DownloadAndInspectRemotePackageAsync(AppConfigBackupPackageInfo pkg)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = $"正在从 WebDAV 下载 {pkg.FileName} 以预览内容…";
        try
        {
            var cacheDir = Path.Combine(AppPaths.ConfigBackupsDir, "remote-cache");
            var localPath = Path.Combine(cacheDir, pkg.FileName);
            await _services.WebDav.DownloadConfigBackupAsync(_services.Settings, pkg.FileName, localPath);
            LoadManifestFromLocalZip(localPath);
            StatusMessage = $"已拉取云端备份包 {pkg.FileName}，勾选软件后即可还原。";
        }
        catch (Exception ex)
        {
            InspectedManifestHeader = $"无法拉取云端包：{ex.Message}";
            StatusMessage = $"下载云端备份包失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ImportExternalZipAsync()
    {
        var zipPath = PickOpenZipRequested?.Invoke();
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            return;
        }

        SelectedPackage = null;
        LoadManifestFromLocalZip(zipPath);
        await Task.CompletedTask;
    }

    private void LoadManifestFromLocalZip(string zipPath)
    {
        ArchiveItems.Clear();
        try
        {
            var manifest = _services.AppConfigBackup.InspectArchive(zipPath);
            _inspectedArchivePath = zipPath;
            InspectedManifestHeader =
                $"备份时间：{manifest.CreatedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss} · 来源：{manifest.MachineName} ({manifest.UserName})"
                + (manifest.SensitiveExcluded ? " · 已排除敏感凭证" : string.Empty);

            foreach (var item in manifest.Items)
            {
                var row = new ArchiveRestoreItemRow(item);
                row.PropertyChanged += (_, _) => RaiseCanExecuteAll();
                ArchiveItems.Add(row);
            }
        }
        catch (Exception ex)
        {
            _inspectedArchivePath = string.Empty;
            InspectedManifestHeader = $"解析备份包失败：{ex.Message}";
        }

        RaiseCanExecuteAll();
    }

    private async Task RestoreSelectedAsync()
    {
        if (string.IsNullOrWhiteSpace(_inspectedArchivePath) || !File.Exists(_inspectedArchivePath))
        {
            ShowMessage?.Invoke("无法还原", "请先选择一个有效的配置备份包。");
            return;
        }

        var selectedItems = ArchiveItems.Where(i => i.IsSelected).ToList();
        if (selectedItems.Count == 0)
        {
            ShowMessage?.Invoke("未选择软件", "请至少勾选一个要还原的软件。");
            return;
        }

        // 检查目标软件是否正在运行，防止退出时旧内存配置覆盖刚还原的文件
        var runningApps = new List<string>();
        foreach (var item in selectedItems)
        {
            var running = AppConfigBackupService.FindRunningProcesses(item.Item.ProcessNames);
            if (running.Count > 0)
            {
                runningApps.Add($"{item.ProfileName} ({string.Join(", ", running)})");
            }
        }

        var names = string.Join("、", selectedItems.Select(i => i.ProfileName));
        var warnRunning = runningApps.Count > 0
            ? $"\n\n⚠ 检测到以下软件正在运行：\n• {string.Join("\n• ", runningApps)}\n强烈建议先关闭这些软件再还原，否则软件退出时会把旧配置重新写回硬盘！\n\n是否仍要继续还原？"
            : "\n\n还原前会自动为本机现有配置生成回滚快照（可在「回滚快照」页签一键恢复）。确定继续吗？";

        var confirmed = Confirm?.Invoke("确认还原软件配置", $"即将还原以下 {selectedItems.Count} 款软件的配置：\n{names}{warnRunning}") ?? false;
        if (!confirmed)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = $"正在安全还原 {selectedItems.Count} 款软件的配置…";
        try
        {
            var isFromRollback = SelectedPackage?.IsRollback ?? false;
            var res = await _services.AppConfigBackup.RestoreFromArchiveAsync(
                _inspectedArchivePath,
                selectedItems.Select(i => i.ProfileId),
                createRollbackSnapshot: !isFromRollback);

            StatusMessage = res.Message;
            if (!res.Ok)
            {
                ShowMessage?.Invoke("还原失败", res.Message);
                return;
            }

            var detail = res.Message;
            if (res.Warnings.Count > 0)
            {
                detail += "\n\n部分警告：\n• " + string.Join("\n• ", res.Warnings.Take(10));
            }

            ShowMessage?.Invoke("还原完成", detail);
        }
        catch (Exception ex)
        {
            StatusMessage = $"还原异常：{ex.Message}";
            AppLog.Write("还原软件配置异常", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DeletePackageAsync()
    {
        var pkg = SelectedPackage;
        if (pkg is null)
        {
            return;
        }

        var ok = Confirm?.Invoke("删除备份包", $"确定删除备份包「{pkg.FileName}」吗？") ?? false;
        if (!ok)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (pkg.IsRemote)
            {
                await _services.WebDav.DeleteConfigBackupAsync(_services.Settings, pkg.FileName);
            }
            else if (File.Exists(pkg.Location))
            {
                File.Delete(pkg.Location);
            }

            StatusMessage = $"已删除：{pkg.FileName}";
            await RefreshPackagesCoreAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"删除失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenBackupFolder()
    {
        var dir = PackageSourceIndex == 2 ? AppPaths.ConfigRollbacksDir : AppPaths.ConfigBackupsDir;
        AppPaths.Ensure(dir);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Write("打开配置备份目录失败", ex);
        }
    }

    private void RaiseCanExecuteAll()
    {
        (ScanCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (AddCustomProfileCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (EditCustomProfileCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (DeleteCustomProfileCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (BackupLocalCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (BackupExportToFileCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (BackupWebDavCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RefreshPackagesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ImportExternalZipCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (RestoreSelectedCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DeletePackageCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }
}
