# CollectionUI

适用于 Unity 2022.3 UGUI 的分组瀑布流组件，支持等宽列、标签换行、自由尺寸和 RTL 排列。

## 安装与演示

在 Unity 的 `Window → Package Manager → + → Add package from git URL` 输入：

```text
https://github.com/zhangguozhong/CollectionUI.git?path=/Assets/CollectionUI#v1.3.0
```

也可下载 [CollectionUI.unitypackage](https://github.com/zhangguozhong/CollectionUI/raw/refs/tags/v1.3.0/Builds/CollectionUI.unitypackage) 导入。两种方式任选其一。安装后从 `Tools → Collection UI` 打开演示，可体验滚动列表、普通节点展开和刷新加载。

## 显示一个列表

1. **滚动列表**：创建 Unity Scroll View，在挂有 `ScrollRect` 的节点添加 `CollectionView`，确认 Viewport 和 Content 引用已设置。**完整展开**：在普通 UI 节点添加 `CollectionView`，勾选 `Auto Height` 可让高度随内容变化。
2. 创建 Cell 预制体，挂上继承 `CollectionCell` 的脚本，在 `OnBind(LayoutEntry entry)` 中读取 `entry.Item.Data` 并更新显示。
3. 在容器有有效宽度后注册模板、提交数据。使用 asmdef 的业务程序集需引用 `CollectionUI`。

```csharp
// using CollectionUI;
collection.RegisterTemplate("card", cellPrefab);
var section = new CollectionSection { Id = "feed" };
section.Layout.Mode = LayoutMode.Columns;
section.Layout.ColumnCount = 2;
section.Layout.HorizontalSpacing = 12;
section.Layout.VerticalSpacing = 16;
section.Items.Add(new CollectionItem
{
    Id = "card-1", ReuseIdentifier = "card",
    Size = ItemSize.Fixed(0, 160), // 宽度 0 表示填满可用列宽
    Data = model
});
var snapshot = new CollectionSnapshot();
snapshot.Sections.Add(section);
collection.ApplySnapshot(snapshot);
```

标签换行用 `LayoutMode.Flow`，自由尺寸用 `LayoutMode.Skyline`。业务决定尺寸时，将条目设为 `ItemSize.Measured()`，提交前设置 `collection.MeasureItem`，根据数据和可用宽度返回 `Vector2`。从右向左排列时设置 `section.Layout.Direction = LayoutDirection.RightToLeft`。

## 更新与交互

- **分页或中间插入**：将本批条目依次加入 `changes.InsertItem(sectionId, startIndex + i, item)`。删除用 `changes.RemoveItem(itemId)`。整批只调用一次 `collection.ApplyChanges(changes)`，普通条目 ID 在集合内须唯一。
- **更新内容**：只改显示用 `ReloadItems(ids)`，尺寸变化用 `InvalidateItemSize(id)`。视口宽度变化时组件自动调整布局。
- **分组**：用 `section.Header` 设置组头，在滚动节点添加 `CollectionStickyHeaders` 开启吸顶，调用 `ScrollToSection(sectionId)` 定位。
- **刷新加载**：在同一节点添加 `CollectionLoader`，将 ScrollRect 设为 Elastic，配置顶部和底部 loading 预制体。订阅 `RefreshRequested`、`LoadMoreRequested` 或 `PreloadRequested` 发起请求。返回后先核对 `ActiveRequestId`，在主线程提交数据，再调用对应的 `CompleteRefresh`、`CompleteLoadMore` 或 `CompletePreload`。分页完成时传入实际的 `hasMore`。
