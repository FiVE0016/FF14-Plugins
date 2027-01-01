# FF14 国服卫月插件 · 公开测试

Windows x64 · 国服卫月 API 15 · 一个订阅地址，四款插件按需安装。

**AETHER GHOST　把常用插件窗口收进一组页签。**

在「窗口管理 → 窗口与组合」统一管理可托管的插件窗口。在「行为设置」开启隐藏到屏幕角落，将组合最大化或切到无边框全屏。点半透明三角形就能把屏幕留给游戏，再点一次继续调设置。三角形的位置、颜色和透明度都能调整。

**DREDGEN　掌控你的战场。**

前线的冰还剩多少，看一眼绿圈就知道。开启自动循环和「自动攻击中立资源」后，敌人进入设定范围，就只用普攻和基础连段打冰，把其他技能留给交锋。

**WAYFINDER　掌控你的旅程。**

五位村民已经问过三位？游戏记录了逐人进度时，回来就能接着找剩下的两位。批量清理地图任务时，碰到副本先跳过，继续做下一项。

**复制下面这一行，添加到卫月的第三方插件仓库。**

```text
https://raw.githubusercontent.com/FiVE0016/FF14-Plugins/main/repo.json
```

| 图标 | 插件与命令 | 主要功能 | 版本与文档 |
| --- | --- | --- | --- |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-AetherGhost/f78e2e74e74ee7205972c69744c57ddf74f39fc0/images/icon.png" width="42" height="42" alt=""> | **AETHER GHOST** <br>`/windowfix` | 跨插件诊断与故障回放、窗口组合、住宅行程与 PvE 战斗辅助 | [1.0.10.204 公测 1](https://github.com/FiVE0016/FF14-AetherGhost/releases/tag/v1.0.10.204-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-AetherGhost/blob/f78e2e74e74ee7205972c69744c57ddf74f39fc0/docs/%E6%9C%BA%E7%81%B5.md) · [源码](https://github.com/FiVE0016/FF14-AetherGhost/tree/f78e2e74e74ee7205972c69744c57ddf74f39fc0) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Dredgen/f78dc357a127780563141392c90fe4a8a72d9d5b/Dredgen/images/icon.png" width="42" height="42" alt=""> | **DREDGEN** <br>`/dredgen` | PvP 循环、战术地图、圣灵药追击与单场匿名战斗导出 | [1.0.0.96 公测 1](https://github.com/FiVE0016/FF14-Dredgen/releases/tag/v1.0.0.96-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Dredgen/blob/f78dc357a127780563141392c90fe4a8a72d9d5b/Dredgen/README.md) · [源码](https://github.com/FiVE0016/FF14-Dredgen/tree/f78dc357a127780563141392c90fe4a8a72d9d5b) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Wayfinder/83e75f9662d93eec5f12943d208aba483db5b635/Wayfinder/images/icon.png" width="42" height="42" alt=""> | **WAYFINDER** <br>`/wf` | 实时任务解析、线索答题、动态寻路与整图连续执行 | [1.0.0.77 公测 1](https://github.com/FiVE0016/FF14-Wayfinder/releases/tag/v1.0.0.77-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Wayfinder/blob/83e75f9662d93eec5f12943d208aba483db5b635/Wayfinder/README.md) · [源码](https://github.com/FiVE0016/FF14-Wayfinder/tree/83e75f9662d93eec5f12943d208aba483db5b635) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Sparrow/39a1f077871d51b5380fdde32827da7385070573/Sparrow/images/icon.png" width="42" height="42" alt=""> | **SPARROW** <br>`/sparrow` | 导航组件，保留已有用户的更新入口 | [0.2.0.19 公测 1](https://github.com/FiVE0016/FF14-Sparrow/releases/tag/v0.2.0.19-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Sparrow/blob/39a1f077871d51b5380fdde32827da7385070573/README.md) · [源码](https://github.com/FiVE0016/FF14-Sparrow/tree/39a1f077871d51b5380fdde32827da7385070573) · [许可](https://github.com/FiVE0016/FF14-Sparrow/blob/39a1f077871d51b5380fdde32827da7385070573/LICENSE) |

> **启用前请留意**
> 这是玩家维护的第三方公测项目。插件可以自动战斗、移动或交互，使用这些功能存在账号处罚风险。请先阅读[国服官方社区规则](https://ff.web.sdo.com/ff14risingstones/index.html)，了解风险后再决定是否使用。

## 关于 DR 兼容支持的调整

非常遗憾，我们已下架现有的 Daily Routines（DR）兼容功能。后续开发将不再提供对 DR 的兼容支持，短期内也不会恢复。

DR 把许多会改变游戏正常逻辑的功能和我们认为符合游戏规范的便利功能放在一起。我们担心混用可能增加账号被检测的风险。多个插件同时改变同一行为，也很难判断故障是否由我们的插件引起。为了能复现问题、查明原因并修复自己的缺陷，我们不得不做出这个决定。

## 安装

1. 在游戏内打开卫月设置，在「插件」中找到「第三方插件」或「自定义插件仓库」。
2. 粘贴上面的 `repo.json` 地址，添加、启用并保存。仅需添加一次，无需打开卫月全局测试版选项。
3. 打开插件安装器，刷新列表，搜索 `AETHER GHOST`、`DREDGEN`、`WAYFINDER` 或 `SPARROW`，按需安装。
4. AETHER GHOST、DREDGEN 和 WAYFINDER 在同一卫月配置下共用许可确认。SPARROW 适用独立许可，安装前请阅读对应仓库的许可全文。输入表中命令打开设置。

如果曾经安装开发版，请先停用同名开发版再安装仓库版。更新时从安装器检查更新。停止公测时请先停用或卸载插件，再移除订阅地址。

## 开始前先检查这些设置

- **AETHER GHOST**　默认开启自动修理。与修理 NPC 交互可能花费金币修理身上和兵装库中的装备。可在「道具与收纳 → 自动修理」中关闭。`/agtravel stop` 仅停止当前旅行，已提交的传送或排队可能仍需在游戏中取消。
- **DREDGEN**　自动模式可能在进入 PvP 时启动循环。关窗不会停止循环。关闭「自动循环」总开关或输入 `/dredgen stop` 即可停止。请先检查循环模式和自动启动选项。
- **WAYFINDER**　默认会在接取普通任务后尝试自动出发。关窗后仍可执行。`/wayfinder settings` 可调整接取、续接和交通费用。`/wayfinder stop` 可停止当前执行。若 `/wf` 与其他插件冲突，可用 `/wayfinder`。
- **SPARROW**　同区导航会尝试避开敌人，无法保证完全不引怪。用 `/sparrow stop` 停止当前路线。用 `/wf stop` 停止任务。
- **寻路依赖**　AETHER GHOST、WAYFINDER 和 DREDGEN 会按场景选择导航。探路者由原作者另行分发，安装后需在其设置中允许其他插件调用。适用路段优先尝试探路者，失败后按场景交给 SPARROW。建议本次一并更新已安装的插件。

## 反馈与下载

[提交问题](https://github.com/FiVE0016/FF14-Plugins/issues/new) 时请写明插件版本、卫月版本、复现步骤、期望结果和实际结果。请遮挡角色名、账号、本机路径等隐私信息，不要上传完整日志和私人配置。

点击表格中的版本号可查看对应的 GitHub 预发布页。每个版本的安装包名为 `latest.zip`，文件校验值见发行说明。GitHub 自动生成的 Source code 压缩包供开发者构建使用。

## 许可与署名

本项目全部程序代码均由人工智能生成。项目作者没有任何编程基础，负责提出需求、设计功能、制定交互与运行逻辑、测试验证、方案取舍及持续迭代。

自有代码适用[非商业使用与源码共享许可 1.1](https://github.com/FiVE0016/FF14-AetherGhost/blob/f78e2e74e74ee7205972c69744c57ddf74f39fc0/LICENSE)。仅限非商业使用，对外提供衍生产品或服务时须同步公开对应版本的完整源码并沿用相同许可。详见[作者声明](https://github.com/FiVE0016/FF14-AetherGhost/blob/f78e2e74e74ee7205972c69744c57ddf74f39fc0/docs/%E4%BD%9C%E8%80%85%E5%A3%B0%E6%98%8E.md)。

第三方素材适用各自的条款。请参阅 [Lucide 图标许可](https://github.com/FiVE0016/FF14-AetherGhost/blob/f78e2e74e74ee7205972c69744c57ddf74f39fc0/Art/Lucide.LICENSE) 和[DREDGEN 主题标志与音效说明](https://github.com/FiVE0016/FF14-Dredgen/blob/f78dc357a127780563141392c90fe4a8a72d9d5b/Dredgen/README.md)。本项目与游戏运营方及相关权利人无隶属关系，未获官方背书。
