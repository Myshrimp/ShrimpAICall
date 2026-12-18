# AICall

通过 C# 特性将 Unity 游戏中的方法、状态、实体和事件公开给外部客户端。工具参数由 JSON Schema 描述，游戏逻辑在 Unity 主线程执行。

| 目录 | 内容 |
| --- | --- |
| [Packages/com.gameai.aicall](Packages/com.gameai.aicall/README.md) | 独立 Unity 包，包含 Runtime、Editor、Two Markers 示例和可选的 Python 桥接工具 |
| [Example/AIAgent](Example/AIAgent/README.md) | 可选的本机 Codex 助手、聊天窗口、提醒和个人 MCP 权限面板 |

## 安装核心包

使用 Unity 2022.3 或更高版本。推荐在项目的 `Packages/manifest.json` 的 dependencies 中添加 Git 依赖。下例使用本机仓库，请按实际位置调整路径，并将两个 `<commit>` 替换为同一个完整提交哈希（在仓库根目录运行 `git rev-parse HEAD`）。仅使用核心时省略第二项。

```json
{
  "com.gameai.aicall": "git+file:///E:/Projects/Unity/AICall?path=/Packages/com.gameai.aicall#<commit>",
  "com.gameai.aicall.example": "git+file:///E:/Projects/Unity/AICall?path=/Example/AIAgent#<commit>"
}
```

也可以从磁盘安装核心的 [package.json](Packages/com.gameai.aicall/package.json)。同一项目不要同时保留嵌入包和 Git 包，或同时导入两份助手源码。

自定义程序集引用 `AICall.Runtime`，脚本使用 `GameAI.Calls` 命名空间。可以从 Package Manager 的 Samples 中导入 Two Markers，在示例场景中直接体验 JSON 调用。核心只依赖 Unity 和 Newtonsoft.Json，无需配置模型或启动网络服务。

## 可选助手

需要对话窗口时，同时添加上面的 Example 包。接入方法见[示例说明](Example/AIAgent/README.md)。窗口依赖 Unity UI。模型调用使用本机 Codex CLI，可能产生费用。

## 打包

在本仓库根目录执行以下命令即可生成 Unity 可安装的 tgz。Example 留在仓库中，不随核心包分发。

```powershell
npm pack ./Packages/com.gameai.aicall --ignore-scripts
```

本仓库维护核心包和可选助手的源码。更新时保留 Unity 的 .meta 文件，在此提交修改后，再更新使用方清单中的提交哈希，让 Unity 重新解析并更新锁文件。不要在 Library/PackageCache 中修改代码。
