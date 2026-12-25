<p align="center">
  <img src="docs/icon.png" width="128" alt="Steam 网页增强图标" />
</p>

<h1 align="center">Steam 网页增强</h1>

<p align="center">
  在 Steam 客户端内置浏览器中自动修复创意工坊预览大图，并显示 Steam 历史最低价标签。
</p>

<p align="center">
  Windows 10/11 x64 · 自包含单文件 · GPL-3.0 · 无需脚本管理器或额外运行时
</p>

> 这是一个非官方独立项目，与 Valve 没有隶属关系。Steam 是 Valve Corporation 的商标。

## 它会做什么

| 功能 | 在 Steam 内的效果 |
| --- | --- |
| **创意工坊大图修复** | 打开工坊物品页后，原本黑屏的主预览大图恢复正常；调用的是 Steam 自带的画廊初始化函数 |
| **Steam 历史最低价** | 打开商店 App / Sub / Bundle 页面时，在原有购买选项里显示 Steam 历史最低价、当前价、折扣、是否平史低和进包记录 |

![Steam 商店页内的历史最低价标签](docs/screenshots/store-price-injected.png)

![Steam 工坊页内的预览大图修复效果](docs/screenshots/workshop-image-fixed.png)

![控制面板](docs/screenshots/control-panel.png)

## 下载与安装

前往 [Releases](https://github.com/MCNYY117/steam-page-enhancer/releases/latest) 下载 `SteamCompanion-win-x64.zip`。

1. 解压到一个文件夹。
2. 双击 **`Install.cmd`**（推荐）。它会：
   - 把程序复制到 `%LOCALAPPDATA%\Programs\SteamCompanion`；
   - 在当前用户的 `HKCU\...\Run` 注册登录自启（`--autostart`）；
   - 创建桌面和开始菜单快捷方式；
   - 创建 Steam 调试标记 `.cef-enable-remote-debugging`；
   - 登记到 Windows“已安装的应用”；
   - 在后台启动程序（隐藏到托盘）。
3. 如果安装时 Steam 已经在运行且是第一次启用，双击托盘图标打开控制面板，点击 **“启用并重启 Steam”** 并确认。之后重启电脑或重新登录 Windows 时，程序会随 Steam 自动就绪。

也可以不运行安装脚本：解压后直接运行 `SteamCompanion.exe`，在控制面板里点击“启用并重启 Steam”，勾选“开机自动启动”。

**卸载**：Windows“已安装的应用”里的 **Steam 网页增强**，或者解压目录里的 `Uninstall.cmd`。本程序创建的 Steam 调试标记会被一并清理（若标记原本就存在则保留）。

## Steam 更新会影响吗？

不能保证百分之百不受影响，但已经做了针对性的防护：

- **程序本体**安装在当前用户目录，开机自启也是独立注册表值，Steam 更新不会覆盖它们。
- **调试标记**：程序位于 Steam 安装目录的 `.cef-enable-remote-debugging` 如果被 Steam 更新清掉，已安装的程序会自动重建它，并在控制面板给出提示。若此时 Steam 正在运行，需要按提示重启一次 Steam。
- **页面结构**：两项增强依赖 Steam 内置页面的 DOM。如果未来 Steam 改版导致选择器失效，程序会在“最近提示”里显示“未找到购买选项”或“页面脚本执行失败”等提示，届时需要更新脚本。这是这类注入工具的正常维护面。
- **不强制打断 Steam**：程序绝不会自己结束正在运行的游戏或重启 Steam；只有你在控制面板点击“重启 Steam”并确认后才会执行。
- 程序会在 Steam 重启后自动重连，无需手动重新配置。

## 工作原理

1. Steam 安装目录下的空文件 `.cef-enable-remote-debugging` 会让 Steam 客户端在本机回环地址 `127.0.0.1:8080` 提供内置 CEF 浏览器的调试接口。
2. 程序常驻托盘，发现 Steam 内置浏览器里的适用页面后，通过该接口操作当前页面：
   - **工坊物品页**：在页面上下文中调用 Steam 自带的 `onYouTubeIframeAPIReady()`，让 Steam 自己的画廊初始化，因此不依赖 YouTube 是否可访问。
   - **商店页面**：读取当前页的购买选项和区域，查询 Augmented Steam 价格数据，然后把原生 DOM 价格面板写入当前的购买区。
3. 只有程序在后台运行且 Steam 带调试入口启动时，增强才会自动生效。

## 使用与状态

- 启动后控制面板会显示当前连接状态；平时程序在托盘，关闭窗口只是隐藏。
- 托盘图标双击打开控制面板，右键可以开关自启或退出。
- 控制面板的“工坊测试页”“史低测试页”会在 Steam 里打开示例页面。
- 如果页面刚打开，通常 1 秒左右自动出现效果；Steam 重启后也会自动重连。
- 退出程序后，新打开的页面不会再有标签或大图修复；重新启动程序即可。

| 状态 | 含义 |
| --- | --- |
| Steam 未运行 | 程序在后台等待；Steam 启动后会自动连接 |
| Steam 网页调试入口未启用 | 缺少标记文件，程序未能自动恢复时点击“启用并重启 Steam” |
| 正在等待 Steam 的本地调试端口… | Steam 可能还在启动，或稍等后点击“重启 Steam” |
| 已连接 Steam · 等待打开… | 连接正常，等待打开商店或工坊页面 |
| 已连接 Steam · 当前有 N 个适用网页 | 当前 Steam 页面已被识别并自动载入增强 |

## 网络与数据

- 历史低价：`https://api.augmentedsteam.com/prices/v2`，固定只查询 Steam 商店（`shops: [61]`），区域来自当前 Steam 页面的 `steamCountry` Cookie（默认 `cn`）。数据底层来自 IsThereAnyDeal，可能有延迟或遗漏。
- 价格请求默认通过 AliDNS / DNSPod 的 DoH 解析后直连，失败时回退到系统网络。
- Steam 页面本身能否加载仍取决于你的网络能否访问 Steam 域名。若无法打开 `steamcommunity.com`，请在系统中配置可用的代理或 VPN。
- 不登录 Steam 账号、不读取密码或账号令牌，只读取页面公开 DOM 和区域 Cookie；不收集遥测，也不向作者发送数据。

## 安全边界与已知限制

- 调试端口 `127.0.0.1:8080` 只监听本机回环地址，但本机其他程序理论上也能通过它调试 Steam 内置浏览器。请只在可信的本机环境使用。
- 不修改 Steam 的可执行文件或安装文件本体，只创建上述空标记文件。
- 只增强 Steam 内置浏览器中的：
  - `store.steampowered.com/(app|sub|bundle)/…`
  - `steamcommunity.com/(sharedfiles|workshop)/filedetails/…`
- 有些页面可能没有购买选项，或价格库没有收录；原因会显示在“最近提示”。
- 工坊页在部分网络下本身就打不开，这是网络连通性问题，不是注入失败。

## 从源码构建与测试

环境：Windows 10/11 x64、.NET 10 SDK、PowerShell 7（或 Windows PowerShell 5.1）。

```powershell
dotnet build .\src\SteamCompanion\SteamCompanion.csproj -c Release
dotnet run --project .\tests\SteamCompanion.SmokeTests\SteamCompanion.SmokeTests.csproj
pwsh -File .\scripts\publish.ps1
pwsh -File .\installer\Install.ps1 -StartHidden
```

`publish.ps1` 会生成自包含单文件 `dist/SteamCompanion/SteamCompanion.exe` 以及 `dist/SteamCompanion-win-x64.zip`。

想修改图标可运行 `python .\scripts\make_icon.py`（需要 Pillow、numpy）。

## 目录结构

| 路径 | 作用 |
| --- | --- |
| `src/SteamCompanion/` | WPF 托盘控制面板、CDP 注入服务、托盘与自启 |
| `src/SteamCompanion/Scripts/` | 嵌入的页面脚本：工坊画廊初始化、商店上下文探测、史低面板渲染 |
| `src/SteamCompanion.Core/` | 历史价格查询、DoH 直连、网络回退、页面解析工具 |
| `tests/SteamCompanion.SmokeTests/` | 核心自动化冒烟测试（含真实 Steam 价格接口请求） |
| `scripts/publish.ps1` | 自包含发布包构建 |
| `scripts/make_icon.py` | 图标生成脚本 |
| `installer/` | 安装、卸载脚本与双击用的 `.cmd` 包装 |
| `docs/` | 图标与验证截图 |
| `THIRD-PARTY-NOTICES.md` | 功能思路来源、数据来源与授权说明 |
| `LICENSE` | GPL-3.0 全文 |

## 验证记录

2026-12-25，v2.1.0：

- 真实 Steam 内置浏览器：商店 `app/1091500` 自动注入 `sub/367653`、`bundle/32470` 两个标签；工坊物品 `3829696854` 修复后主预览从黑屏恢复正常（`g_HighlightPlayer` 存在）。
- 在同一个 Steam 页面目标里来回切换商店页 → 工坊页 → 商店页，两项增强都能重新自动生效且不会持续重复注入。
- 通过控制面板“重启 Steam”后自动重连；模拟登录冷启动（先隐藏启动本程序，再启动 Steam）后，后台程序仍能自动注入。
- v2.1 额外实测：删除 Steam 调试标记后，已安装的后台程序会在数秒内自动重建它，无需手动重做安装。
- 29 项核心冒烟测试全部通过；包括 DoH 直连价格查询与真实工坊页面解析。
- 安装后的自包含 EXE、登录自启注册表值、桌面/开始菜单快捷方式、卸载项均已核对。

## 授权与致谢

本项目以 **GPL-3.0** 发布，完整条款见 `LICENSE`。原始页面脚本思路与数据来源的署名见 `THIRD-PARTY-NOTICES.md`。

- [X.I.U 的 UserScript 项目](https://github.com/XIU2/UserScript)（工坊大图修复思路，GPL-3.0）
- [SteamHistoryLowestPriceQuery](https://github.com/zhengyang3552/SteamHistoryLowestPriceQuery)（历史低价脚本的社区优化版本）
- [Augmented Steam](https://augmentedsteam.com/) / [IsThereAnyDeal](https://isthereanydeal.com/)（历史价格数据）

与 Valve、Augmented Steam、IsThereAnyDeal 及相关作者均无隶属关系。
