using SinUpdateHub.Core.Models;

namespace SinUpdateHub.Core.Services;

/// <summary>选择性恢复模式：合并到当前数据或完全覆盖当前数据。</summary>
public enum RestoreMode
{
    /// <summary>合并恢复：仅用勾选项更新/新增，未勾选的现有软件和笔记原样保留。</summary>
    Merge = 0,

    /// <summary>完全覆盖：清空现有数据，仅保留本次勾选的软件和笔记页面。</summary>
    Replace = 1,
}

/// <summary>用户在选择性恢复弹窗中确认的勾选结果。</summary>
public sealed class RestoreSelectionResult
{
    public HashSet<string> SelectedEntryIds { get; init; } = new(StringComparer.Ordinal);

    public HashSet<string> SelectedNotePageIds { get; init; } = new(StringComparer.Ordinal);

    public RestoreMode Mode { get; init; } = RestoreMode.Merge;

    public bool HasAnySelection => SelectedEntryIds.Count > 0 || SelectedNotePageIds.Count > 0;
}

/// <summary>选择性恢复结果摘要（用于界面提示）。</summary>
public sealed record RestoreApplySummary(
    int RestoredAppsCount,
    int RestoredDownloadsCount,
    int RestoredNotePagesCount,
    int RestoredNoteSectionsCount,
    RestoreMode Mode);

/// <summary>将备份中的指定软件条目与 SinNote 页面合并或覆盖恢复到当前 <see cref="AppData"/>。</summary>
public static class DataMergeService
{
    public static (AppData ResultData, RestoreApplySummary Summary) Apply(
        AppData? current,
        AppData incoming,
        RestoreSelectionResult selection)
    {
        var baseCurrent = current ?? new AppData();
        var incomingEntries = incoming.Entries ?? new List<AppEntry>();
        var incomingSections = NoteSection.NormalizeList(incoming.NoteSections);

        var pickedEntries = incomingEntries
            .Where(e => selection.SelectedEntryIds.Contains(e.Id))
            .Select(e => e.Clone())
            .ToList();

        var pickedSections = new List<NoteSection>();
        var restoredPagesCount = 0;
        foreach (var sec in incomingSections)
        {
            var pages = sec.Pages
                .Where(p => selection.SelectedNotePageIds.Contains(p.Id))
                .Select(p => p.Clone())
                .ToList();
            if (pages.Count == 0)
            {
                continue;
            }

            restoredPagesCount += pages.Count;
            var clonedSec = new NoteSection
            {
                Id = sec.Id,
                Name = sec.Name,
                ColorHex = sec.ColorHex,
                CreatedAt = sec.CreatedAt,
                UpdatedAt = sec.UpdatedAt,
                Pages = pages,
            };
            pickedSections.Add(clonedSec);
        }

        var restoredApps = pickedEntries.Count(e => !e.Source.IsDownloadSource());
        var restoredDownloads = pickedEntries.Count(e => e.Source.IsDownloadSource());

        var currentCustomProfiles = (baseCurrent.CustomConfigProfiles ?? new List<AppConfigProfile>())
            .Where(p => p is not null)
            .Select(p => p.Clone())
            .ToList();
        var incomingCustomProfiles = (incoming.CustomConfigProfiles ?? new List<AppConfigProfile>())
            .Where(p => p is not null)
            .Select(p => p.Clone())
            .ToList();
        var currentSavedIds = (baseCurrent.SavedConfigProfileIds ?? new List<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var incomingSavedIds = (incoming.SavedConfigProfileIds ?? new List<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        AppData result;
        if (selection.Mode == RestoreMode.Replace)
        {
            // 覆盖模式下：若导入包包含配置规则/清单则采用导入包；若导入的是旧版备份（两者皆空）则保留本机现有配置，避免误清空
            var hasIncomingConfig = incomingCustomProfiles.Count > 0 || incomingSavedIds.Count > 0;
            result = new AppData
            {
                SchemaVersion = incoming.SchemaVersion > 0 ? incoming.SchemaVersion : 1,
                Entries = pickedEntries,
                NoteSections = pickedSections,
                NoteTrash = baseCurrent.NoteTrash ?? new List<NoteTrashItem>(),
                CustomConfigProfiles = hasIncomingConfig ? incomingCustomProfiles : currentCustomProfiles,
                SavedConfigProfileIds = hasIncomingConfig ? incomingSavedIds : currentSavedIds,
            };
        }
        else
        {
            var mergedEntries = (baseCurrent.Entries ?? new List<AppEntry>())
                .Select(e => e.Clone())
                .ToList();

            foreach (var entry in pickedEntries)
            {
                var idx = mergedEntries.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.Ordinal));
                if (idx < 0)
                {
                    idx = mergedEntries.FindIndex(e =>
                        e.Source == entry.Source
                        && string.Equals(e.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
                }

                if (idx >= 0)
                {
                    mergedEntries[idx] = entry;
                }
                else
                {
                    mergedEntries.Add(entry);
                }
            }

            var mergedSections = NoteSection.NormalizeList(baseCurrent.NoteSections)
                .Select(s => s.Clone())
                .ToList();

            foreach (var incomingSec in pickedSections)
            {
                var targetSec = mergedSections.FirstOrDefault(s =>
                    string.Equals(s.Id, incomingSec.Id, StringComparison.Ordinal));
                targetSec ??= mergedSections.FirstOrDefault(s =>
                    string.Equals(s.Name, incomingSec.Name, StringComparison.OrdinalIgnoreCase));

                if (targetSec is null)
                {
                    mergedSections.Add(incomingSec);
                    continue;
                }

                foreach (var page in incomingSec.Pages)
                {
                    var pIdx = targetSec.Pages.FindIndex(p => string.Equals(p.Id, page.Id, StringComparison.Ordinal));
                    if (pIdx < 0)
                    {
                        pIdx = targetSec.Pages.FindIndex(p =>
                            string.Equals(p.Title, page.Title, StringComparison.OrdinalIgnoreCase));
                    }

                    if (pIdx >= 0)
                    {
                        targetSec.Pages[pIdx] = page;
                    }
                    else
                    {
                        targetSec.Pages.Add(page);
                    }
                }

                targetSec.UpdatedAt = DateTimeOffset.Now;
            }

            // 合并软件配置自定义规则与已保存清单（同 ID 以导入更新，未冲突的全部保留）
            var mergedCustomProfiles = new List<AppConfigProfile>(currentCustomProfiles);
            foreach (var prof in incomingCustomProfiles)
            {
                var idx = mergedCustomProfiles.FindIndex(p => string.Equals(p.Id, prof.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    mergedCustomProfiles[idx] = prof;
                }
                else
                {
                    mergedCustomProfiles.Add(prof);
                }
            }

            var mergedSavedIds = new List<string>(currentSavedIds);
            foreach (var id in incomingSavedIds)
            {
                if (!mergedSavedIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    mergedSavedIds.Add(id);
                }
            }

            result = new AppData
            {
                SchemaVersion = Math.Max(baseCurrent.SchemaVersion, incoming.SchemaVersion),
                Entries = mergedEntries,
                NoteSections = mergedSections,
                NoteTrash = baseCurrent.NoteTrash ?? new List<NoteTrashItem>(),
                CustomConfigProfiles = mergedCustomProfiles,
                SavedConfigProfileIds = mergedSavedIds,
            };
        }

        var summary = new RestoreApplySummary(
            RestoredAppsCount: restoredApps,
            RestoredDownloadsCount: restoredDownloads,
            RestoredNotePagesCount: restoredPagesCount,
            RestoredNoteSectionsCount: pickedSections.Count,
            Mode: selection.Mode);

        return (result, summary);
    }
}
