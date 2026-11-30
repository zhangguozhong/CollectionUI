using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace CollectionUI
{
    public sealed partial class CollectionView
    {
        // 稳定宽度下，只验证这批连续插入的条目。其余操作仍走有序事务。
        bool TryApplyInsertions(CollectionChangeSet changes)
        {
            if (snapshot == null || Layout == null || !(layoutEngine is DefaultCollectionLayout) || sizesDirty || dirtyItems.Count != 0)
                return false;
            var id = changes.InsertionSectionId;
            if (id == null || !Layout.Sections.TryGetValue(id, out var geometry) || geometry.Count == 0)
                return false;
            int sectionIndex = Layout.Entries[geometry.FirstEntry].SectionIndex;
            var previousSection = snapshot.Sections[sectionIndex];
            if (previousSection.Items.Count == 0 || !changes.TryGetInsertions(previousSection, out int startIndex, out var added))
                return false;
            bool append = sectionIndex == snapshot.Sections.Count - 1 && startIndex == previousSection.Items.Count &&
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
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in added)
                {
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
                    Items = new List<CollectionItem>(previousSection.Items.Count + added.Count)
                };
                // 一次写入前缀、整批新元素和后缀。旧快照仍可读。
                if (startIndex == previousSection.Items.Count)
                    section.Items.AddRange(previousSection.Items);
                else
                    for (int i = 0; i < startIndex; i++)
                        section.Items.Add(previousSection.Items[i]);
                section.Items.AddRange(added);
                for (int i = startIndex; i < previousSection.Items.Count; i++)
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
                int firstNewEntry = geometry.FirstEntry + (section.Header == null ? 0 : 1) + startIndex;
                Vector2 MeasureInsertion(CollectionItem item, float available)
                {
                    if (!append && sizes.TryGetValue(MeasurementKey(item, available), out var cached))
                        return cached;
                    return Measure(item, available, stagedSizes, used);
                }
                using (LayoutMarker.Auto())
                    next = append ? SectionedLayout.AppendTail(Layout, section, sectionIndex, added, MeasureInsertion)
                        : SectionedLayout.BuildInsertion(candidate, width, MeasureInsertion, Layout, sectionIndex, firstNewEntry, added.Count);
                LastLayoutMilliseconds = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                LayoutBuildCount++;
                var anchor = CaptureAnchor();
                ReconcileActive(next);
                long revision = presentationRevision + 1;
                // 已有条目与页脚只改变几何，不修改展示修订；新增条目才增加修订记录。
                for (int i = firstNewEntry; i < firstNewEntry + added.Count; i++)
                    presentationRevisions.Add(next.Entries[i].Key, revision);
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
