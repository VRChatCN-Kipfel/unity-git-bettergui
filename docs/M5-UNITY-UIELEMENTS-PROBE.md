# Unity 2022.3 UIElements 控件可用性实测报告

- 测试环境：`Unity 2022.3.22f1c1`（`D:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe`）
- 测试工程：`E:\Users\30885\gitui-smoke-host`（`Packages/manifest.json` 以 `file:E:/Users/30885/unity-git-bettergui` 引用本包）
- 测试方法：一次性探针 `KF.GitUI.UIElementsProbe.Run`，对 `UnityEngine.UIElementsModule` 程序集做**全程序集类型反射** + 成员级探测，输出完整日志存档于 `D:\.cache\unity-p2.log`
- 测试时间：2026-10-12
- 定位：为 M5 差距矩阵提供**事实依据**，取代对 Unity 2022.3 控件能力的猜测

---

## 0. 结论速览

| 问题 | 结论 |
|---|---|
| `VisualElement` 承载程序集 | `UnityEngine` + `UnityEngine.UIElementsModule`（两个都有，跨程序集转发） |
| 探针类型总数 | 64 探测 / **54 可用** / **10 缺失** |
| **`MultiColumnListView`** | **✅ 可用**（含 `Columns` / `Column`）——这是本次最重要的发现 |
| **`Toolbar*` 全家** | **❌ 全部 9 个缺失** |
| `PropertyField` / `InspectorElement` | ❌ 缺失 |
| `VisualElement.dataSource` | ❌ 缺失（2022.3 只有 `itemsSource`） |

---

## 1. 可用清单（54 项）

### 1.1 布局与容器

| 控件 | 对 git GUI 的意义 |
|---|---|
| `TwoPaneSplitView` | 三栏布局（已在用） |
| `ScrollView` / `Scroller` | 滚动容器（已在用） |
| `Foldout` | 折叠分区（已在用） |
| `Box` / `GroupBox` | 分组容器，Commit 面板分区可用 |
| `Panel` | 根面板 |
| `IMGUIContainer` | IMGUI 嵌入容器（迁移 BlameWindow 时可作过渡） |

### 1.2 虚拟化列表（关键）

| 控件 | 说明 |
|---|---|
| `ListView` + `BaseVerticalCollectionView.fixedItemHeight` + `virtualizationMethod` | 虚拟化列表（已在用） |
| `TreeView` + `fixedItemHeight` / `makeItem` / `bindItem` | 虚拟化树（已在用） |
| **`MultiColumnListView`** + **`Columns`** + **`Column`** + **`.columns`** | **多列虚拟化表格，2022.3 可用** |
| **`MultiColumnTreeView`** | **多列虚拟化树，2022.3 可用** |
| `BaseListView.itemsSource` | 数据源绑定（`dataSource` 才有的是 2023+） |

> **意义**：`GraphTable` 的「图谱列 + 消息列 + refs 列」可以改用 `MultiColumnListView`，
> 由 UITK 负责行虚拟化与回收，`graphColumn` 降级为一个按可见区间绘制的 cell 渲染器。
> 这是解决 P0 硬伤「GraphTable 全量 200 行」的**正路**，优于手写 `scrollOffset → [firstRow,lastRow]`。

### 1.3 输入与编辑

`TextField`、`Toggle`、`Button`、`RepeatButton`、`DropdownField`、`EnumField`、
`Slider`、`SliderInt`、`MinMaxSlider`、`ProgressBar`、`RadioButton`、`RadioButtonGroup`、
`Vector2Field`、`Vector3Field`、`RectField`、`Label`。

### 1.4 弹窗与富内容

`PopupWindow`（✅ 可用，2022.3 就有）、`TemplateContainer`、`VisualTreeAsset`（UXML 模板）、
`StyleSheet`（外部 `.uss`）。

### 1.5 自绘与事件

`Painter2D`（`BeginPath` / `MoveTo` / `LineTo` / `Arc` / `Fill` / `Stroke` 全部可用）、
`MeshGenerationContext`、`VisualElement.generateVisualContent`、
`VisualElement.schedule`、`VisualElement.RegisterCallback`、`VisualElement.MarkDirtyRepaint`、
事件：`ClickEvent` / `PointerMoveEvent` / `KeyDownEvent` / `WheelEvent` /
`NavigationMoveEvent` / `FocusEvent` / `BlurEvent`。

> `NavigationMoveEvent` 可用 ⇒ **键盘导航（↑↓/Tab）可以自己做**，不必依赖 JetBrains 那套焦点系统。

---

## 2. 缺失清单（10 项）与替代方案

| 缺失 | JetBrains 侧对应物 | 影响 | 替代方案 |
|---|---|---|---|
| **`Toolbar`** | JetBrains 工具条容器 | 搜索/筛选工具条无现成容器 | 用 `VisualElement` + `flexDirection.Row` + `style.padding*` 手拼（本仓库 `toolbar` 已是这么做的，GitWindow.cs:2565-2596） |
| **`ToolbarSearchField`** | JetBrains Log 顶栏搜索框 | **无现成搜索框** | `TextField` + 左侧 `Label`("🔍") 手拼；`TextField` 在 2022.3 支持 `isPasswordField`，但无内置清除按钮，需自绘一个 `Button("×")` |
| `ToolbarMenu` | 下拉菜单按钮 | 分支筛选等 | 已有 `Button` + `GenericMenu`（本仓库 `ShowBranchFilterMenu` 模式） |
| `ToolbarBreadcrumbs` | 当前 filter 链导航 | filter 面包屑 | 手拼：`Label` + `Button("×")` 序列 |
| `ToolbarButton` / `ToolbarToggle` / `ToolbarSpacer` / `ToolbarPopupSearchField` | 工具条子件 | — | `Button` / `Toggle` / 空 `VisualElement(flexGrow=1)` 直接替代 |
| `PropertyField` | JetBrains 设置页字段绑定 | 设置页无自动绑定 | 手写字段行（`Label` + 控件） |
| `InspectorElement` | JetBrains Inspector | — | 手写 |

**结论：缺失的 10 项全部可以用 `VisualElement` 组合替代，无一构成阻塞。**
唯一代价是 `ToolbarSearchField` 需要自绘清除按钮，且 UITK 的 `TextField` 无原生占位符（placeholder）API，
需用一个绝对定位的半透明 `Label` 模拟。

---

## 3. API 级缺失

| 缺失 API | 说明 | 应对 |
|---|---|---|
| `VisualElement.dataSource` | 2023+ 的统一数据绑定入口 | 用 `ListView.itemsSource` / `MultiColumnListView` 的列绑定 |
| `TreeView.viewRequest` | 2023+ 的树请求 API | 2022.3 用 `SetRootItems` / `TreeViewItemData`（本仓库 ChangesTree 已在用） |

---

## 4. 对 M5 路线图的直接影响

| 原定方案 | 实测后的修正 |
|---|---|
| 手写 `scrollOffset → [firstRow,lastRow]` 虚拟化 | **改用 `MultiColumnListView`**，让 UITK 做行虚拟化；`graphColumn` 改为 cell 级 `generateVisualContent` 渲染器 |
| 「搜索工具栏需等 Unity 升级」 | **现在就能做**：`TextField` + 手拼清除按钮 + `GenericMenu` 筛选 |
| 「Toolbar 系列缺失导致 JetBrains 顶栏无法复刻」 | 可复刻 90%，只是每个子件都要手拼，视觉上用 `.uss`（`StyleSheet` 可用）拉齐 |

---

## 5. 复现方式

```powershell
# 探针文件（一次性，用完删除）：Editor/UIElementsProbe.cs，命名空间 KF.GitUI
# 注意：-executeMethod 对多级命名空间（KF.GitUI.Probe.X）解析失败，必须与
#       I18nSmokeTest 同为 KF.GitUI 一级命名空间（实测踩坑）。

# 第一遍：仅编译（-executeMethod 与首次编译同批会找不到类）
& 'D:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe' -batchmode -nographics `
  -projectPath 'E:\Users\30885\gitui-smoke-host' -quit

# 第二遍：执行探针
& 'D:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe' -batchmode -nographics `
  -projectPath 'E:\Users\30885\gitui-smoke-host' -executeMethod 'KF.GitUI.UIElementsProbe.Run'
```

> 取 Unity 退出码必须用 `Start-Process -Wait -PassThru`，PowerShell 的 `&` 调用不等待 Unity.exe。

完整日志：`D:\.cache\unity-p2.log`。
