# FF14 国服卫月插件 · 公开测试

Windows x64 · 国服卫月 API 15 · 一个订阅地址，四款插件按需安装。

> **兼容性提醒**　四款插件均与 Daily Routines（DR）不兼容，请勿同时启用。

## 统一订阅

将下面的地址添加到卫月第三方插件仓库。已订阅的玩家无需重新添加。

```text
https://raw.githubusercontent.com/FiVE0016/FF14-Plugins/main/repo.json
```

| 插件与命令 | 功能 | 文档 |
| --- | --- | --- |
| [AETHER GHOST](AetherGhost/) · `/windowfix` | 将常用窗口收进一组页签，管理热键栏、出行和战斗辅助。 | [使用说明](AetherGhost/docs/机灵.md) |
| [DREDGEN](Dredgen/) · `/dredgen` | 查看战场资源、调整 PvP 战斗辅助和复盘对局。 | [使用说明](Dredgen/Dredgen/README.md) |
| [WAYFINDER](Wayfinder/) · `/wf` | 查询可接任务，追踪进度并按地图连续执行任务。 | [使用说明](Wayfinder/Wayfinder/README.md) |
| [SPARROW](Sparrow/) · `/sparrow` | 规划步行、飞行和潜水路线，预览路线并回放行程。 | [使用说明](Sparrow/README.md) |

四款插件独立更新。主分支包含各自的公开源码，当前订阅版本以 [repo.json](repo.json) 为准。查看[各版本安装包和对应源码](https://github.com/FiVE0016/FF14-Plugins/releases)。

> **启用前请留意**
> 这是玩家维护的第三方公测项目。插件可以自动战斗、移动或交互，使用这些功能存在账号处罚风险。请先阅读[国服官方社区规则](https://ff.web.sdo.com/ff14risingstones/index.html)，了解风险后再决定是否使用。

## 关于 DR 兼容支持的调整

非常遗憾，我们已下架现有的 Daily Routines（DR）兼容功能。后续开发将不再提供对 DR 的兼容支持，短期内也不会恢复。

DR 把许多会改变游戏正常逻辑的功能和我们认为符合游戏规范的便利功能放在一起。我们担心混用可能增加账号被检测的风险。多个插件同时改变同一行为，也很难判断故障是否由我们的插件引起。为了能复现问题、查明原因并修复自己的缺陷，我们不得不做出这个决定。

## 安装

1. 在游戏内打开卫月设置，在「插件」中找到「第三方插件」或「自定义插件仓库」。
2. 粘贴上面的 `repo.json` 地址，添加、启用并保存。仅需添加一次，无需打开卫月全局测试版选项。
3. 打开插件安装器，刷新列表，搜索 `AETHER GHOST`、`DREDGEN`、`WAYFINDER` 或 `SPARROW`，按需安装。
4. AETHER GHOST、DREDGEN 和 WAYFINDER 在同一卫月配置下共用许可确认。SPARROW 适用独立许可，安装前请阅读各插件目录下的许可全文。输入表中命令打开设置。

如果曾经安装开发版，请先停用同名开发版再安装仓库版。更新时从安装器检查更新。停止公测时请先停用或卸载插件，再移除订阅地址。

## 开始前先检查这些设置

- **AETHER GHOST**　默认开启自动修理。与修理 NPC 交互可能花费金币修理身上和兵装库中的装备。可在「道具与收纳 → 自动修理」中关闭。`/agtravel stop` 仅停止当前旅行，已提交的传送或排队可能仍需在游戏中取消。
- **DREDGEN**　自动模式可能在进入 PvP 时启动循环。关窗不会停止循环。关闭「自动循环」总开关或输入 `/dredgen stop` 即可停止。请先检查循环模式和自动启动选项。
- **WAYFINDER**　默认会在接取普通任务后尝试自动出发。关窗后仍可执行。`/wayfinder settings` 可调整接取、续接和交通费用。`/wayfinder stop` 可停止当前执行。若 `/wf` 与其他插件冲突，可用 `/wayfinder`。
- **SPARROW**　同区导航会尝试避开敌人，无法保证完全不引怪。用 `/sparrow stop` 停止当前路线。用 `/wf stop` 停止任务。
- **寻路依赖**　AETHER GHOST、WAYFINDER 和 DREDGEN 会按场景选择导航。探路者由原作者另行分发，安装后需在其设置中允许其他插件调用。旗标行程由 AETHER GHOST 的 `/agflag` 启动，优先使用 SPARROW。WAYFINDER 已内置部分短程寻路，探路者在适用时作为备用。建议本次一并更新已安装的插件。

## 反馈与下载

[提交问题](https://github.com/FiVE0016/FF14-Plugins/issues/new) 时请写明插件版本、卫月版本、复现步骤、期望结果和实际结果。请遮挡角色名、账号、本机路径等隐私信息，不要上传完整日志和私人配置。

每个版本的安装包名为 `latest.zip`。GitHub 自动生成的 Source code 压缩包供开发者构建使用。

## 许可与署名

本项目全部程序代码均由人工智能生成。项目作者没有任何编程基础，负责提出需求、设计功能、制定交互与运行逻辑、测试验证、方案取舍及持续迭代。

AETHER GHOST、DREDGEN、WAYFINDER 使用[非商业使用与源码共享许可](AetherGhost/LICENSE)。SPARROW 适用[独立许可](Sparrow/LICENSE)。仅限非商业使用，对外提供衍生产品或服务时须同步公开对应版本的完整源码并沿用相应许可。详见[作者声明](AetherGhost/docs/作者声明.md)。
