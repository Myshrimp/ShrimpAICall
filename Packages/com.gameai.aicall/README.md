# AICall

`com.gameai.aicall` 为 Unity 游戏提供可发现的 JSON 工具。运行时只依赖 Unity 和 Newtonsoft.Json。可在游戏内直接调用，也可以接入本机 HTTP、MCP 或 WebSocket 客户端。

## 安装

使用 Unity 2022.3 或更高版本。核心包包含 Runtime、Editor、Two Markers 示例和可选的 Python 桥接工具。AIAgent、聊天 UI 和本机 Codex 接入均为包外示例，安装核心无需引入它们。在 Package Manager 的加号菜单选择从 tarball 安装并选择 `com.gameai.aicall-1.0.0.tgz`，也可从磁盘选择本包的 `package.json`。使用独立程序集的调用方在 asmdef 中引用 `AICall.Runtime`，脚本引用 `GameAI.Calls`。

1. 在启动场景新建根对象，添加 `AICallCenter`。根对象会跨场景保留，无需重复挂载。
2. 将以下组件挂到场景对象，进入 Play 模式。
3. 打开 `Window > AICall > 调试窗口`，选择 `read_position`，点击「填入调用示例」再执行。也可以选中 AICallCenter 直接使用 Inspector。

```csharp
using GameAI.Calls;
using UnityEngine;

public sealed class PositionTools : MonoBehaviour
{
    [AICall("读取世界坐标", Name = "read_position", ReadOnly = true)]
    public Vector3 ReadPosition() => transform.position;

    [AICall("调整高度", Name = "set_height")]
    public Vector3 SetHeight([AIParam("高度", Min = 0, Max = 10)] float height)
    {
        Vector3 p = transform.position;
        p.y = height;
        return transform.position = p;
    }
}
```

项目可以在自己的 Editor 程序集中订阅 `GameAI.Calls.Editor.AICallCenterEditor.DrawProjectOptions`，为调试窗口和 AICallCenter Inspector 增加项目专用配置。回调按 Unity IMGUI 的绘制周期执行，耗时操作应由按钮触发并异步完成。

### 双实例示例

在 Package Manager 中展开 AICall 的 Samples，导入 Two Markers，打开 TwoMarkers 场景并运行。示例依赖 Unity 的 Physics 和 Audio 内置模块。方块与球分别按照两组坐标移动，Console 输出协程完成结果、Task 返回的两个位置以及间距 2。调试窗口可继续发送下列请求。

```json
{"name":"left_move","arguments":{"route":{"Points":[{"x":0,"y":3,"z":0}],"Mode":"Forward","Seconds":0.5}}}
```

```json
{"name":"right_distance","arguments":{"other":"left"}}
```

## 注册与调用

- 自动扫描已加载场景的 MonoBehaviour。禁用组件的工具不可用。运行时创建的组件可显式注册，或调用 ScanScene。普通 C# 对象由所有者注册和注销。
- 对象必须在主线程通过 `center.Register(target)` 或 `center.Register(target, "left")` 注册。指定 ID 后工具名增加 `left_` 前缀。多个同类实例请在自动扫描前绑定不同 ID。调用 `center.Unregister(target)` 释放实例。工具名和 ID 只允许字母、数字、下划线和短横线，完整工具名最多 64 字符。重名会拒绝注册。同一作用域下的同一个静态方法可由多个实例共同注册，任一注册来源可用即可调用，最后一个来源注销后移除。
- 在主线程调用 `GetTools()` 取得所有可用的 JSON Schema，`GetTools(false)` 仅返回只读工具。`await center.InvokeAsync(json)` 可跨线程提交本地请求，拥有写权限。不要在主线程同步等待。
- 接入不受信任的调用方时，在主线程记录查询时的 `ToolRevision`，通过 `InvokeToolAsync(name, arguments, allowWrites, revision, cancellation)` 传入 JSON 对象和权限。工具变化后重新查询。不要依据模型自行声明的权限放行。
- 支持 int、long、float、double、bool、string、枚举名、可空值类型、Vector2/3、一维数组、List 和具备公开无参构造器的简单数据对象。对象中公开可写字段和属性必填，大小写敏感。Unity 对象以已注册 ID 传递。上限为 8 层类型嵌套、每个数组 1024 项。非空默认值在注册时按同一规则校验，越界会跳过该工具。整数边界在注册时向内取整并与类型范围取交集，空区间会拒绝注册。整数输入按整数精度比较，AIParam 的 Min 和 Max 仍为 double，请使用能精确表示的边界。
- 支持直接返回、void、Task、Task<T>、IEnumerator。协程完成后返回 null。拒绝泛型方法、引用参数、指针和 async void。可抛出 AICallException 返回业务错误。
- 构建时通过 UnityLinker 保留工具签名与状态成员涉及的项目数据类型，生成文件位于 Library/AICall/link.xml。优先声明具体返回类型，动态结果使用 JObject。对于通过 object 隐藏的运行时类型、外部预编译程序集中的 DTO 和只通过反射构造的泛型，请在消费项目中补齐 link.xml 或显式引用，并对实际目标平台做 AOT 验证。

## AIEntity 游戏实体

将 `AIEntity` 挂在 GameObject 上，设置 Entity Id、Entity Type、Display Name、Description。ID 和类型区分大小写，允许 1 至 64 位英文字母、数字、下划线或短横线。类型默认为 `gameobject`，名称留空时使用 GameObject 名。ID 留空时每次启用自动分配新 ID。复制预制体时可留空或在创建后立即初始化。

```csharp
var entity = Instantiate(enemyPrefab).GetComponent<AIEntity>();
entity.Initialize("enemy_001", "enemy", "精英敌人");
```

- 启用后在首次实体查询或下一次 AICallCenter.Update 绑定身份，便于在 Instantiate 后立即 Initialize。禁用或销毁时注销。显式 ID 复用时每次重新绑定均产生新版本，对象池取出新单位后立即调用 Initialize。运行时修改身份请使用 Initialize。重复 ID 会报错并拒绝后注册的对象。
- 默认收集自身与子节点上标记的工具和状态。关闭 Include Children 只收集自身。运行时通过 `entity.IncludeChildren` 切换会同步更新受影响子组件的全局注册并重新绑定实体。最近的 AIEntity 决定归属，禁用的实体仍是边界。嵌套实体独立注册。无归属组件继续走全局注册，已有的 Register(target, objectId) 前缀规则仍适用。不要再给实体内部的组件单独分配 objectId。
- 在同一实体中，不同组件的工具名不能互相重复，状态名也不能互相重复。首次访问时检测冲突并返回 ENTITY_INVALID。不同实体可共用方法名和状态名。禁用的组件暂时隐藏。运行时增删组件或调整深层层级后调用 `entity.Refresh()` 或 `center.ScanScene()` 重新收集。Refresh 会更换版本并清除该实体的状态缓存。
- 类型级反射信息和参数定义由各实例共享。全局工具、全局状态和全局上下文不展开每个实体。实体按需绑定，使用各自的调用目标和状态缓存。实体 ID 用于指定请求目标。方法的 Unity 对象参数仍由全局显式注册的 objectId 解析。
- 在 Inspector 或调试窗口打开「游戏实体」，可按类型查询、翻页、复制 ID 和填入查询。选择实体后点击「填入方法查询」或「填入状态查询」，再点击「执行 JSON」。

下面假设已把示例 PositionTools 和下节的状态声明放在 ID 为 `player_001`、类型为 `player` 的实体上。最后一条示例用于 HTTP 或 WebSocket，需替换上一步返回的版本。在本地调试窗口执行时去掉 toolVersion。

```json
{"action":"list_entities","type":"player","offset":0,"limit":25}
{"action":"list_states","entityId":"player_001"}
{"action":"get_state","entityId":"player_001","names":["position"]}
{"action":"get_context","entityId":"player_001"}
{"action":"list_tools","entityId":"player_001"}
{"action":"call","entityId":"player_001","toolVersion":"替换为上一步响应顶层的版本","name":"set_height","arguments":{"height":2}}
```

`list_entities` 可省略 type，offset 默认为 0，limit 默认为 50，范围 1 到 100。result 包含 entities、offset、hasMore，每项有 id、type、name、description。单页最大 64 KiB，遇到 ENTITY_PAGE_TOO_LARGE 时减小 limit。每次查询读取当前世界，跨页期间实体可发生变化。

GameObject 列表项和状态快照带有 `entityVersion`。跨帧决策时，请在后续实体请求中连同 `entityId` 原样传回该版本。重绑定后旧版本返回 STALE_REQUEST。省略版本会按当前 ID 解析。找不到目标时返回 ENTITY_NOT_FOUND，不会转向同名全局方法。只读连接只列出只读方法，调用写方法返回 FORBIDDEN。已开始的异步操作不会回滚。

主线程可调用 `ListEntities(type, offset, limit)`、`GetEntityTools(entityId, allowWrites)`、`GetEntityState(entityId, names, group)` 和 `InvokeEntityToolAsync(entityId, name, arguments, allowWrites, entityVersion)`。写权限由宿主授予。跨线程调用仍可提交完整 JSON。

### ECS 数据提供器

实现 `IAIEntityProvider`，用 `center.RegisterProvider(provider)` 注册，并在销毁数据源前用同一实例 `center.UnregisterProvider(provider)` 注销。Prefix 必须唯一且稳定。ListEntities 按类型延迟枚举 AIEntityInfo，ResolveEntity 按本地 ID 返回带特性的业务对象，失效返回 null。前缀、本地 ID 和类型沿用上述字符与长度限制。对外完整 ID 为 `Prefix:本地ID`，由提供器保证跨战局和编号复用时不会指向其他对象。提供器每次请求按需解析，不跨请求缓存状态。使用同步快照，避免直接暴露 ECS 句柄。

支持快速跳过记录的数据源可实现 `IAIEntityPageProvider`。在 `ListEntityPage(type, ref offset, limit)` 中先按类型过滤，只从 offset 扣除本提供器实际跳过的匹配项，最多返回 limit 条。中心会为 hasMore 多请求一条，提供器收到的 limit 最大为 101。原有提供器仍使用 ListEntities 枚举。

## AIState 只读状态

在已注册对象上标记实例字段、可读的非索引属性或同步无参方法。状态与工具共享注册、注销、场景扫描和可用性检查。只标记状态的对象也能注册。示例可放入上面的 PositionTools 类中。

```csharp
[AIState("当前世界坐标", Name = "position", Group = "player", AutoInclude = true)]
private Vector3 Position => transform.position;

[AIState("当前高度", Name = "height", Group = "player", CacheMilliseconds = 100)]
private float ReadHeight() => transform.position.y;
```

- 默认名为成员名。状态名和分组区分大小写，由字母、数字、下划线、短横线组成，可用点分段。注册 ID 为 `left` 时状态名为 `left.position`，完整名称最多 128 字符。重名拒绝本次注册。
- getter 必须轻量、无副作用。状态与工具权限独立，所有已鉴权客户端均可读取全部可用状态。只返回允许公开的值、向量或数据快照，避免在对象图内放入运行时对象或敏感数据。直接返回 Unity 对象、Friflo Entity、EntityStore、委托、异步任务和协程不受支持。
- `CacheMilliseconds` 默认 0。正值按注册实例缓存序列化快照，缓存命中时返回副本，并沿用首次序列化时记录的 UTF-8 字节数扣减查询预算。注销后清除缓存。缓存有效期内数据可以早于采集帧。
- 在主线程调用 `center.ListStates()` 只获取定义，`center.GetState(new[] { "position" })` 按名读取，`center.GetState(group: "player")` 按组读取，`center.GetState()` 读取全部。调用 `center.GetContext()` 仅收集标记 `AutoInclude = true` 的值。模型客户端自行决定何时将上下文交给模型。
- 运行中展开调试窗口的「游戏状态 · 只读」，可按名称、分组或描述搜索。手动读取当前列表，或勾选实时刷新约每 0.5 秒读取一次。可查看耗时、缓存命中数并复制快照 JSON。

跨线程调用使用 `InvokeAsync`。HTTP 使用 `POST /ai/call`，WebSocket 发送相同 JSON。每行是一条独立请求。

```json
{"action":"list_states"}
{"action":"get_context"}
{"action":"get_state","names":["position","height"]}
{"action":"get_state","group":"player"}
```

`list_states` 返回定义数组，包含 name、description、group、type、autoInclude、cacheMilliseconds。type 为声明的 C# 类型名。`get_state` 的 names 和 group 互斥，均省略时读取全部。names 接受 1 至 128 个不重复的名称。读取结果包含以下字段。

| 字段 | 含义 |
|---|---|
| states | 以完整状态名为键的 JSON 对象 |
| frame、capturedAtMs | Unity 渲染帧和采集时的 UTC Unix 毫秒时间 |
| revision | 工具和状态共享的注册表版本，可用性变化在查询列表、快照或事件时刷新。状态值变化不更新版本 |
| elapsedMs、cacheHits | 本批状态读取耗时和命中缓存的状态数 |

参数错误返回 `INVALID_ARGUMENT`，状态或分组不可用返回 `STATE_NOT_FOUND`，取值或序列化失败返回 `STATE_READ_FAILED`。定义数组和 states 对象各自限制为 64 KiB UTF-8 紧凑 JSON，超限返回 `STATE_TOO_LARGE`。批量读取失败时整批返回错误。

## AIEvent 游戏事件

在实例事件上标记 `[AIEvent]`。组件由场景扫描或 AIEntity 收集，普通 C# 对象随 `Register` 和 `Unregister` 订阅与解绑。只支持 `Action` 和 `Action<JObject>`，可为私有事件。请在 Unity 主线程触发。无参事件的 data 为 `{}`。客户端不能通过事件查询接口发布事件。

```csharp
[AIEvent("生命值发生变化", Name = "health.changed")]
private event System.Action<Newtonsoft.Json.Linq.JObject> HealthChanged;

private void NotifyHealth(int before, int current)
{
    HealthChanged?.Invoke(new Newtonsoft.Json.Linq.JObject { ["before"] = before, ["hp"] = current });
}
```

- 名称默认取事件名，最长 128 个字符，允许字母、数字、下划线、短横线和分段用的点。全局显式注册 ID 添加 `id.` 前缀。同一作用域内名称唯一，`call` 保留给系统调用记录，手工 Publish 也不能使用此名称。已开始的工具调用按返回给调用方的结果记录状态，超时为 TIMEOUT，主动取消为 CANCELLED。无效或冲突的声明记录错误并跳过。
- AIEntity 绑定身份时订阅事件，首次状态查询前即可接收。禁用组件时忽略事件。实体禁用或刷新时解绑，重新绑定后使用新的 entityVersion。两个实体可以使用相同事件名。提供器按需创建的临时对象不自动订阅，业务可通过 `center.Publish(name, data, fullEntityId)` 主动发布。手工发布不添加事件定义。
- 发布时保存数据副本。单条记录最多 8 KiB UTF-8 紧凑 JSON，手工发布超限抛出 EVENT_TOO_LARGE，自动订阅失败时在 Unity 记录错误。仅发布允许只读客户端查看的数据，避免令牌、隐私信息及逐帧高频数据。
- 主线程使用 `center.ListEvents()` 查询定义、`center.GetEvents(after: 0, limit: 10)` 查询历史。Inspector 的最近事件可按名称或实体 ID 搜索。HTTP 的 POST /ai/call、WebSocket 和本地 InvokeAsync 使用相同请求。MCP 对应只读工具 `list_game_events` 和 `get_game_events`。

```json
{"action":"list_events"}
{"action":"list_events","entityId":"player_001"}
{"action":"events","names":["health.changed"],"entityId":"player_001","limit":10}
{"action":"events","names":["health.changed"],"entityId":"player_001","after":12,"sessionId":"请替换为上次返回的值"}
```

`list_events` 列出当前作用域已声明的名称和说明。无参数的 `events` 按时间从早到晚返回所有作用域最近 64 条历史，保留 revision 和 events 字段。每条包含 sequence、event、frame（Unity 帧）、capturedAtMs（UTC Unix 毫秒）和 data，实体事件还携带 entityId 和可用的 entityVersion。历史按记录时的身份匹配，实体已销毁也能查。names 为 1 到 64 个不重复的名称，after 为非负整数且不含该序号，limit 为 1 到 64，默认 64。

同一组筛选条件下，续读时传回 sessionId 和 `after = nextSequence`，即使结果为空也要更新游标。hasMore 为真时继续翻页。lost 表示全局历史已覆盖游标之后的部分记录，reset 表示会话切换或游标超前，结果从现有历史重新开始。任一为真时应重新获取状态。切换筛选条件时建议从 0 开始。WebSocket 建立首个查询游标后只推送新事件，每条推送附带 sessionId，检测到缺口时先推送 `events_gap`。事件只保留在内存中，不保证可靠投递。

### 条件筛选与运行时订阅

在主线程通过 `SubscribeEvent` 或 `SubscribeGlobalEvent` 订阅之后发布的事件。以下示例把订阅存为字段，在初始化时创建，在 Update 中取走最新一次命中，退出时注销。

```csharp
private AIEventSubscription _lowHealth;

private void Start()
{
    var condition = new AIEventCondition("percent", "lt", 20, "previousPercent");
    _lowHealth = AICallCenter.Instance.SubscribeGlobalEvent("battle_player_hp", condition, cooldownSeconds: 3);
}

private void Update()
{
    if (_lowHealth.TryTake(out var item))
        UnityEngine.Debug.Log(item["data"]["percent"]);
}

private void OnDestroy() => _lowHealth?.Dispose();
```

- 省略 condition 时按事件名匹配。可再传 entityId 和 entityVersion 精确匹配来源。`SubscribeEvent` 未指定实体时同名事件共用一份冷却和待取记录。只关心全局来源时用 `SubscribeGlobalEvent(name, condition, cooldownSeconds)`，实体事件不会占用其冷却。创建订阅无需等待事件源注册，历史不会回放。
- 每份订阅只保留最新一次命中，`TryTake` 取走数据副本并清空。冷却从命中时开始，按真实时间计算，默认 0 秒。冷却中丢弃新命中。调用 `Dispose` 或销毁中心会清除未取记录。需要逐条处理时用历史游标。
- `GetEvents` 和 HTTP、MCP 的事件查询也支持可选的 condition。field 直接读取 data 下同名数值，比较符 op 支持 lt、lte、gt、gte、eq。指定 previousField 时，只有旧值不满足条件、新值满足条件才命中。缺失字段和非数值字段不匹配。查询只筛选历史，没有冷却、持久订阅或模型调用副作用。

```json
{"action":"events","names":["battle_player_hp"],"condition":{"field":"percent","op":"lt","value":20,"previousField":"previousPercent"}}
```

## 外部通信

外部服务默认关闭，仅编辑器和桌面 Development Build 可启动。打开「Window > AICall > 调试窗口」可在 Play 前设置自动启动，也可以在运行中的 Inspector 展开「本机 HTTP」。编辑器按用户和项目保存自动启动与发现偏好。自动启动默认关闭，勾选后每轮 Play 使用新的随机令牌并以只读方式运行。手动启动可重新生成、复制或自行输入令牌。写入需本次手动授权。运行中点击「测试连接」会向回环地址发起带鉴权的工具查询，超时 5 秒。

- 自动生成使用 32 字节密码学随机数，编码为 64 位十六进制字符串。启用本机发现时，启动成功后在当前用户主目录创建 `.aicall-17861.json`，存放固定回环地址、令牌和写入标志。同一系统用户下的程序可获得本次权限，请仅在可信环境中开启。关闭发现后可手动复制令牌，注意剪贴板历史。
- Windows 在创建文件时限定当前用户 SID 访问并在句柄关闭时自动删除。macOS 和 Linux 使用 0600 权限独占创建。停止服务、正常退出和编辑器重载前清理。异常退出后若有残留，须先确认没有正在运行的服务再处理该文件。无法安全创建时不会放宽权限，编辑器仍可手动复制令牌。
- 主线程可调用 `center.StartTemporaryServer()`，参数 `allowWrites` 默认为 false。桌面开发构建使用自动发现，创建连接文件失败时停止临时服务。也可调用 `center.StartServer(token, allowWrites)` 和 `center.StopServer()`。自带令牌的服务不发布发现文件。
- Unity 进程设置 `AICALL_TOKEN` 后优先沿用环境变量启动，此时 `AICALL_ALLOW_WRITES=1` 才允许写入。手动和环境变量令牌使用 24 到 256 位随机字母、数字或 `._~-`。令牌不要提交到项目或传给模型。

仅监听 `http://127.0.0.1:17861/ai/`。请求必须携带 `Authorization: Bearer <令牌>`，不带 Origin。GET entities 返回实体首页，GET tools 查询全局工具，GET states 查询状态定义，GET context 读取精简上下文，POST call 提交 JSON，GET events 获取注册版本和最近 64 条事件。POST 请求需有 Content-Length，最多 64 KiB。每秒最多 32 个 HTTP 请求，最多 16 个同时处理，调用队列上限 64，每帧最多取 8 个。取消或超时的排队项立即释放位置。10 秒超时不会撤销已产生的副作用。遇到超时先查询状态，避免重复写入。

### 外部调用的工具版本

- 调用写工具前，先执行 `GET /ai/tools` 或 `{"action":"list_tools"}`。实体工具请在 list_tools 中带上目标 entityId 和可用的 entityVersion。响应的顶层 `toolVersion` 是不透明字符串，result 仍是工具数组。
- HTTP、WebSocket 和 `bridge.py --call` 写调用必须原样带回 toolVersion。只读调用可省略，传入时也会校验。缺少必需版本或版本过期会返回 STALE_REQUEST，请刷新列表与状态并重新判断操作。权限由服务端决定，版本不授予写权限。游戏内直接调用不要求这个字段。
- call 的顶层仅接受 id、action、name、arguments、entityId、entityVersion、toolVersion。拼错字段会返回 INVALID_ARGUMENT。工具参数放入 arguments 对象，省略等同于空对象。
- events 响应顶层也带 toolVersion。每次 HTTP 服务启动或注册版本变化都会更新它，适配器据此发送工具变化通知。MCP 自动带回工具列表对应的版本。全局工具刷新后请重新执行 list_entity_tools，再用相同的实体 ID 和版本调用。

可选适配器位于包目录的 `Tools~`。使用独立的 Python 3.11+ 环境执行 `python -m pip install -r requirements.txt`。Python 客户端优先使用进程环境变量 `AICALL_TOKEN`，未配置时自动发现本机临时服务，固定使用回环地址，不跟随 HTTP 重定向。`python bridge.py --check` 检查鉴权和工具列表，`python bridge.py --call -` 从标准输入读取单条请求并输出 JSON。MCP 每次请求重新读取连接信息，WebSocket 适配器在启动时绑定令牌，令牌更换后需重启适配器。MCP 客户端使用 stdio 启动 `python bridge.py`。内置只读工具 `list_game_states`、`get_game_state`、`get_game_context` 分别对应 `list_states`、`get_state`、`get_context`，按名称或组查询直接传入 names 或 group。通过 `list_game_entities` 发现实体，用 `list_entity_tools` 获取方法和参数定义，再通过 `call_entity_tool` 传入 entityId、name、arguments 及可选的 entityVersion。三个状态工具也接受 entityId 和 entityVersion。业务工具若与内置名冲突，适配器在业务工具名前增加下划线直至唯一。执行 `python bridge.py --ws` 提供本机 WebSocket 服务，地址为 `ws://127.0.0.1:17862`，握手需要同样的授权头，不带 Origin。按 id 关联响应，按会话和 sequence 对事件去重。
