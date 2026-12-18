"""将本机 Unity AICall 服务接入 MCP stdio 或 WebSocket。"""

import argparse
import asyncio
from contextlib import suppress
import hmac
import json
import os
import re
import stat
import sys
from http import HTTPStatus
from pathlib import Path
from uuid import uuid4

import httpx


BASE_URL = "http://127.0.0.1:17861/ai/"


def open_discovery(path, flags):
    if os.name != "nt":
        return os.open(path, flags | os.O_NOFOLLOW | os.O_NONBLOCK)

    import ctypes
    from ctypes import wintypes
    import msvcrt

    # Unity 持有写入及关闭时删除权限，读取时必须允许共享删除。
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    create = kernel.CreateFileW
    create.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                       wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE)
    create.restype = wintypes.HANDLE
    handle = create(path, 0x80000000, 7, None, 3, 0x00200000, None)
    if handle == wintypes.HANDLE(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        return msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
    except OSError:
        kernel.CloseHandle(wintypes.HANDLE(handle))
        raise


def connection_token():
    token = os.environ.get("AICALL_TOKEN")
    if not token:
        path = Path.home() / ".aicall-17861.json"
        with open(path, "rb", opener=open_discovery) as stream:
            info = os.fstat(stream.fileno())
            if not stat.S_ISREG(info.st_mode) or info.st_size > 2048:
                raise ValueError("无效的本机连接文件")
            if os.name != "nt" and (info.st_uid != os.getuid() or info.st_mode & 0o077):
                raise ValueError("连接文件权限不安全")
            data = json.loads(stream.read(2049))
        if not isinstance(data, dict) or data.get("url") != BASE_URL:
            raise ValueError("无效的本机服务地址")
        token = data.get("token")
    if not isinstance(token, str) or not re.fullmatch(r"[A-Za-z0-9._~-]{24,256}", token):
        raise ValueError("无效的本机令牌")
    return token


def failure(message, request_id=None):
    return {"id": request_id, "success": False,
            "error": {"code": "UNITY_UNAVAILABLE", "message": message}}


async def request(client, body):
    headers = {"Content-Type": "application/json"}
    if "Authorization" not in client.headers:
        try:
            headers["Authorization"] = "Bearer " + connection_token()
        except (OSError, ValueError, RuntimeError):
            return failure("未找到可用的本机连接，请开启 HTTP 和本机发现，或配置 AICALL_TOKEN",
                           body.get("id") if isinstance(body, dict) else None)
    try:
        if isinstance(body, dict):
            response = await client.post("call", json=body, headers=headers)
        else:
            response = await client.post("call", content=body, headers=headers)
        response.raise_for_status()
        return response.json()
    except httpx.HTTPStatusError as exc:
        return failure(f"Unity 返回 HTTP {exc.response.status_code}", body.get("id") if isinstance(body, dict) else None)
    except (httpx.HTTPError, ValueError):
        return failure("无法连接 Unity 或等待响应超时，请检查运行状态", body.get("id") if isinstance(body, dict) else None)


async def watch(client, on_change, on_event=None):
    previous = None
    cursor = {"action": "events"}
    while True:
        reply = await request(client, cursor)
        if reply.get("success"):
            data = reply["result"]
            revision = reply.get("toolVersion", data["revision"])
            if revision != previous or data.get("reset"):
                await on_change()
                previous = revision
            events = data["events"]
            if on_event and "after" in cursor:
                if data.get("lost") or data.get("reset"):
                    await on_event({"event": "events_gap", "sessionId": data["sessionId"],
                                    "lost": data["lost"], "reset": data["reset"]})
                for event in events:
                    if data.get("reset") or event["sequence"] > cursor["after"]:
                        if "sessionId" in data:
                            event = {**event, "sessionId": data["sessionId"]}
                        await on_event(event)
            if "nextSequence" in data:
                cursor.update(after=data["nextSequence"], sessionId=data["sessionId"])
            else:
                cursor["after"] = events[-1]["sequence"] if events else 0
        else:
            previous = None
        await asyncio.sleep(0.5)


async def run_mcp(client):
    from mcp import types
    from mcp.server import Server
    from mcp.server.lowlevel import NotificationOptions
    from mcp.server.stdio import stdio_server

    server = Server("Unity-AICall")
    watcher = None
    tool_aliases = {}
    tool_version = None
    entity_versions = {}
    target = {
        "entityId": {"type": "string", "minLength": 1, "description": "list_game_entities 返回的完整 id"},
        "entityVersion": {"type": "string", "minLength": 1, "description": "目标带有版本时请原样传回"},
    }
    builtins = {
        "list_game_entities": ("list_entities", "分页发现当前游戏实体，可按 type 筛选", {
            "type": {"type": "string", "minLength": 1},
            "offset": {"type": "integer", "minimum": 0, "default": 0},
            "limit": {"type": "integer", "minimum": 1, "maximum": 100, "default": 50},
        }),
        "list_entity_tools": ("list_tools", "查询指定实体的可用方法及参数定义", target),
        "call_entity_tool": ("call", "按 list_entity_tools 返回的定义调用指定实体的方法", {
            **target, "name": {"type": "string", "minLength": 1}, "arguments": {"type": "object"},
        }),
        "list_game_events": ("list_events", "列出全局或指定实体当前声明的事件", target),
        "get_game_events": ("events", "按序号读取历史事件，续读时传回 sessionId 和 after=nextSequence。lost 或 reset 时重新查询状态", {
            **target,
            "after": {"type": "integer", "minimum": 0, "default": 0},
            "limit": {"type": "integer", "minimum": 1, "maximum": 64, "default": 64},
            "sessionId": {"type": "string", "minLength": 1},
            "condition": {"type": "object", "description": "比较 data 中的数值，可指定旧值字段以仅匹配跨越阈值的事件",
                          "properties": {"field": {"type": "string", "minLength": 1},
                                         "op": {"type": "string", "enum": ["gt", "gte", "lt", "lte", "eq"]},
                                         "value": {"type": "number"},
                                         "previousField": {"type": "string", "minLength": 1}},
                          "required": ["field", "op", "value"], "additionalProperties": False},
            "names": {"type": "array", "items": {"type": "string"}, "minItems": 1,
                      "maxItems": 64, "uniqueItems": True},
        }),
        "list_game_states": ("list_states", "列出全局或目标实体的状态定义", target),
        "get_game_state": ("get_state", "按 names 或 group 读取状态，两者互斥，省略则读取全部", {
            **target,
            "names": {"type": "array", "items": {"type": "string"}, "minItems": 1,
                      "maxItems": 128, "uniqueItems": True},
            "group": {"type": "string", "minLength": 1},
        }),
        "get_game_context": ("get_context", "读取全局或目标实体的关键状态", target),
    }
    required = {"list_entity_tools": ["entityId"], "call_entity_tool": ["entityId", "name"]}

    @server.list_tools()
    async def list_tools():
        nonlocal watcher, tool_version
        if watcher is None or watcher.done():
            session = server.request_context.session
            watcher = asyncio.create_task(watch(client, session.send_tool_list_changed))
        reply = await request(client, {"action": "list_tools"})
        if not reply["success"]:
            raise RuntimeError(reply["error"]["message"])
        tool_version = reply.get("toolVersion")
        entity_versions.clear()
        tools = [types.Tool(name=item["name"], description=item["description"],
                            inputSchema=item["parameters"],
                            annotations=types.ToolAnnotations(readOnlyHint=item["readOnly"],
                                                              openWorldHint=False))
                 for item in reply["result"]]
        names = {tool.name for tool in tools}
        tool_aliases.clear()
        for tool in tools:
            if tool.name in builtins:
                alias = "_" + tool.name
                while alias in names:
                    alias = "_" + alias
                tool_aliases[alias] = tool.name
                tool.name = alias
        for name, (action, description, properties) in builtins.items():
            tools.append(types.Tool(name=name, description=description,
                                    inputSchema={"type": "object", "properties": properties,
                                                 "required": required.get(name, []), "additionalProperties": False},
                                    annotations=types.ToolAnnotations(readOnlyHint=action != "call", openWorldHint=False)))
        return tools

    @server.call_tool(validate_input=False)
    async def call_tool(name, arguments):
        body = {"id": uuid4().hex}
        if name in builtins:
            action, _, properties = builtins[name]
            if arguments.keys() - properties.keys() or any(key not in arguments for key in required.get(name, [])):
                raise ValueError("参数缺失或包含未知字段，请重新查询工具定义")
            body["action"] = action
            body.update(arguments)
        else:
            body.update(action="call", name=tool_aliases.get(name, name), arguments=arguments)
        entity_id, entity_version = body.get("entityId"), body.get("entityVersion")
        if any(value is not None and not isinstance(value, str) for value in (entity_id, entity_version)):
            raise ValueError("实体 ID 和版本需要字符串")
        entity = (entity_id, entity_version)
        if body["action"] == "call":
            version = tool_version if entity_id is None else entity_versions.get(entity)
            if version is not None:
                body["toolVersion"] = version
        reply = await request(client, body)
        if body["action"] == "list_tools" and reply["success"] and "toolVersion" in reply:
            if len(entity_versions) >= 128 and entity not in entity_versions:
                del entity_versions[next(iter(entity_versions))]
            entity_versions[entity] = reply["toolVersion"]
        return types.CallToolResult(isError=not reply["success"], content=[
            types.TextContent(type="text", text=json.dumps(reply, ensure_ascii=False))])

    try:
        async with stdio_server() as (reader, writer):
            options = server.create_initialization_options(NotificationOptions(tools_changed=True))
            await server.run(reader, writer, options)
    finally:
        if watcher:
            watcher.cancel()
            with suppress(asyncio.CancelledError):
                await watcher


async def run_ws(client, token):
    from websockets.asyncio.server import serve

    def authorize(connection, handshake):
        headers = handshake.headers.get_all("Authorization")
        if len(headers) != 1 or not hmac.compare_digest(
                headers[0].encode(), f"Bearer {token}".encode()):
            return connection.respond(HTTPStatus.FORBIDDEN, "Forbidden\n")

    async def handle(socket):
        async def send_event(event):
            await socket.send(json.dumps(event, ensure_ascii=False))

        async def tools_changed():
            await send_event({"event": "tools_changed"})

        watcher = asyncio.create_task(watch(client, tools_changed, send_event))
        try:
            async for message in socket:
                await send_event(await request(client, message))
        finally:
            watcher.cancel()
            with suppress(asyncio.CancelledError):
                await watcher

    async with serve(handle, "127.0.0.1", 17862, origins=[None], process_request=authorize,
                     max_size=65536, compression=None) as server:
        await server.serve_forever()


async def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--ws", action="store_true", help="启动 WebSocket，默认使用 MCP stdio")
    mode.add_argument("--check", action="store_true", help="测试本机鉴权和工具查询")
    mode.add_argument("--call", metavar="JSON", help="发送单条 JSON 请求，传 - 从标准输入读取")
    args = parser.parse_args()
    async with httpx.AsyncClient(base_url=BASE_URL, trust_env=False, follow_redirects=False, timeout=12) as client:
        if args.ws:
            try:
                token = connection_token()
            except (OSError, ValueError, RuntimeError):
                parser.error("请开启 HTTP 和本机发现，或配置 AICALL_TOKEN")
            client.headers["Authorization"] = f"Bearer {token}"
            await run_ws(client, token)
        elif args.check or args.call is not None:
            body = {"action": "list_tools"} if args.check else args.call
            if body == "-":
                body = sys.stdin.buffer.read(65537)
            reply = await request(client, body)
            if args.check and reply.get("success"):
                print(f"本机连接成功，鉴权通过，可用工具 {len(reply['result'])} 个")
            else:
                print(json.dumps(reply, ensure_ascii=False))
            if not reply.get("success"):
                raise SystemExit(1)
        else:
            await run_mcp(client)


if __name__ == "__main__":
    asyncio.run(main())
