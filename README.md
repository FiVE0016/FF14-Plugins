# FF14 国服卫月插件 · 公开测试

Windows x64 · 国服卫月 API 15 · 一个订阅地址，三款插件按需安装。

**AETHER GHOST　掌控你的游戏环境。**

读条时走不动，哪个插件在限制移动？把重叠的开关摆在一起，自己选谁接管。关错了，单独恢复这一项。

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
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-AetherGhost/ac9f3ba6b23d830b5b6c6ebd3225f26a17fa39ea/images/icon.png" width="42" height="42" alt=""> | **AETHER GHOST** <br>`/windowfix` | 跨插件协调、职业热键栏、窗口组合、轨道转移与 PvE 战斗辅助 | [1.0.10.178 公测 1](https://github.com/FiVE0016/FF14-AetherGhost/releases/tag/v1.0.10.178-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-AetherGhost/blob/ac9f3ba6b23d830b5b6c6ebd3225f26a17fa39ea/docs/%E6%9C%BA%E7%81%B5.md) · [源码](https://github.com/FiVE0016/FF14-AetherGhost/tree/ac9f3ba6b23d830b5b6c6ebd3225f26a17fa39ea) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Dredgen/06141c461cc5698ce28b6b787db43b238d9f9820/Dredgen/images/icon.png" width="42" height="42" alt=""> | **DREDGEN** <br>`/dredgen` | PvP 循环、战术地图、圣灵药追击与赛后伤害复核 | [1.0.0.76 公测 1](https://github.com/FiVE0016/FF14-Dredgen/releases/tag/v1.0.0.76-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Dredgen/blob/06141c461cc5698ce28b6b787db43b238d9f9820/Dredgen/README.md) · [源码](https://github.com/FiVE0016/FF14-Dredgen/tree/06141c461cc5698ce28b6b787db43b238d9f9820) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Wayfinder/b59ce2e6e73f23c7aefb99a47bcc85e9c5ccd5e1/Wayfinder/images/icon.png" width="42" height="42" alt=""> | **WAYFINDER** <br>`/wf` | 实时任务解析、动态寻路、整图批量执行与系列任务接续 | [1.0.0.45 公测 1](https://github.com/FiVE0016/FF14-Wayfinder/releases/tag/v1.0.0.45-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Wayfinder/blob/b59ce2e6e73f23c7aefb99a47bcc85e9c5ccd5e1/Wayfinder/README.md) · [源码](https://github.com/FiVE0016/FF14-Wayfinder/tree/b59ce2e6e73f23c7aefb99a47bcc85e9c5ccd5e1) |

> **启用前请留意**
> 这是玩家维护的第三方公测项目。插件可以自动战斗、移动或交互，使用这些功能存在账号处罚风险。请先阅读[国服官方社区规则](https://ff.web.sdo.com/ff14risingstones/index.html)，了解风险后再决定是否使用。

## 安装

1. 在游戏内打开卫月设置，在「插件」中找到「第三方插件」或「自定义插件仓库」。
2. 粘贴上面的 `repo.json` 地址，添加、启用并保存。仅需添加一次，无需打开卫月全局测试版选项。
3. 打开插件安装器，刷新列表，搜索 `AETHER GHOST`、`DREDGEN` 或 `WAYFINDER`，按需安装。
4. 首次启用时，请阅读许可并自行确认。同一卫月配置下，三款插件共用相同许可文本的确认记录。输入表中命令打开设置。

如果曾经安装开发版，请先停用同名开发版再安装仓库版。更新时从安装器检查更新。停止公测时请先停用或卸载插件，再移除订阅地址。

## 开始前先检查这些设置

- **AETHER GHOST**　默认开启自动修理。与修理 NPC 交互可能花费金币修理身上和兵装库中的装备。可在「道具与收纳 → 自动修理」中关闭。`/agtravel stop` 仅停止当前旅行，已提交的传送或排队可能仍需在游戏中取消。
- **DREDGEN**　自动模式可能在进入 PvP 时启动循环。关窗不会停止循环。`/dredgen off` 可停止当前场景的循环，更换场景后会按设置重新判断。请先检查循环模式和自动启动选项。
- **WAYFINDER**　默认会在接取普通任务后尝试自动出发。关窗后仍可执行。`/wayfinder settings` 可调整接取、续接和交通费用。`/wayfinder stop` 可停止当前执行。若 `/wf` 与其他插件冲突，可用 `/wayfinder`。
- **寻路依赖**　同区地面导航可选用 Navex、vnavmesh 或 MappingTheRealm。多段跨区、城内换乘、飞行等路线可能需要 MappingTheRealm。请按功能提示安装需要的依赖。

## 反馈与下载

[提交问题](https://github.com/FiVE0016/FF14-Plugins/issues/new) 时请写明插件版本、卫月版本、复现步骤、期望结果和实际结果。请遮挡角色名、账号、本机路径等隐私信息，不要上传完整日志和私人配置。

点击表格中的版本号可查看对应的 GitHub 预发布页。每个版本的安装包名为 `latest.zip`，文件校验值见发行说明。GitHub 自动生成的 Source code 压缩包供开发者构建使用。

## 许可与署名

本项目全部程序代码均由人工智能生成。项目作者没有任何编程基础，负责提出需求、设计功能、制定交互与运行逻辑、测试验证、方案取舍及持续迭代。

自有代码适用[非商业使用与源码共享许可 1.1](https://github.com/FiVE0016/FF14-AetherGhost/blob/ac9f3ba6b23d830b5b6c6ebd3225f26a17fa39ea/LICENSE)。仅限非商业使用，对外提供衍生产品或服务时须同步公开对应版本的完整源码并沿用相同许可。详见[作者声明](https://github.com/FiVE0016/FF14-AetherGhost/blob/ac9f3ba6b23d830b5b6c6ebd3225f26a17fa39ea/docs/%E4%BD%9C%E8%80%85%E5%A3%B0%E6%98%8E.md)。

第三方素材适用各自的条款。请参阅 [Lucide 图标许可](https://github.com/FiVE0016/FF14-AetherGhost/blob/ac9f3ba6b23d830b5b6c6ebd3225f26a17fa39ea/Art/Lucide.LICENSE) 和[DREDGEN 主题标志与音效说明](https://github.com/FiVE0016/FF14-Dredgen/blob/06141c461cc5698ce28b6b787db43b238d9f9820/Dredgen/README.md)。本项目与游戏运营方及相关权利人无隶属关系，未获官方背书。
