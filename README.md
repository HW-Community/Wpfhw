<h1 align="center">Wpfhw</h1>

<p align="center">
  <strong>一个用 Modrinth API 制作的 Modrinth 资源下载器</strong>
</p>

<p align="center">
  <a href="https://github.com/HW-Community/Wpfhw/stargazers">
    <img src="https://img.shields.io/github/stars/HW-Community/Wpfhw?style=for-the-badge&logo=github&color=blue" alt="GitHub stars">
  </a>
  <a href="https://github.com/HW-Community/Wpfhw/network/members">
    <img src="https://img.shields.io/github/forks/HW-Community/Wpfhw?style=for-the-badge&logo=github&color=blue" alt="GitHub forks">
  </a>
  <a href="https://github.com/HW-Community/Wpfhw/blob/main/LICENSE">
    <img src="https://img.shields.io/github/license/HW-Community/Wpfhw?style=for-the-badge&color=brightgreen" alt="GitHub license">
  </a>
</p>

Wpfhw 是一款基于 WPF 构建的 Windows 桌面应用，通过 [Modrinth API](https://docs.modrinth.com) 帮你搜索、浏览和下载 Minecraft 模组、整合包、资源包和光影包。告别浏览器里来回翻页的繁琐操作，在一个窗口里完成从检索到下载的全部流程。内置的「下载」页同时支持原版游戏的多线程并行安装。

---

## 目录

- [功能特性](#功能特性)
- [截图预览](#截图预览)
- [下载与安装](#下载与安装)
- [使用说明](#使用说明)
- [技术栈](#技术栈)
- [本地开发](#本地开发)
- [参与贡献](#参与贡献)
- [开源协议](#开源协议)
- [致谢](#致谢)

---

## 功能特性

- **资源搜索** — 关键词检索 Modrinth 全站资源，支持按下载量、关注数、更新时间等维度排序
- **多类型支持** — 模组（mod）、整合包（modpack）、资源包（resourcepack）、光影包（shader）一网打尽
- **精细筛选** — 按游戏版本、加载器（Fabric / Forge / Quilt / NeoForge 等）、分类标签过滤结果
- **版本管理** — 查看每个项目的全部历史版本，按游戏版本和加载器筛选可用文件
- **一键下载** — 选中版本即可直接下载到本地，无需跳转浏览器
- **原版游戏下载** — 从 Mojang 版本清单中挑选任意正式版 / 快照，一键安装客户端、依赖库与全部资源文件
- **多线程并行下载** — 原版游戏的客户端、依赖库、资源文件同时下载（默认 8 线程，可在设置中调整），安装期间页面不锁定，可继续挑选其他版本并行安装
- **嵌入式加载器** — 安装原版后可选择追加 Fabric / Forge，并自动创建对应的启动实例
- **断点续传与校验** — 下载中途取消或网络中断后再次安装会从断点继续，并按 SHA-1 / 大小校验文件完整性
- **现代 UI** — v26.1.1 全新界面设计与视觉美化，操作流畅直观
- **原生体验** — 纯 WPF 桌面应用，启动快、占用低，离线浏览已缓存的项目信息

## 截图预览

> 新版界面

![Wpfhw 主界面](screenshots/logo.png)

<!-- 将截图文件放入仓库的 screenshots/ 目录，并替换上方文件名即可 -->

## 下载与安装

### 系统要求

- Windows 10 1809 及以上版本
- 屏幕分辨率不低于 1280×720
- 框架依赖版需要 [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0/runtime)；自包含单文件版无需安装 .NET

### 获取最新版本

前往 [Releases 页面](https://github.com/HW-Community/Wpfhw/releases) 下载最新发行版：

1. 找到标记为「最新」的版本
2. 下载附件中的安装包或便携版压缩包
3. 安装版双击运行 `.exe` 安装；解压后直接运行 `Wpfhw.exe`

### 首次启动

首次打开应用时无需额外配置，程序会自动连接 Modrinth API。如遇网络问题，请检查代理设置是否正确；原版游戏下载源可在「设置 → 原版游戏下载源」中切换。

## 使用说明

### 下载资源

1. 在顶部「下载」页左侧选择资源类型：原版游戏 / 模组 / 资源包 / 光影 / 整合包
2. 输入关键词（如 `sodium`、`fabric api`，支持中文），选择游戏版本和加载器后点击搜索
3. 点击搜索结果中的项目卡片，进入详情页；在版本列表中按游戏版本筛选
4. 选择目标版本，点击下载按钮，文件将保存到设定的下载目录中

### 安装原版游戏

1. 在「下载」页左侧选择「原版游戏」，按关键词搜索，或按正式版 / 快照筛选
2. 点击某个版本右侧的「安装」（双击版本行也可以），安装任务立即进入队列
3. 如果需要加载器，直接点该行的「Fabric」或「Forge」按钮，安装原版后会接着装加载器
4. 安装期间页面不会锁定，可以继续搜索并安装其他版本——它们会并行执行

点击「全部安装」可以把当前列表里所有未安装的版本一次性加入队列。

### 任务管理

- 主界面右下角的悬浮球实时显示所有下载 / 安装任务的进度，点击可展开任务列表
- 每个任务显示分类、当前步骤、进度条，可单独取消；也可一键「全部取消」或「清空已完成」
- 任务在后台并行执行，可随时切回其他页面

### 常见操作

| 操作 | 说明 |
|------|------|
| 修改下载路径 | 设置 → 默认下载文件夹 |
| 切换资源类型 | 下载页左侧的二级导航 |
| 查看项目主页 | 详情页点击「访问 Modrinth」 |
| 调整原版下载线程数 | 设置 → 下载 → 多线程数（默认 8，建议 8-16） |
| 切换原版下载源 | 设置 → 游戏 → 原版游戏下载源 |
| 查看进行中的任务 | 主界面右下角的任务管理悬浮球 |

## 技术栈

| 层级 | 技术 |
|------|------|
| UI 框架 | WPF（Windows Presentation Foundation） |
| 开发语言 | C# |
| 运行时 | .NET 10（框架依赖版需安装 Desktop Runtime；自包含版已内置） |
| API 对接 | Modrinth API v2（`https://api.modrinth.com/v2`） |
| 原版数据源 | Mojang Piston Meta 版本清单 / BMCLAPI 镜像 / Fabric Meta / Forge Maven |
| 并行下载 | `Parallel.ForEachAsync` + 带并发信号的共享 `HttpClient` 下载引擎（仅用于原版游戏） |
| HTTP 请求 | `HttpClient` / RESTful 调用 |
| 数据格式 | JSON |

### Modrinth API 要点

Wpfhw 基于以下核心接口实现功能：

- `GET /v2/search` — 按关键词搜索项目，支持 facets 多维过滤和排序
- `GET /v2/project/{id|slug}` — 获取项目详情
- `GET /v2/project/{id|slug}/version` — 获取项目的全部版本列表
- `GET /v2/version_file/{hash}` — 通过文件哈希查询版本信息

API 要求所有请求携带唯一标识的 `User-Agent` 头，格式建议为 `HW-Community/Wpfhw/版本号`。完整文档参见 [Modrinth API 文档](https://docs.modrinth.com)。

### 原版下载流程

- `GET version_manifest_v2.json` — 版本清单（BMCLAPI 优先，失败回退 Mojang）
- `GET /version/{id}/json` — 版本 JSON，决定客户端、依赖库、资源索引
- 下载项一次性拆分为任务列表，按「设置」中的线程数并行抓取，全部通过同一个下载引擎：
  - 同一目标文件生成稳定的 `.part` 分片，支持断点续传
  - 按 SHA-1 / 大小校验，失败自动切换镜像源并重试

## 本地开发

### 环境准备

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（x64）
- Visual Studio 2022 或 2026（工作负载：使用 C++ 的桌面开发，含 Windows SDK）

### 构建步骤

在仓库根目录运行 `build.bat`（`wpfhw\build.bat` 与 `native\build.bat` 都会转到根目录脚本）：

```bat
build.bat
```

默认构建 Release 并一次产出三种发布形态。也可以指定配置和形态：

```bat
build.bat Release all
build.bat Release self
build.bat Release fx-single
build.bat Release fx-full
build.bat Debug all
```

| 形态 | 产物 | 目标机要求 |
|------|------|-----------|
| `self` | `dist\Release\self-contained-single\Wpfhw.exe` | 无需安装 .NET |
| `fx-single` | `dist\Release\framework-single\Wpfhw.exe` | .NET 10 Desktop Runtime x64 |
| `fx-full` | `dist\Release\framework-full\` | .NET 10 Desktop Runtime x64 |

WPF 主程序会把 native 的托盘/CLI 组件作为资源嵌入，单文件产物仍然只有一个 exe；首次运行时释放到 `%LOCALAPPDATA%\Wpfhw\native\`。native 独立工具仍会编译到 `native\bin\Release\Wpfhw.exe`。

命令行用法（三种发布形态均可用）：

```bat
dist\Release\framework-single\Wpfhw.exe
dist\Release\framework-single\Wpfhw.exe search sodium
dist\Release\framework-single\Wpfhw.exe download fabric-api
```

## 参与贡献

欢迎提交 Issue 和 Pull Request。

1. Fork 本仓库
2. 创建功能分支（`git checkout -b feature/your-feature`）
3. 提交更改（`git commit -m 'feat: 添加某个功能'`）
4. 推送到分支（`git push origin feature/your-feature`）
5. 发起 Pull Request 并描述改动内容

提交信息建议遵循 [Conventional Commits](https://www.conventionalcommits.org) 规范。

## 开源协议

本项目采用 [Mozilla Public License 2.0](LICENSE) 开源。

## 致谢

- [Modrinth](https://modrinth.com) — 提供 Minecraft 模组分发平台及开放的 REST API
- [Modrinth API 文档](https://docs.modrinth.com) — 完整的接口参考
- [BMCLAPI](https://bmclapi2.bangbang93.com) — 原版资源、依赖库与资源文件的国内镜像
- [Fabric](https://fabricmc.net) / [Minecraft Forge](https://files.minecraftforge.net) — 加载器元数据与安装器
- 所有为本项目提出建议和反馈的用户

---

<p align="center">Made with ❤️ by HW-Community</p>
