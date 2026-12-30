# FF14 国服卫月插件 · 公开测试

Windows x64 · 国服卫月 API 15 · 三个插件可分别安装

**复制下面这一行，添加到卫月的第三方插件仓库。**

```text
https://raw.githubusercontent.com/FiVE0016/FF14-Plugins/main/repo.json
```

| 图标 | 插件与命令 | 主要功能 | 版本与文档 |
| --- | --- | --- | --- |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-AetherGhost/849d360ab7ea5f6e40fc74ceddc12396bfc3660a/images/icon.png" width="42" height="42" alt=""> | **机灵 · AETHER GHOST** <br>`/windowfix` | 窗口与插件管理、PvE 战斗辅助、轨道转移 | [1.0.10.176 公测 1](https://github.com/FiVE0016/FF14-AetherGhost/releases/tag/v1.0.10.176-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-AetherGhost/blob/849d360ab7ea5f6e40fc74ceddc12396bfc3660a/docs/%E6%9C%BA%E7%81%B5.md) · [源码](https://github.com/FiVE0016/FF14-AetherGhost/tree/849d360ab7ea5f6e40fc74ceddc12396bfc3660a) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Dredgen/4c179d214d83243d29c72305bb52d0ac3c7bfefd/Dredgen/images/icon.png" width="42" height="42" alt=""> | **德瑞捷 · DREDGEN** <br>`/dredgen` | PvP 循环、战术地图、雷达与赛后复核 | [1.0.0.75 公测 1](https://github.com/FiVE0016/FF14-Dredgen/releases/tag/v1.0.0.75-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Dredgen/blob/4c179d214d83243d29c72305bb52d0ac3c7bfefd/Dredgen/README.md) · [源码](https://github.com/FiVE0016/FF14-Dredgen/tree/4c179d214d83243d29c72305bb52d0ac3c7bfefd) |
| <img src="https://raw.githubusercontent.com/FiVE0016/FF14-Wayfinder/a4a6dd3d6301ad5713b1e56933bf177063709860/Wayfinder/images/icon.png" width="42" height="42" alt=""> | **WAYFINDER** <br>`/wf` | 任务进度、路线规划、自动交互与系列任务接续 | [1.0.0.44 公测 1](https://github.com/FiVE0016/FF14-Wayfinder/releases/tag/v1.0.0.44-beta.1) <br>[使用说明](https://github.com/FiVE0016/FF14-Wayfinder/blob/a4a6dd3d6301ad5713b1e56933bf177063709860/Wayfinder/README.md) · [源码](https://github.com/FiVE0016/FF14-Wayfinder/tree/a4a6dd3d6301ad5713b1e56933bf177063709860) |

> **启用前请留意**
> 这是玩家维护的第三方公测项目。插件可以自动战斗、移动或交互，使用这些功能存在账号处罚风险。请先阅读[国服官方社区规则](https://ff.web.sdo.com/ff14risingstones/index.html)，了解风险后再决定是否使用。

## 安装

1. 在游戏内打开卫月设置，在「插件」中找到「第三方插件」或「自定义插件仓库」。
2. 粘贴上面的 `repo.json` 地址，添加、启用并保存。仅需添加一次，无需打开卫月全局测试版选项。
3. 打开插件安装器，刷新列表，搜索 `AETHER GHOST`、`DREDGEN` 或 `WAYFINDER`，按需安装。
4. 首次启用时，请阅读许可并自行确认。同一卫月配置下，三款插件共用相同许可文本的确认记录。输入表中命令打开设置。

如果曾经安装开发版，请先停用同名开发版再安装仓库版。更新时从安装器检查更新。停止公测时请先停用或卸载插件，再移除订阅地址。

## 开始前先检查这些设置

- **机灵**　默认开启自动修理。与修理 NPC 交互可能花费金币修理身上和兵装库中的装备。可在「道具与收纳 → 自动修理」中关闭。`/agtravel stop` 仅停止当前旅行，已提交的传送或排队可能仍需在游戏中取消。
- **德瑞捷**　自动模式可能在进入 PvP 时启动循环。关窗不会停止循环。`/dredgen off` 可停止当前场景的循环，更换场景后会按设置重新判断。请先检查循环模式和自动启动选项。
- **WAYFINDER**　默认会在接取普通任务后尝试自动出发。关窗后仍可执行。`/wayfinder settings` 可调整接取、续接和交通费用。`/wayfinder stop` 可停止当前执行。若 `/wf` 与其他插件冲突，可用 `/wayfinder`。
- **寻路依赖**　同区地面导航可选用 Navex、vnavmesh 或 MappingTheRealm。多段跨区、城内换乘、飞行等路线可能需要 MappingTheRealm。请按功能提示安装需要的依赖。

## 反馈与下载

[提交问题](https://github.com/FiVE0016/FF14-Plugins/issues/new) 时请写明插件版本、卫月版本、复现步骤、期望结果和实际结果。请遮挡角色名、账号、本机路径等隐私信息，不要上传完整日志和私人配置。

点击表格中的版本号可查看对应的 GitHub 预发布页。每个版本的安装包名为 `latest.zip`，文件校验值见发行说明。GitHub 自动生成的 Source code 压缩包供开发者构建使用。

## 许可与署名

本项目全部程序代码均由人工智能生成。项目作者没有任何编程基础，负责提出需求、设计功能、制定交互与运行逻辑、测试验证、方案取舍及持续迭代。

自有代码适用[非商业使用与源码共享许可 1.1](https://github.com/FiVE0016/FF14-AetherGhost/blob/849d360ab7ea5f6e40fc74ceddc12396bfc3660a/LICENSE)。仅限非商业使用，对外提供衍生产品或服务时须同步公开对应版本的完整源码并沿用相同许可。详见[作者声明](https://github.com/FiVE0016/FF14-AetherGhost/blob/849d360ab7ea5f6e40fc74ceddc12396bfc3660a/docs/%E4%BD%9C%E8%80%85%E5%A3%B0%E6%98%8E.md)。

第三方素材适用各自的条款。请参阅 [Lucide 图标许可](https://github.com/FiVE0016/FF14-AetherGhost/blob/849d360ab7ea5f6e40fc74ceddc12396bfc3660a/Art/Lucide.LICENSE) 和[德瑞捷主题标志与音效说明](https://github.com/FiVE0016/FF14-Dredgen/blob/4c179d214d83243d29c72305bb52d0ac3c7bfefd/Dredgen/README.md)。本项目与游戏运营方及相关权利人无隶属关系，未获官方背书。
