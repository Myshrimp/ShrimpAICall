# AIAgent 示例

这个示例通过本机 Codex CLI 调用 AICall 工具，带 F2 聊天窗口、战斗提醒和编辑器 MCP 权限面板。只使用 AICall 核心时可跳过整个示例。示例仅在 Unity 编辑器和桌面 Development Build 启用。

## 接入

1. 在项目清单中同时引用核心包 `com.gameai.aicall` 和示例包 `com.gameai.aicall.example`，分别指向同一 Git 提交的 `/Packages/com.gameai.aicall` 与 `/Example/AIAgent`。示例依赖 Unity UI（`com.unity.ugui`）。若曾复制助手到 Assets，请先移出旧副本以免重复编译。
2. 在场景中放置一个 AICallCenter、一个 EventSystem 和一个带 RectTransform 的空物体。把 AIChatWindow 挂到空物体，窗口会自行创建 Canvas。跨场景使用时让窗口跟随持久化根对象。使用传统 Input API 的项目可直接按 F2。
3. 本机安装 Codex CLI，确保 Unity 进程能找到可执行文件和模型服务商配置。必要时把进程环境变量 AICALL_CODEX_PATH 指向原生可执行文件。无需开启 AICall HTTP。模型调用会发送玩家消息、历史及工具数据并可能产生费用。
4. 打开窗口后默认只读。向助手询问当前已注册的工具，或导入核心包的 Two Markers 示例后查询标记位置。示例不会创建战斗世界。

若用自定义程序集创建窗口，引用 `AICall.Example`，在 AICallCenter 就绪后执行以下代码。已经手动挂载窗口时无需再次创建。

```csharp
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
var chat = new UnityEngine.GameObject("AIChat", typeof(UnityEngine.RectTransform));
chat.transform.SetParent(transform, false);
var window = chat.AddComponent<GameAI.Example.AIChatWindow>();
#endif
```

有异步切场景流程时，为 `window.IsSceneLoading` 提供返回 bool 的查询函数。直接使用 `AIAgent` 时也可设置同名属性。未设置时立即查询工具。输入系统可根据 `AIChatWindow.IsTyping` 暂停玩家移动。

## 战斗事件与权限

战斗提醒使用全局事件。低血量读取 `battle_player_hp` 的 percent、previousPercent，换波读取 `battle_wave` 的 wave、fromWave，升级读取 `battle_level_up` 的 level、fromLevel。退出或重开战局时发布 `battle_ended`。没有这些事件时，聊天和工具调用仍可使用。接入其他业务时可调整 AIBattleAlerts 和 AIAgent 的提示词。

手动聊天与自动分析各有独立的个人 MCP 设置，默认隔离。可在 AICall 调试窗口选择白名单或完整模式。游戏写权限不能限制外部 MCP 服务。自动分析需手动开启，每次最多 3 次，间隔至少 30 秒。

Windows 隔离和白名单模式在调用期间锁定个人 Codex 配置，配置为链接或加锁失败时停止调用。非 Windows 平台已有个人配置时，这两种模式会停止调用。聊天和自动分析默认不会修改个人配置。
