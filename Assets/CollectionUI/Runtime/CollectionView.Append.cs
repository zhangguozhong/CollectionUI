using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace CollectionUI
{
    public sealed partial class CollectionView
    {
        // 稳定宽度下，只验证这批连续插入或删除的条目。其余操作仍走有序事务。
        bool TryApplyItemRange(CollectionChangeSet changes)
        {
            if (snapshot == null || Layout == null || !(layoutEngine is DefaultCollectionLayout) || sizesDirty || dirtyItems.Count != 0)
                return false;
            var id = changes.InsertionSectionId;
            int removed = 0;
            int startIndex = 0;
            List<CollectionItem> added = null;
            if (id == null && !changes.TryGetRemovalRange(key => Layout.TryGetItem(key, out var entry)
                ? (entry.SectionId, entry.ItemIndex) : (null, -1), out id, out startIndex, out removed))
                return false;
            if (!Layout.Sections.TryGetValue(id, out var geometry) || geometry.Count == 0)
                return false;
            int sectionIndex = Layout.Entries[geometry.FirstEntry].SectionIndex;
            var previousSection = snapshot.Sections[sectionIndex];
            // 清空分区可同时改变页眉、页脚和分区间距，交给通用区间事务处理。
            if (previousSection.Items.Count == removed ||
                (removed == 0 && !changes.TryGetInsertions(previousSection, out startIndex, out added)))
                return false;
            int inserted = added?.Count ?? 0;
            int delta = inserted - removed;
            bool append = removed == 0 && sectionIndex == snapshot.Sections.Count - 1 && startIndex == previousSection.Items.Count &&
                previousSection.Layout.Mode != LayoutMode.Skyline;
            using var applyScope = ApplyMarker.Auto();
            applying = true;
            try
            {
                EnsureInitialized();
                UpdateAncestorLayout();
                ObserveCanvasScale();
                float width = AvailableWidth;
                if (width != layoutWidth || sizesDirty)
                    return false;
                // 全局普通 ID 由已发布结果的索引验证，本页用小集合判重；不重新扫描旧数据。
                var ids = inserted > 0 ? new HashSet<string>(StringComparer.Ordinal) : null;
                for (int j = 0; j < inserted; j++)
                {
                    var item = added[j];
                    if (!ids.Add(item.Id) || Layout.TryGetItem(item.Id, out _))
                        throw new ArgumentException("Item IDs must be globally unique: " + item.Id);
                    if (!prefabs.ContainsKey(item.ReuseIdentifier))
                        throw new ArgumentException("Unregistered template: " + item.ReuseIdentifier);
                    // 新身份已经确定。尺寸回调只读元数据，不能修改 ID 绕过本次增量校验。
                    item.Freeze();
                }

                // 公开模型保留 List API：仅复制目标分区的引用数组，不逐项复制元数据。
                // 其余分区属于组件私有快照，后续普通事务会复制后再修改，可安全共享。
                var section = new CollectionSection
                {
                    Id = previousSection.Id,
                    Header = previousSection.Header,
                    Footer = previousSection.Footer,
                    Layout = previousSection.Layout.Copy(),
                    Items = new List<CollectionItem>(previousSection.Items.Count + delta)
                };
                // 一次写入前缀、整批新元素和后缀。旧快照仍可读。
                if (startIndex == previousSection.Items.Count)
                    section.Items.AddRange(previousSection.Items);
                else
                    for (int i = 0; i < startIndex; i++)
                        section.Items.Add(previousSection.Items[i]);
                if (added != null)
                    section.Items.AddRange(added);
                for (int i = startIndex + removed; i < previousSection.Items.Count; i++)
                    section.Items.Add(previousSection.Items[i]);
                var candidate = new CollectionSnapshot
                {
                    Sections = new List<CollectionSection>(snapshot.Sections)
                };
                candidate.Sections[sectionIndex] = section;
                // 测量先写入本页暂存缓存；非法尺寸或业务异常时，旧快照、索引与缓存均不改变。
                var stagedSizes = new Dictionary<SizeKey, Vector2>();
                var used = new HashSet<SizeKey>();
                long start = Stopwatch.GetTimestamp();
                LayoutResult next;
                int firstChangedEntry = geometry.FirstEntry + (section.Header == null ? 0 : 1) + startIndex;
                Vector2 MeasureRange(CollectionItem item, float available)
                {
                    if (!append && sizes.TryGetValue(MeasurementKey(item, available), out var cached))
                        return cached;
                    return Measure(item, available, stagedSizes, used);
                }
                using (LayoutMarker.Auto())
                    next = append ? SectionedLayout.AppendTail(Layout, section, sectionIndex, added, MeasureRange)
                        : SectionedLayout.BuildItemRange(candidate, width, MeasureRange, Layout, sectionIndex, firstChangedEntry, delta);
                LastLayoutMilliseconds = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                LayoutBuildCount++;
                var anchor = CaptureAnchor();
                if (removed > 0 && anchor.Index >= firstChangedEntry && anchor.Index < firstChangedEntry + removed)
                    anchor.Index = Mathf.Min(firstChangedEntry, next.Entries.Count - 1);
                ReconcileActive(next);
                long revision = presentationRevision + 1;
                // 已有条目与页脚只改变几何，不修改展示修订；新增条目才增加修订记录。
                for (int i = firstChangedEntry; i < firstChangedEntry + inserted; i++)
                    presentationRevisions.Add(next.Entries[i].Key, revision);
                if (removed > 0)
                {
                    var style = section.Layout;
                    float available = width - style.Insets.Left - style.Insets.Right;
                    if (style.Mode == LayoutMode.Columns)
                        available = (available - (style.ColumnCount - 1) * style.HorizontalSpacing) / style.ColumnCount;
                    for (int i = startIndex; i < startIndex + removed; i++)
                    {
                        var item = previousSection.Items[i];
                        presentationRevisions.Remove(item.LayoutKey);
                        if (item.Size.Mode == ItemSizeMode.Measured)
                            sizes.Remove(MeasurementKey(item, item.Size.Width == 0 ? available : item.Size.Width));
                    }
                }
                foreach (var pair in stagedSizes)
                    sizes.Add(pair.Key, pair.Value);
                snapshot = candidate;
                Layout = next;
                presentationRevision = revision;
                layoutWidth = width;
                CommitLayout(anchor);
                return true;
            }
            finally
            {
                applying = false;
            }
        }
    }
}
