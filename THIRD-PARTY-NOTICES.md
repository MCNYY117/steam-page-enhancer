# 第三方与来源说明

Steam 网页增强（Steam Page Enhancer）的界面、CDP 注入服务和网络请求代码为本项目独立编写。页面增强的思路参考了以下公开作品；本项目整体以 GPL-3.0 发布。

## 创意工坊大图修复

- **Steam 创意工坊大图修复**，作者 **X.I.U**（XIU2）
  - 项目：<https://github.com/XIU2/UserScript>
  - Greasy Fork：<https://greasyfork.org/zh-CN/scripts/397666-steam-workshop-image-repair>
  - 许可证：GPL-3.0
  - 原理：在 `steamcommunity.com/sharedfiles/filedetails/*` 等页面文档加载完毕后，如果 `onYouTubeIframeAPIReady` 是可调用函数就调用它，以补齐 Steam 自带图片画廊初始化。
- 本项目的 `WorkshopFix.js` 通过 Steam 内置浏览器的 CEF 调试接口调用同一个 Steam 公共函数，并增加了幂等判断、错误提示和等待逻辑。

## Steam 历史最低价格查询

- **Steam 历史最低价格查询** 的原始脚本作者：**软妹币玩家、byzod**
  - 原始脚本许可证：GPL-3.0 或任何更新版本。
  - 社区优化版本：<https://github.com/zhengyang3552/SteamHistoryLowestPriceQuery>
  - 原脚本查询 `POST https://api.augmentedsteam.com/prices/v2`，参数为 `country`、`apps` / `subs` / `bundles`、`voucher: true`、`shops: [61]`，并读取返回的 `current`、`lowest`、`bundled` 与 `urls`。
- 本项目的 `StorePriceInject.js` 沿用相同的查询参数与展示字段，但由后台进程用 DoH 直连获取数据、通过 CDP 写入页面 DOM；不依赖用户脚本管理器的 `GM_xmlhttpRequest`，也不依赖 Steam 页面跨域访问价格接口。

## Steam 内置浏览器调试接口

- Steam 客户端内置 CEF（Chromium Embedded Framework）的本地调试接口。
- Steam 命令行选项说明：<https://developer.valvesoftware.com/wiki/Command_line_options_(Steam)>（`-cef-enable-debugging`）。
- 在 Steam 安装目录放置 `.cef-enable-remote-debugging` 标记文件的社区实践：<https://github.com/PhantomGamers/SFP/issues/97>、<https://github.com/FrogTheFrog/moondeck-buddy/pull/210>。
- 本程序只访问该接口的本机回环地址 `127.0.0.1:8080`，使用 `Runtime.evaluate` 执行页面辅助脚本，不修改 Steam 程序二进制。

## 数据与接口

- Steam 商店搜索/详情：`https://store.steampowered.com/api/storesearch/`、`/api/appdetails`
- Steam 创意工坊页面：`https://steamcommunity.com/sharedfiles/filedetails/`
- Steam 图片 CDN：`images.steamusercontent.com`
- 历史价格：**Augmented Steam** / **IsThereAnyDeal**（<https://api.augmentedsteam.com/prices/v2>、<https://www.isthereanydeal.com/>）
- DoH 解析：AliDNS（`dns.alidns.com`）、DNSPod（`doh.pub`）

这些接口均为公开可访问的数据服务，本项目与它们没有隶属或合作关系；接口的可用性、价格准确性和更新延迟由各服务方决定。

## 授权

原功能脚本采用 GPL-3.0（或 “GPL-3.0 or later”）。为保持一致的开放授权，本项目以 **GPL-3.0** 发布，完整条款见 `LICENSE`。

Steam 及相关标识是 Valve Corporation 的商标；本项目为非官方独立工具。
