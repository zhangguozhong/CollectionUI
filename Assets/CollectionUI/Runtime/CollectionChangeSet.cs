using System;
using System.Collections.Generic;

namespace CollectionUI
{
    /// <summary>按添加顺序执行的增量事务。位置索引针对该步骤的当前状态；移动目标索引针对源元素移除后的列表。
    /// 添加操作时即复制元数据；Data 保留业务对象引用。更新必须保留原稳定 ID。</summary>
    public sealed class CollectionChangeSet
    {
        readonly List<Action<Transaction>> operations = new List<Action<Transaction>>();
        readonly List<Insertion> insertions = new List<Insertion>();
        readonly List<string> removals = new List<string>();
        bool onlyInsertions = true;
        struct Insertion
        {
            internal string SectionId;
            internal int Index;
            internal CollectionItem Item;
        }

        /// <summary>当前操作数；空事务不触发布局。</summary>
        public int Count => operations.Count;

        /// <summary>将条目插入指定分区的位置（允许等于当前数量）。</summary>
        public CollectionChangeSet InsertItem(string sectionId, int index, CollectionItem item)
        {
            var copy = CopyItem(item);
            operations.Add(transaction => transaction.InsertItem(sectionId, index, copy.Copy()));
            insertions.Add(new Insertion { SectionId = sectionId, Index = index, Item = copy });
            return this;
        }

        /// <summary>删除全局稳定 ID 对应的条目；未知 ID 导致整个事务失败。</summary>
        public CollectionChangeSet RemoveItem(string itemId)
        {
            onlyInsertions = false;
            removals.Add(itemId);
            operations.Add(transaction => transaction.RemoveItem(itemId));
            return this;
        }

        /// <summary>移动条目，支持跨分区；目标索引为移除源条目后的索引。</summary>
        public CollectionChangeSet MoveItem(string itemId, string destinationSectionId, int index)
        {
            onlyInsertions = false;
            operations.Add(transaction => transaction.MoveItem(itemId, destinationSectionId, index));
            return this;
        }

        /// <summary>替换条目元数据并强制重测和重绑；无需递增 Version，replacement.Id 必须与 itemId 一致。</summary>
        public CollectionChangeSet UpdateItem(string itemId, CollectionItem replacement)
        {
            var copy = CopyItem(replacement);
            if (copy.Id != itemId)
                throw new ArgumentException("Updates must preserve stable item IDs.");
            onlyInsertions = false;
            operations.Add(transaction => transaction.UpdateItem(itemId, copy.Copy()));
            return this;
        }

        /// <summary>插入完整分区，包括分组头尾、布局配置及普通条目。</summary>
        public CollectionChangeSet InsertSection(int index, CollectionSection section)
        {
            var copy = CopySection(section);
            onlyInsertions = false;
            operations.Add(transaction => transaction.InsertSection(index, CopySection(copy)));
            return this;
        }

        /// <summary>删除分区及其中全部元素。</summary>
        public CollectionChangeSet RemoveSection(string sectionId)
        {
            onlyInsertions = false;
            operations.Add(transaction => transaction.RemoveSection(sectionId));
            return this;
        }

        /// <summary>移动分区；目标索引针对移除该分区后的列表。</summary>
        public CollectionChangeSet MoveSection(string sectionId, int index)
        {
            onlyInsertions = false;
            operations.Add(transaction => transaction.MoveSection(sectionId, index));
            return this;
        }

        /// <summary>替换整个分区并强制重测和重绑其中所有元素；无需递增 Version，replacement.Id 必须保持不变。</summary>
        public CollectionChangeSet UpdateSection(string sectionId, CollectionSection replacement)
        {
            var copy = CopySection(replacement);
            if (copy.Id != sectionId)
                throw new ArgumentException("Updates must preserve stable section IDs.");
            onlyInsertions = false;
            operations.Add(transaction => transaction.UpdateSection(sectionId, CopySection(copy)));
            return this;
        }

        // 依据已记录的操作语义识别同分区的连续插入，不扫描或比较已有条目。
        // 不满足时交回普通事务；这里不缩减普通差量操作的验证契约。
        internal string InsertionSectionId => onlyInsertions && insertions.Count > 0 ? insertions[0].SectionId : null;

        internal bool TryGetInsertions(CollectionSection section, out int start, out List<CollectionItem> added)
        {
            start = onlyInsertions && insertions.Count > 0 ? insertions[0].Index : -1;
            added = null;
            if (start < 0 || start > section.Items.Count)
                return false;
            for (int i = 0; i < insertions.Count; i++)
                if (insertions[i].SectionId != section.Id || insertions[i].Index != start + i)
                    return false;
            added = new List<CollectionItem>(insertions.Count);
            foreach (var insertion in insertions)
                added.Add(insertion.Item.Copy().PrepareLayoutKey(ElementKind.Item, section.Id));
            return true;
        }

        // 允许业务按任意顺序提交同一区间的 ID。只有全部存在、互异且占满区间才合并。
        internal bool OnlyRemovals => removals.Count > 0 && removals.Count == operations.Count;

        internal bool TryGetRemovalRange(Func<string, (string section, int index)> locate, out string sectionId, out int first, out int count)
        {
            sectionId = null;
            first = int.MaxValue;
            count = removals.Count;
            if (!OnlyRemovals)
                return false;
            var seen = count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
            int last = -1;
            foreach (var id in removals)
            {
                var location = locate(id);
                if (location.section == null || (sectionId != null && sectionId != location.section))
                    return false;
                if (seen != null && !seen.Add(id))
                    throw new ArgumentException("Repeated removal: " + id);
                sectionId = location.section;
                first = Math.Min(first, location.index);
                last = Math.Max(last, location.index);
            }
            return last - first + 1 == count;
        }

        internal CollectionSnapshot Apply(CollectionSnapshot source, out HashSet<string> forced)
        {
            var transaction = new Transaction(source.CopyForTransaction());
            forced = transaction.Forced;
            if (InsertionSectionId != null && transaction.TryInsertRange(this))
                return transaction.Data;
            if (transaction.TryRemoveRange(this))
                return transaction.Data;
            foreach (var operation in operations)
                operation(transaction);
            return transaction.Data;
        }

        // 索引仅属于本次候选快照，失败时整体丢弃，不会污染已发布状态。
        // 更新只查索引；插入、删除、移动仍有 List 移位及受影响后缀索引的线性成本。
        sealed class Transaction
        {
            struct ItemLocation
            {
                public CollectionSection Section;
                public int Index;
            }

            readonly Dictionary<string, int> sections = new Dictionary<string, int>(StringComparer.Ordinal);
            readonly Dictionary<string, ItemLocation> items = new Dictionary<string, ItemLocation>(StringComparer.Ordinal);
            public readonly CollectionSnapshot Data;
            public readonly HashSet<string> Forced = new HashSet<string>(StringComparer.Ordinal);
            public Transaction(CollectionSnapshot data)
            {
                Data = data;
                ValidateIdentities(data);
                ReindexSections(0);
                foreach (var section in data.Sections)
                    ReindexItems(section, 0);
            }

            int SectionIndex(string id)
            {
                if (id != null && sections.TryGetValue(id, out int index))
                    return index;
                throw new ArgumentException("Unknown section ID: " + id);
            }

            ItemLocation Locate(string id)
            {
                if (id != null && items.TryGetValue(id, out var location))
                    return location;
                throw new ArgumentException("Unknown item ID: " + id);
            }

            void ReindexSections(int start)
            {
                for (int i = start; i < Data.Sections.Count; i++)
                    sections[Data.Sections[i].Id] = i;
            }

            void ReindexItems(CollectionSection section, int start)
            {
                for (int i = start; i < section.Items.Count; i++)
                    items[section.Items[i].Id] = new ItemLocation
                    {
                        Section = section,
                        Index = i
                    };
            }

            void RequireUnusedItem(string id)
            {
                if (items.ContainsKey(id))
                    throw new ArgumentException("Item IDs must be globally unique: " + id);
            }

            void ForceItem(CollectionSection section, CollectionItem item, ElementKind kind)
            {
                // 内部候选快照不再额外复制，因此新元数据在事务中补齐测量键。
                item.LayoutKey = LayoutEntry.MakeKey(kind, section.Id, item.Id);
                Forced.Add(item.LayoutKey);
            }

            void RegisterSection(CollectionSection section)
            {
                foreach (var item in section.Items)
                    RequireUnusedItem(item.Id);
                ReindexItems(section, 0);
                if (section.Header != null)
                    ForceItem(section, section.Header, ElementKind.Header);
                if (section.Footer != null)
                    ForceItem(section, section.Footer, ElementKind.Footer);
                foreach (var item in section.Items)
                    ForceItem(section, item, ElementKind.Item);
            }

            void UnregisterItems(CollectionSection section)
            {
                foreach (var item in section.Items)
                    items.Remove(item.Id);
            }

            // 自定义布局、宽度变化等走通用事务时，连续插入也只移动和重编号一次后缀。
            internal bool TryInsertRange(CollectionChangeSet changes)
            {
                var section = Data.Sections[SectionIndex(changes.InsertionSectionId)];
                if (!changes.TryGetInsertions(section, out int start, out var added))
                    return false;
                var pageIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in added)
                {
                    RequireUnusedItem(item.Id);
                    if (!pageIds.Add(item.Id))
                        throw new ArgumentException("Duplicate item ID: " + item.Id);
                    ForceItem(section, item, ElementKind.Item);
                }
                section.Items.InsertRange(start, added);
                ReindexItems(section, start);
                return true;
            }

            public void InsertItem(string sectionId, int index, CollectionItem item)
            {
                var section = Data.Sections[SectionIndex(sectionId)];
                RequireUnusedItem(item.Id);
                section.Items.Insert(index, item);
                ReindexItems(section, index);
                ForceItem(section, item, ElementKind.Item);
            }

            internal bool TryRemoveRange(CollectionChangeSet changes)
            {
                if (!changes.TryGetRemovalRange(id =>
                {
                    var location = Locate(id);
                    return (location.Section.Id, location.Index);
                }, out var sectionId, out int first, out int count))
                    return false;
                var section = Data.Sections[SectionIndex(sectionId)];
                for (int i = first; i < first + count; i++)
                    items.Remove(section.Items[i].Id);
                section.Items.RemoveRange(first, count);
                ReindexItems(section, first);
                return true;
            }

            public void RemoveItem(string itemId)
            {
                var location = Locate(itemId);
                location.Section.Items.RemoveAt(location.Index);
                items.Remove(itemId);
                ReindexItems(location.Section, location.Index);
            }

            public void MoveItem(string itemId, string destinationSectionId, int index)
            {
                var location = Locate(itemId);
                var destination = Data.Sections[SectionIndex(destinationSectionId)];
                var item = location.Section.Items[location.Index];
                location.Section.Items.RemoveAt(location.Index);
                destination.Items.Insert(index, item);
                if (location.Section == destination)
                    ReindexItems(destination, Math.Min(location.Index, index));
                else
                {
                    ReindexItems(location.Section, location.Index);
                    ReindexItems(destination, index);
                }
            }

            public void UpdateItem(string itemId, CollectionItem item)
            {
                var location = Locate(itemId);
                location.Section.Items[location.Index] = item;
                ForceItem(location.Section, item, ElementKind.Item);
            }

            public void InsertSection(int index, CollectionSection section)
            {
                if (sections.ContainsKey(section.Id))
                    throw new ArgumentException("Section IDs must be nonempty and unique.");
                RegisterSection(section);
                Data.Sections.Insert(index, section);
                ReindexSections(index);
            }

            public void RemoveSection(string sectionId)
            {
                int index = SectionIndex(sectionId);
                UnregisterItems(Data.Sections[index]);
                Data.Sections.RemoveAt(index);
                sections.Remove(sectionId);
                ReindexSections(index);
            }

            public void MoveSection(string sectionId, int index)
            {
                int from = SectionIndex(sectionId);
                var section = Data.Sections[from];
                Data.Sections.RemoveAt(from);
                Data.Sections.Insert(index, section);
                ReindexSections(Math.Min(from, index));
            }

            public void UpdateSection(string sectionId, CollectionSection replacement)
            {
                int index = SectionIndex(sectionId);
                UnregisterItems(Data.Sections[index]);
                RegisterSection(replacement);
                Data.Sections[index] = replacement;
            }
        }

        // 即使使用自定义布局，也保证稳定标识与模板标识合法；公开快照完整验证一次；事务使用增量索引逐步拒绝临时重复 ID。
        internal static void ValidateIdentities(CollectionSnapshot data)
        {
            var sections = new HashSet<string>(StringComparer.Ordinal);
            var items = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in data.Sections)
            {
                if (string.IsNullOrEmpty(section.Id) || !sections.Add(section.Id))
                    throw new ArgumentException("Section IDs must be nonempty and unique.");
                if (section.Header != null)
                    ValidateItem(section.Header);
                if (section.Footer != null)
                    ValidateItem(section.Footer);
                foreach (var item in section.Items)
                {
                    ValidateItem(item);
                    if (!items.Add(item.Id))
                        throw new ArgumentException("Item IDs must be globally unique: " + item.Id);
                }
            }
        }

        static void ValidateItem(CollectionItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Id) || string.IsNullOrEmpty(item.ReuseIdentifier))
                throw new ArgumentException("Item ID and reuse identifier must be nonempty.");
        }

        static CollectionItem CopyItem(CollectionItem item)
        {
            ValidateItem(item);
            return item.Copy();
        }

        static CollectionSection CopySection(CollectionSection section)
        {
            var data = new CollectionSnapshot();
            data.Sections.Add(section);
            var copy = data.Copy();
            ValidateIdentities(copy);
            return copy.Sections[0];
        }
    }
}
