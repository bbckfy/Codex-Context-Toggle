# Codex Context Toggle · 上下文开关

[English](README.md) · [下载 Windows x64 安装程序](https://github.com/bbckfy/Codex-Context-Toggle/releases/latest/download/Codex-Context-Toggle-Setup.exe) · [发行说明和校验值](https://github.com/bbckfy/Codex-Context-Toggle/releases/latest)

在 Codex 桌面端用鼠标切换单个对话的上下文窗口。保留当前对话，无需发送切换指令。下次正常聊天时，浮窗会显示 Codex 报告的实际容量。

![开关从默认窗口进入待核验状态，下一轮显示实际长窗口。](docs/toggle.gif)

*演示使用实际控件和模拟数据。窗口大小由模型决定。*

## 安装与使用

1. 先运行一次 Microsoft Store 版 Codex 桌面端（x64），然后完整退出。
2. 从 [发行页](https://github.com/bbckfy/Codex-Context-Toggle/releases/latest) 下载 **Codex-Context-Toggle-Setup.exe**。阅读下方的安装说明，运行安装程序并确认。安装包未做代码签名，可对照 `SHA256SUMS.txt` 校验文件，或[自行编译](docs/development.md)。
3. 重新打开 Codex，进入本地对话。窗口在前台时，右上方会出现开关。若提示「待测量」，正常聊一轮，让 Codex 返回用量即可。
4. **先看开关下方的对话名称。** 默认跟随最近使用的已加载对话，可能与当前可见标签不同。点击名称可以固定目标对话，再点击开关切换。

拖动左侧六个圆点可以移动开关。右键可以切换中英文、恢复位置或收至托盘。点击系统托盘的绿色图标即可重新显示。使用浮窗无需 Python。

## 怎么判断切换是否生效

| 显示 | 含义 |
| --- | --- |
| 切换中 | 对话空闲，正在用新窗口重新加载原会话。 |
| 已排队 | 当前还在回复。等本轮正常完成后再切换。 |
| 待核验 | 已请求新窗口，下一轮正常聊天后确认实际容量。 |
| 数字 | Codex 最近一次报告的有效窗口。 |
| 空间不足 | 已用量加上 16,000 个 token 的预留空间会达到目标窗口或压缩阈值，本次不缩小。 |
| 未生效 | 实际容量与目标不一致，将鼠标悬停在开关上可看详情。 |

灰色对应模型默认窗口，绿色对应长窗口。长窗口取模型目录上限和 100 万中的较小值。两档都会把该对话的自动压缩阈值设为目标窗口的 90%。实际容量和压缩时机由 Codex 决定。

例如，模型默认 272,000、上限 872,000、可用比例 95% 时，实际可用窗口分别是 **258,400** 和 **828,400**。本工具无法突破模型上限。重启程序或卸载对话后，单个对话的选择可能重置。

## 安装范围与隐私

这是独立开发的实验性 Windows 辅助工具。Codex 更新可能改变启动和会话恢复行为。

- 安装时自动定位商店版软件包，核对本机缓存的 Codex 运行时与软件包内程序的 SHA-256。发行包不包含 OpenAI 程序文件。
- 程序安装在 `%LOCALAPPDATA%\Programs\CodexContextToggle`。安装器把当前用户的 `CODEX_CLI_PATH` 指向本地转接程序。遇到其他启动配置会停止安装。
- **桌面端的消息会在内存中经过转接程序。** 转接程序不记录聊天正文，不开启网络监听，也不发送统计数据。官方 Codex 继续按原有方式联网。
- 状态保存在 `$CODEX_HOME/context-toggle`，包括对话标识、模型名称、用量、切换请求和浮窗偏好。对话标题来自本地索引。默认的 `CODEX_HOME` 是 `%USERPROFILE%\.codex`。
- 点击开关不会改动全局上下文设置。[可选聊天插件](docs/development.md#optional-chat-plugin)只在明确要求全局修改时才写用户配置，修改前会备份。备份可能包含私密设置，请勿上传。

## 卸载和排查

完整退出 Codex，等托盘图标消失，再次运行**同一个安装程序**并确认卸载。程序仅在启动变量仍指向本工具时清除它，保留本地偏好、对话历史和单独安装的插件。升级请先卸载旧版，再运行新版安装程序。

如果更新后无法启动 Codex，先卸载本工具，单独打开官方客户端一次以刷新运行时，再安装兼容版本。若安装程序已丢失，可在 Windows「环境变量」里检查用户级 `CODEX_CLI_PATH`，仅在它仍指向本工具的 `ContextSwitch.exe` 时删除该项。

实测环境为 Windows 10 x64、桌面端 26.1218.14179.0 和 CLI 0.180.0-alpha.5.1。发行测试使用隔离安装、本机官方运行时和模拟对话。Windows 11、其他客户端版本和多个客户端同时连接同一会话的情况尚未验证。适用范围为桌面端本地对话，暂不保证远程、临时或子会话可用。

## 开发与致谢

[编译和测试](docs/development.md) · [提交问题](https://github.com/bbckfy/Codex-Context-Toggle/issues)

空闲时重新加载会话的思路参考了 [Fandy-ust 的 Context Manager](https://github.com/Fandy-ust/codex-context-control)。详见 [来源说明](NOTICE) 和 [第三方许可](third_party)。本项目采用 [MIT 许可](LICENSE)，由社区独立开发，与 OpenAI 无隶属关系。
