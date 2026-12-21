using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SinUpdateHub.Core.Abstractions;
using SinUpdateHub.Core.Models;
using SinUpdateHub.Core.Services;

namespace SinUpdateHub.App.ViewModels;

/// <summary>列表筛选类型。</summary>
public enum AppFilter
{
    All = 0,
    Updatable,
    Latest,
    Failed,
    Unknown,
}

/// <summary>筛选芯片（全部 / 可更新 / 已最新 / 失败 / 未检查）。</summary>
public sealed class FilterChip : ObservableObject
{
    private int _count;
    private bool _isSelected;

    public FilterChip(AppFilter value, string label)
    {
        Value = value;
        Label = label;
    }

    public AppFilter Value { get; }
    public string Label { get; }

    public int Count
    {
        get => _count;
        set => SetProperty(ref _count, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>主窗口右侧显示的页面。</summary>
public enum MainPage
{
    Apps = 0,
    Official,
    Notes,
    BaiduPan,
    AppConfig,
    Backup,
    Settings,
}

/// <summary>来源筛选芯片（全部来源 / GitHub / WinGet）。</summary>
public sealed class SourceFilterChip : ObservableObject
{
    private bool _isSelected;

    public SourceFilterChip(SourceKind? value, string label)
    {
        Value = value;
        Label = label;
    }

    public SourceKind? Value { get; }
    public string Label { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>左侧导航项。</summary>
public sealed class NavItem : ObservableObject
{
    private bool _isSelected;

    public NavItem(MainPage page, string label, string glyph)
    {
        Page = page;
        Label = label;
        Glyph = glyph;
    }

    public MainPage Page { get; }
    public string Label { get; }
    public string Glyph { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

    /// <summary>主界面 ViewModel：清单列表、统计、检查与更新编排、右侧页面切换。</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public string AppVersionText { get; } = ResolveAppVersionText();

    private static string ResolveAppVersionText()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var clean = info.Split('+', 2)[0].Trim();
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? clean : "v" + clean;
            }
        }

        var ver = asm.GetName().Version;
        return ver is not null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.2.0";
    }
    private readonly AppServices _services;
    private readonly DispatcherTimer _autoBackupTimer;

    private MainPage _currentPage = MainPage.Apps;
    private string _searchText = string.Empty;
    private AppFilter _filter = AppFilter.All;
    private SourceKind? _sourceFilter;
    private SourceKind? _downloadSourceFilter;
    private readonly HashSet<string> _activeBaiduDownloadIds = new(StringComparer.Ordinal);
    private bool _isBusy;
    private string _busyText = string.Empty;
    private string _statusText = "点「检查全部更新」开始检查";
    private int _totalCount;
    private int _updatableCount;
    private int _latestCount;
    private int _failedCount;
    private int _unknownCount;
    private int _installedCount;
    private int _notInstalledCount;
    private string _lastCheckText = "尚未检查";

    public MainViewModel(AppServices services)
    {
        _services = services;

        SettingsPage = new SettingsViewModel(services);
        NotesPage = new NotesViewModel(services);
        BaiduPanPage = new BaiduPanViewModel(services);
        AppConfigPage = new AppConfigBackupViewModel(services);
        BackupPage = new BackupViewModel(services);
        BackupPage.BeforeBackup = () => NotesPage.PrepareForBackup();
        BackupPage.DataRestored += ReloadFromStore;
        BackupPage.AutoBackupCompleted += summary =>
        {
            if (!IsBusy)
            {
                StatusText = summary;
            }
        };

        _autoBackupTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(15),
        };
        _autoBackupTimer.Tick += async (_, _) => await BackupPage.TryAutoBackupAsync();

        // 备份页 / SinNote 页是内嵌页面（不是独立窗口），必须把主窗口的弹窗委托转发给它们，
        // 否则 Confirm 为 null 时点了会静默无反应。
        BackupPage.ShowMessage = (title, message) => ShowMessage?.Invoke(title, message);
        BackupPage.Confirm = (title, message) => Confirm?.Invoke(title, message) ?? false;
        NotesPage.ShowMessage = (title, message) => ShowMessage?.Invoke(title, message);
        NotesPage.Confirm = (title, message) => Confirm?.Invoke(title, message) ?? false;
        BaiduPanPage.ShowMessage = (title, message) => ShowMessage?.Invoke(title, message);
        BaiduPanPage.Confirm = (title, message) => Confirm?.Invoke(title, message) ?? false;
        AppConfigPage.ShowMessage = (title, message) => ShowMessage?.Invoke(title, message);
        AppConfigPage.Confirm = (title, message) => Confirm?.Invoke(title, message) ?? false;
        BaiduPanPage.AddToDownloadListRequested = AddBaiduEntriesToDownloadListAsync;

        CheckAllCommand = new AsyncRelayCommand(CheckAllAsync, () => !IsBusy && Entries.Any(BelongsToCurrentListPage));
        UpdateAllCommand = new AsyncRelayCommand(UpdateAllAsync, () => !IsBusy && UpdatableCount > 0);
        AddEntryCommand = new AsyncRelayCommand(AddEntryAsync);
        OpenSettingsCommand = new AsyncRelayCommand(ShowSettingsAsync);
        OpenBackupCommand = new AsyncRelayCommand(ShowBackupAsync);
        OpenBaiduPanCommand = new AsyncRelayCommand(OpenBaiduPanAsync);
        ShowAppsCommand = new RelayCommand(() => SetPage(MainPage.Apps));
        SelectFilterCommand = new RelayCommand(SelectFilter);
        SelectSourceCommand = new RelayCommand(SelectSource);
        SelectDownloadSourceCommand = new RelayCommand(SelectDownloadSource);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty);
        RefreshCommand = new RelayCommand(ReloadFromStore);

        NavItems = new ObservableCollection<NavItem>
        {
            new(MainPage.Apps, "软件列表", "\uE8FD"),
            new(MainPage.Official, "软件下载", "\uE774"),
            new(MainPage.Notes, "SinNote", "\uE70B"),
            new(MainPage.BaiduPan, "百度网盘", "\uE896"),
            new(MainPage.AppConfig, "软件配置", "\uE74E"),
            new(MainPage.Backup, "备份与恢复", "\uE753"),
            new(MainPage.Settings, "设置", "\uE713"),
        };
        NavigateCommand = new AsyncRelayCommand(NavigateAsync);
        NavItems[0].IsSelected = true;

        Filters = new ObservableCollection<FilterChip>
        {
            new(AppFilter.All, "全部"),
            new(AppFilter.Updatable, "可更新"),
            new(AppFilter.Latest, "已最新"),
            new(AppFilter.Failed, "失败"),
            new(AppFilter.Unknown, "未检查"),
        };
        Filters[0].IsSelected = true;

        SourceFilters = new ObservableCollection<SourceFilterChip>
        {
            new(null, "全部来源"),
            new(SourceKind.GitHub, "GitHub"),
            new(SourceKind.WinGet, "WinGet"),
        };
        SourceFilters[0].IsSelected = true;

        DownloadSourceFilters = new ObservableCollection<SourceFilterChip>
        {
            new(null, "全部来源"),
            new(SourceKind.Custom, "官网"),
            new(SourceKind.BaiduPan, "网盘"),
        };
        DownloadSourceFilters[0].IsSelected = true;

        EntriesView = CollectionViewSource.GetDefaultView(Entries);
        EntriesView.Filter = FilterPredicate;

        ReloadFromStore();

        if (Enum.TryParse<MainPage>(_services.Settings.LastMainPage, true, out var savedPage) && savedPage != MainPage.Apps)
        {
            SetPage(savedPage);
        }
    }

    /// <summary>右侧页面切换事件（窗口据此把焦点放到对应控件）。</summary>
    public event Action<MainPage>? PageChanged;

    // ---------- 界面回调（由 MainWindow 注入，VM 不直接碰对话框） ----------

    /// <summary>请求打开"添加/编辑"窗口；传 null 表示新增。返回编辑结果，取消返回 null。</summary>
    public Func<AppEntry?, SourceKind, AppEntry?>? EditEntryRequested { get; set; }

    /// <summary>请求在弹出的候选列表里选一个安装包；返回选中项，取消返回 null。</summary>
    public Func<AvailableUpdate, AssetCandidate?>? ChooseAssetRequested { get; set; }

    public Action<string, string>? ShowMessage { get; set; }

    public Func<string, string, bool>? Confirm { get; set; }

    // ---------- 页面 ----------

    public SettingsViewModel SettingsPage { get; }

    public NotesViewModel NotesPage { get; }

    public BaiduPanViewModel BaiduPanPage { get; }

    public BackupViewModel BackupPage { get; }
    public AppConfigBackupViewModel AppConfigPage { get; }

    public MainPage CurrentPage
    {
        get => _currentPage;
        private set
        {
            if (_currentPage == MainPage.Notes && value != MainPage.Notes)
            {
                NotesPage.IsSearchDropdownOpen = false;
                NotesPage.FlushPendingSave();
            }

            if (SetProperty(ref _currentPage, value))
            {
                _services.Settings.LastMainPage = value.ToString();
                RaisePropertyChanged(
                    nameof(IsAppsPage),
                    nameof(IsOfficialPage),
                    nameof(IsListPage),
                    nameof(IsNotesPage),
                    nameof(IsBaiduPanPage),
                    nameof(IsAppConfigPage),
                    nameof(IsBackupPage),
                    nameof(IsSettingsPage),
                    nameof(ShowSourceFilters),
                    nameof(PageTitle),
                    nameof(PageSubtitle),
                    nameof(EmptyStateSubtitle));
                foreach (var item in NavItems)
                {
                    item.IsSelected = item.Page == value;
                }

                if (value is MainPage.Apps or MainPage.Official)
                {
                    if (value == MainPage.Official && _filter != AppFilter.All && Filters.Count > 0)
                    {
                        _filter = AppFilter.All;
                        foreach (var chip in Filters)
                        {
                            chip.IsSelected = chip.Value == AppFilter.All;
                        }
                    }

                    RefreshStats();
                }
                else if (value == MainPage.Backup)
                {
                    BackupPage.RefreshSummaryTexts();
                }

                PageChanged?.Invoke(value);
            }
        }
    }

    public bool IsAppsPage => _currentPage == MainPage.Apps;
    public bool IsOfficialPage => _currentPage == MainPage.Official;
    public bool IsListPage => _currentPage is MainPage.Apps or MainPage.Official;
    public bool IsNotesPage => _currentPage == MainPage.Notes;
    public bool IsBaiduPanPage => _currentPage == MainPage.BaiduPan;
    public bool IsAppConfigPage => _currentPage == MainPage.AppConfig;
    public bool IsBackupPage => _currentPage == MainPage.Backup;
    public bool IsSettingsPage => _currentPage == MainPage.Settings;
    public bool ShowSourceFilters => _currentPage == MainPage.Apps;

    public ObservableCollection<NavItem> NavItems { get; }

    public ICommand NavigateCommand { get; }

    private async Task NavigateAsync(object? parameter)
    {
        if (parameter is not NavItem item)
        {
            return;
        }

        SetPage(item.Page);
        if (item.Page == MainPage.Settings)
        {
            try
            {
                await SettingsPage.OnShownAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("刷新设置页状态失败", ex);
            }
        }
        else if (item.Page == MainPage.BaiduPan)
        {
            try
            {
                await BaiduPanPage.OnShownAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("刷新百度网盘页失败", ex);
            }
        }
        else if (item.Page == MainPage.AppConfig)
        {
            try
            {
                await AppConfigPage.OnNavigatedToAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("扫描软件配置页失败", ex);
            }
        }
    }

    public string PageTitle => _currentPage switch
    {
        MainPage.Official => "软件下载",
        MainPage.Notes => "SinNote",
        MainPage.AppConfig => "软件配置",
        MainPage.Backup => "备份与恢复",
        MainPage.Settings => "设置",
        _ => "软件列表",
    };

    public string PageSubtitle => _currentPage == MainPage.Official
        ? "软件官网 / 百度网盘直达下载列表"
        : AppSubtitle;

    public string EmptyStateSubtitle => _currentPage == MainPage.Official
        ? "点「添加软件」填写官网链接，或在「百度网盘」勾选文件夹/文件批量添加到这里"
        : "点「添加软件」填一条 GitHub 仓库或 WinGet 包 ID 就能开始管理版本";

    private bool BelongsToCurrentListPage(EntryViewModel vm)
        => _currentPage == MainPage.Official
            ? vm.Entry.Source.IsDownloadSource()
            : !vm.Entry.Source.IsDownloadSource();

    private void SetPage(MainPage page) => CurrentPage = page;

    private async Task OpenBaiduPanAsync()
    {
        SetPage(MainPage.BaiduPan);
        try
        {
            await BaiduPanPage.OnShownAsync();
        }
        catch (Exception ex)
        {
            AppLog.Write("打开百度网盘页失败", ex);
        }
    }

    private async Task NavigateBaiduPanDirAsync(string remoteDir)
    {
        try
        {
            await BaiduPanPage.NavigateToDirectoryAsync(remoteDir);
        }
        catch (Exception ex)
        {
            AppLog.Write($"跳转百度网盘目录失败：{remoteDir}", ex);
        }
    }

    private async Task ShowSettingsAsync()
    {
        SetPage(MainPage.Settings);
        try
        {
            await SettingsPage.OnShownAsync();
        }
        catch (Exception ex)
        {
            AppLog.Write("打开设置页失败", ex);
        }
    }

    private async Task ShowBackupAsync()
    {
        SetPage(MainPage.Backup);
        await Task.CompletedTask;
    }

    // ---------- 数据 ----------

    public ObservableCollection<EntryViewModel> Entries { get; } = new();

    public ICollectionView EntriesView { get; }

    public ObservableCollection<FilterChip> Filters { get; }

    public ObservableCollection<SourceFilterChip> SourceFilters { get; }

    public ObservableCollection<SourceFilterChip> DownloadSourceFilters { get; }

    public bool IsEmpty => !Entries.Any(BelongsToCurrentListPage);

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                EntriesView.Refresh();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaisePropertyChanged(nameof(IsNotBusy));
                (CheckAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
                (UpdateAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsNotBusy => !_isBusy;

    public string BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string LastCheckText
    {
        get => _lastCheckText;
        private set => SetProperty(ref _lastCheckText, value);
    }

    public int TotalCount
    {
        get => _totalCount;
        private set => SetProperty(ref _totalCount, value);
    }

    public int UpdatableCount
    {
        get => _updatableCount;
        private set
        {
            if (SetProperty(ref _updatableCount, value))
            {
                RaisePropertyChanged(nameof(UpdateBadgeText), nameof(HasUpdatable));
                (UpdateAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasUpdatable => _updatableCount > 0;

    public string UpdateBadgeText => _updatableCount > 0 ? $"{_updatableCount} 个可更新" : "全部已是最新";

    public int LatestCount
    {
        get => _latestCount;
        private set => SetProperty(ref _latestCount, value);
    }

    public int FailedCount
    {
        get => _failedCount;
        private set => SetProperty(ref _failedCount, value);
    }

    public int UnknownCount
    {
        get => _unknownCount;
        private set => SetProperty(ref _unknownCount, value);
    }

    public int InstalledCount
    {
        get => _installedCount;
        private set => SetProperty(ref _installedCount, value);
    }

    public int NotInstalledCount
    {
        get => _notInstalledCount;
        private set => SetProperty(ref _notInstalledCount, value);
    }

    public string AppTitle => "SinUpdateHub";

    public string AppSubtitle => "GitHub · WinGet 软件更新管理器";

    // ---------- 命令 ----------

    public ICommand CheckAllCommand { get; }
    public ICommand UpdateAllCommand { get; }
    public ICommand AddEntryCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenBackupCommand { get; }
    public ICommand OpenBaiduPanCommand { get; }
    public ICommand ShowAppsCommand { get; }
    public ICommand SelectFilterCommand { get; }
    public ICommand SelectSourceCommand { get; }
    public ICommand SelectDownloadSourceCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand RefreshCommand { get; }

    // ---------- 生命周期 ----------

    /// <summary>从磁盘重新装载清单。</summary>
    public void ReloadFromStore()
    {
        _services.Data = _services.AppStore.Load();

        Entries.Clear();
        foreach (var entry in _services.Data.Entries)
        {
            Entries.Add(new EntryViewModel(this, entry));
        }

        RefreshStats();
        NotesPage.ReloadFromStore();
        AppConfigPage.ReloadFromStore();
        BackupPage.RefreshSummaryTexts();
        RaisePropertyChanged(nameof(IsEmpty));
        (CheckAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>窗口加载后调用：先按绑定 exe 刷新版本，再按设置决定是否启动时自动检查。</summary>
    public async Task InitializeAsync()
    {
        // 启动时刷新所有条目的当前版本（绑定 exe 的读 exe，其他读目录/注册表），保证表格显示的是本机真实版本
        if (Entries.Count > 0)
        {
            var changed = false;
            var scanned = false;
            foreach (var vm in Entries)
            {
                if (!scanned)
                {
                    await _services.Detector.ScanInstalledAsync(forceRefresh: true);
                    scanned = true;
                }

                var before = vm.Entry.CurrentVersion;
                await RefreshCurrentVersionFromInstalledAsync(vm, forceScan: false, clearWhenMissing: true);
                if (!string.Equals(before, vm.Entry.CurrentVersion, StringComparison.OrdinalIgnoreCase))
                {
                    changed = true;
                }
            }

            if (changed)
            {
                Persist();
                RefreshStats();
            }
        }

        if (_services.Settings.AutoCheckOnStartup && Entries.Count > 0)
        {
            await CheckAllAsync();
        }

        // 启动 WebDAV 自动定时备份检查器（每 15 分钟轮询是否到期；启动后延迟数秒先检查一次）
        if (!_autoBackupTimer.IsEnabled)
        {
            _autoBackupTimer.Start();
            _ = TriggerStartupAutoBackupCheckAsync();
        }

        if (CurrentPage == MainPage.Settings)
        {
            try
            {
                await SettingsPage.OnShownAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("启动恢复设置页状态失败", ex);
            }
        }
        else if (CurrentPage == MainPage.BaiduPan)
        {
            try
            {
                await BaiduPanPage.OnShownAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("启动恢复百度网盘页状态失败", ex);
            }
        }
        else if (CurrentPage == MainPage.AppConfig)
        {
            try
            {
                await AppConfigPage.OnNavigatedToAsync();
            }
            catch (Exception ex)
            {
                AppLog.Write("启动恢复软件配置页扫描失败", ex);
            }
        }
    }

    private async Task TriggerStartupAutoBackupCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            await BackupPage.TryAutoBackupAsync();
        }
        catch (Exception ex)
        {
            AppLog.Write("启动自动定时备份检查失败", ex);
        }
    }

}