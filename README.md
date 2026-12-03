# GIMIMM

**简体中文** · [English](README.en.md)

GIMIMM 是一款 Windows 上的 GIMI Mod 管理器。它管理 GIMI 工作区的 `Mods` 目录，可以分类浏览、批量导入、切换启停、归档和恢复 Mod，也可以保存多套启用预设。

[快速开始](#快速开始) · [日常使用](#日常使用) · [数据与恢复](#数据与恢复) · [从源码运行与发布](#从源码运行与发布) · [维护与后续计划](#维护与后续计划)

## 快速开始

1. 在 Windows x64 上解压发布包，再运行其中的 `GIMIMM.exe`。发布包已包含 .NET 运行时。如果手上是源码，请看[从源码运行与发布](#从源码运行与发布)。
2. 点击主窗口顶栏的工作区路径，选择包含 `d3dx.ini` 的 **GIMI 根目录**。例如选择 `D:\GIMI`。
3. 从左侧「全部」浏览现有 Mod，或把 Mod 文件夹、ZIP、7z、RAR 拖到中间列导入。7z 和 RAR 需要可用的 7-Zip。

每个 `Mods` 一级子目录是一个管理单元。启停通过添加或移除 `disabled-` 前缀实现，因此工作区需使用标准的 GIMI 加载规则。在 `d3dx.ini` 的 `[Include]` 下，管理器会检查唯一的 `include_recursive = Mods` 和 `exclude_recursive = DISABLED*`。其他递归排除项只允许 `desktop.ini`。

## 日常使用

### 浏览与整理

- 左侧是分类和收藏入口。角色、衣装和武器先显示对象卡片，再进入该对象的 Mod 列表。卡片显示 Mod 数量和当前启用的描述，可以按状态和对象属性筛选。右侧属性组可单独折叠，返回卡片页会恢复筛选与滚动位置。
- Mod 列表同时显示工作区目录和归档包。先按收藏排序，再按已启用、未启用、已归档排序，同组按当前界面语言的名称排序。同名工作区副本和归档包在计数时合并，详情提供相互定位。
- Mod 唯一标识是去掉 `disabled-` 后的完整名称。新分类或编辑保存时，第一个下划线前写对象或分类的固定 ID，其余是描述。例如 `disabled-Amber_夜间_衣装` 显示为「安柏 夜间 衣装」。现有名称可通过对象名称和分类别名识别，无法识别的前缀归入待分类。
- 「更改信息」可以修改分类、对象和描述，有同名归档时可勾选同步改名。描述最多 100 字，保留各语言的文字和数字，其他字符用下划线分隔。分类优先使用文件夹名称，INI 锚点哈希提供角色、衣装和武器的归属建议。

### 导入、启停与预览

- 从顶栏选择文件，或向中间列拖入多个压缩包和 Mod 文件夹。每个压缩包按一个 Mod 导入。导入时可编辑信息、点击哈希候选填入归属，或跳过编辑，把 Mod 以禁用状态放入待分类。取消可结束余下导入，已完成项会保留。
- 每个角色、每件衣装、每把武器各自最多启用一个 Mod。启用新版本时会自动禁用同对象的旧版本。双击列表中的工作区 Mod 可切换启停，在设置中可以关闭。
- 「多选」可以跨分类保留选择，全选和反选作用于当前列表。批量操作会显示实际变更和跳过原因。
- 详情显示路径、大小、哈希命中及是否包含 `merged.ini`。工作区 Mod 的 INI 检查范围是根目录到第 3 层。选中工作区 Mod 后，可以向详情拖入图片或按 `Ctrl+V` 添加预览。预览支持切换、滚轮缩放和拖动。图片无法读取时使用 GIMIMM 标识。

### 归档与恢复

| 操作 | 结果 |
| --- | --- |
| 归档 | 将 Mod 打包为 ZIP 或 7z，校验通过后移走工作区副本。归档包名不含 `disabled-`。 |
| 恢复 | 在工作区创建禁用的副本，同时保留归档包。 |
| 删除 | 永久删除选中的工作区 Mod 或归档包。删除工作区 Mod 时会建议先归档。 |

默认归档位置为当前工作区的 `Archive` 子目录，界面显示 `GIMI/Archive`。在设置中指定自定义位置后，切换工作区时仍使用该位置。首次归档默认选择 ZIP，之后记住上次确认的格式，单项和批量共用。

导入、归档和恢复的进度显示在底部消息栏。点击「中断」可以取消尚未提交的项目并清理暂存内容，已提交的项目会保留。正在提交的项目会先完成安全写入。

### 预设、收藏与设置

- 顶栏可保存当前启用状态，也可新建、编辑和应用预设。预设只存放计划启用的 Mod 标识。应用时会启用可用成员，禁用名单外已启用的可见 Mod，并报告已归档或找不到的成员。空预设会关闭所有可见 Mod。非空预设的成员全部不可用时会保留当前启用状态。
- 查看或应用预设时，程序可根据操作历史修复缺失成员的改名引用。编辑器可搜索添加成员、移除现有成员，并查看归档和缺失状态。
- 界面采用 Material 3 样式。主题可选浅色、深色或跟随系统。语言可选简体中文、English 或跟随系统，非中文系统默认回退到英文。设置还提供隐藏空分类、隐藏空对象、恢复窗口布局等选项。
- 设置中的操作历史支持搜索和查看结果明细。底部消息有日志时，点击「详情」可直接定位对应记录。资源管理器中增删或改名 `Mods` 一级子目录会自动反映到列表。修改 INI 或素材后，可刷新或切换到其他 Mod 再切回以重新读取详情。

## 数据与恢复

| 位置 | 用途 |
| --- | --- |
| `<GIMI 根目录>\.GIMIMM` | 工作区的唯一标识，包含格式版本和校验值。移动工作区时请保留该文件。 |
| `%LOCALAPPDATA%\GIMIMM\session.json` | 全局偏好、窗口及列宽布局、上次工作区、手动指定的归档位置。 |
| `%LOCALAPPDATA%\GIMIMM\Workspaces\<ID>\` | 该工作区的 `Profiles`、Mod 收藏、对象收藏、敏感标记和操作历史。 |
| `%LOCALAPPDATA%\GIMIMM\temp\` | 文件操作的临时锁和事务记录，用于恢复中断的操作。 |

标识缺失或校验失败时，程序会创建新标识并使用新的本地工作区数据目录。若要备份 Mod 和个人配置，请保留工作区（含 `.GIMIMM`）、归档包及对应的本地 `Workspaces\<ID>` 目录。遇到未完成的写入时，重新打开或刷新工作区可重试事务恢复。操作历史可用于查看结果，永久删除的文件需要从自己的备份找回。

## 从源码运行与发布

项目使用 C#、WPF 和 .NET 10。请在 Windows 上安装 **.NET 10 SDK**，然后在项目根目录执行：

```powershell
dotnet run --project .\GIMIMM.csproj
```

以下目录由 Git 忽略，新检出的仓库可按用途准备：

| 目录 | 准备方式 |
| --- | --- |
| `tools/7zip/` | 发布前，放入 Windows x64 的 `7z.exe`、同版 `7z.dll`、`License.txt`、`copying.txt` 和 `NOTICE.txt`。ZIP 导入和归档不依赖 7-Zip。[7-Zip](https://www.7-zip.org/) |
| `Resources/ObjectArt/` | 可选的对象卡片图。构建前运行图片脚本补齐资源，或手工提供各分类目录下的 `<对象 ID>.png`。缺图时使用内置标识。 |
| `Resources/IdleImages/` | 可选的详情区空闲图片。构建前可在此放入 PNG。缺图时使用内置标识。 |

生成包含 7-Zip 的 Windows x64 自包含发布目录，并将整个目录打包成 ZIP。

```powershell
dotnet publish .\GIMIMM.csproj -c Release -r win-x64 --self-contained true -o .\bin\publish\win-x64
Compress-Archive -Path .\bin\publish\win-x64 -DestinationPath .\bin\publish\GIMIMM-win-x64.zip -Force
```

发布目录包含 `GIMIMM.exe`、运行时文件、中英文界面资源及 `tools/7zip`。分类、对象目录、锚点和构建时已有的空闲图及卡片图嵌入应用程序集。上传 ZIP 到 GitHub Releases 时，在发布说明附上对应版本的第三方声明和源码链接。

## 维护与后续计划

| 内容 | 位置 |
| --- | --- |
| 分类、各语言名称与筛选选项 | [Classification.json](Resources/Data/Classification.json) |
| 角色、衣装、武器和属性 | [ObjectCatalog.json](Resources/Data/ObjectCatalog.json) |
| 按对象 ID 保存的 INI 锚点 | [ModelAnchorIndex.json](Resources/Data/ModelAnchorIndex.json) |
| 英文中性资源与简体中文文案 | [Strings.resx](Localization/Strings.resx) · [Strings.zh-CN.resx](Localization/Strings.zh-CN.resx) |
| HoYoWiki 目录和卡片图片更新脚本 | [目录更新](tools/ObjectCatalogAndArt/update_object_catalog.ps1) · [图片更新](tools/ObjectCatalogAndArt/fetch_wiki_images.ps1) |

在项目根目录运行以下 PowerShell 脚本。目录脚本保护空、荧、派蒙三条基础记录，并同步其余对象的名称和属性。图片脚本读取当前目录，只补缺图。

```powershell
.\tools\ObjectCatalogAndArt\update_object_catalog.ps1
.\tools\ObjectCatalogAndArt\fetch_wiki_images.ps1
```

| 优先级 | 计划 |
| --- | --- |
| 高 | 完善文件操作回归测试，覆盖跨盘、占用、损坏归档、中断恢复。增加批量导入容量预检和失败项重试。 |
| 中 | 支持待分类批量整理、工作区配置备份、归档健康检查、别名和锚点本地覆盖。 |
| 中 | 优化大库的局部刷新、卡片首轮滚动和长历史查询，评估更小的卡片图片。 |
| 按需 | 增加 INI 加载冲突诊断、快捷键和参数预设，以及 Mod 来源和版本管理。 |

已有性能改动包括按行复用对象卡片、后台解码、合并大批列表变更和单次归档预检扫描。此前隔离 Release 测试中，1,250 条目反选的中位数从 507 ms 降至 9.2 ms，129 张角色卡片首次拖动的单步 P95 从 176 ms 降至 51 ms。快速拖动仍可能出现长帧。

界面行为和文件操作规则发生变化时，请同步更新两份 README。界面基于 [MaterialDesignInXamlToolkit](https://github.com/MaterialDesignInXAML/MaterialDesignInXamlToolkit)。
