#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
using System;
using GameAI.Calls;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
#endif
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace GameAI.Example
{
    internal static class LocalCodex
    {
        private const string Isolation = "--disable plugins --disable apps --disable hooks -c notify=[] ";
        private const string Options = "exec --ephemeral --skip-git-repo-check " + Isolation +
            "--sandbox read-only --disable shell_tool --disable unified_exec --disable skill_mcp_dependency_install " +
            "--disable multi_agent --disable image_generation -c project_doc_max_bytes=0 " +
            "-c web_search=disabled -c approval_policy=never --color never --output-schema step.json ";

        private const string Schema = @"{
            ""type"":""object"",
            ""properties"":{
                ""action"":{""type"":""string"",""enum"":[""call"",""reply""]},
                ""name"":{""type"":""string""},
                ""arguments"":{""type"":""string""},
                ""reply"":{""type"":""string""}
            },
            ""required"":[""action"",""name"",""arguments"",""reply""],
            ""additionalProperties"":false
        }";

        private static readonly UTF8Encoding Utf8 = new(false);

        private static string FindExecutable()
        {
            string path = Environment.GetEnvironmentVariable("AICALL_CODEX_PATH");
            if (!string.IsNullOrWhiteSpace(path))
            {
                if (Path.IsPathRooted(path) && File.Exists(path)) return path;
                throw new AICallException("CODEX_PATH", "AICALL_CODEX_PATH 未指向有效的 Codex 可执行文件");
            }

            bool windows = Path.DirectorySeparatorChar == '\\';
            string binary = windows ? "codex.exe" : "codex";
            string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            string search = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string entry in (search + Path.PathSeparator + npm).Split(Path.PathSeparator))
            {
                string dir = entry.Trim().Trim('"');
                if (dir.Length == 0 || !Path.IsPathRooted(dir)) continue;
                string candidate = Path.Combine(dir, binary);
                if (File.Exists(candidate)) return candidate;
                if (!windows) continue;
                // npm 的 codex.cmd 会多启动一层 shell，直接定位原生程序以便取消正在执行的请求。
                string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") == "ARM64" ? "arm64" : "x64";
                string target = arch == "arm64" ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
                string modules = Path.Combine(dir, "node_modules", "@openai", "codex", "node_modules", "@openai");
                candidate = Path.Combine(modules, "codex-win32-" + arch, "vendor", target, "bin", binary);
                if (File.Exists(candidate)) return candidate;
            }
            throw new AICallException("CODEX_MISSING", "找不到本机 Codex，请安装 CLI 或设置 AICALL_CODEX_PATH 后重启 Unity");
        }

        private static string PersonalHome()
        {
            string home = Environment.GetEnvironmentVariable("CODEX_HOME");
            string host = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameBuddy", "data", "codex");
            if (string.IsNullOrWhiteSpace(home) || string.Equals(home, host, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            return Path.GetFullPath(home);
        }

#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateFile(string path, uint access, FileShare share, IntPtr security,
            uint creation, uint flags, IntPtr template);
#endif

        private static IDisposable PinConfig(string home, bool directory)
        {
            string path = directory ? home : Path.Combine(home, "config.toml");
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
            // 文件仅共享读取，覆盖写入或原子替换都必须等到 exec 退出。
            const uint read = 0x80000000, openExisting = 3, backupSemantics = 0x02000000;
            IntPtr handle = CreateFile(path, read, directory ? FileShare.ReadWrite : FileShare.Read,
                IntPtr.Zero, openExisting, directory ? backupSemantics : 0, IntPtr.Zero);
            if (handle == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2 || error == 3) return null;
                throw new AICallException("CODEX_CONFIG", "无法锁定个人 Codex 配置，请在配置保存结束后重试");
            }
            var file = new SafeFileHandle(handle, true);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new AICallException("CODEX_CONFIG", "隔离模式需要使用非链接的个人 Codex 配置和目录");
                return file;
            }
            catch { file.Dispose(); throw; }
#else
            if (directory || !File.Exists(path)) return null;
            throw new AICallException("CODEX_CONFIG", "当前平台无法保证个人 Codex 配置在 MCP 检查期间不被替换，已停止调用");
#endif
        }

        internal static Task<JObject> NextAsync(string prompt, CodexMcpPolicy policy, CancellationToken token) =>
            Task.Run(async () =>
            {
                string executable = FindExecutable();
                string dir = Path.Combine(Path.GetTempPath(), "UnityAICall-" + Guid.NewGuid().ToString("N"));
                string schema = Path.Combine(dir, "step.json");
                Directory.CreateDirectory(dir);
                try
                {
                    string home = PersonalHome();
                    bool restricted = policy.Mode != CodexMcpMode.Full;
                    using var directory = restricted ? PinConfig(home, true) : null;
                    using var config = restricted ? PinConfig(home, false) : null;
                    string overrides = "";
                    if (restricted)
                    {
                        var servers = await ReadServersAsync(executable, dir, home, token).ConfigureAwait(false);
                        overrides = DisableServers(servers, policy);
                        if (directory == null || config == null) overrides += "--ignore-user-config ";
                    }
                    string arguments = Options + overrides + "-";
                    File.WriteAllText(schema, Schema, Utf8);
                    string output = await RunAsync(executable, dir, home, arguments, prompt, token).ConfigureAwait(false);
                    return AICallProtocol.ParseObject(output);
                }
                finally
                {
                    try { File.Delete(schema); Directory.Delete(dir); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }, token);

#if UNITY_EDITOR
        internal static Task<string[]> ListServersAsync(CancellationToken token) => Task.Run(async () =>
        {
            var servers = await ReadServersAsync(FindExecutable(), Path.GetTempPath(), PersonalHome(), token).ConfigureAwait(false);
            return servers.FindAll(server => server.enabled).ConvertAll(server => server.name).ToArray();
        }, token);
#endif

        private static async Task<List<(string name, bool enabled)>> ReadServersAsync(string executable, string dir, string home,
            CancellationToken token)
        {
            string json = await RunAsync(executable, dir, home, "mcp list --json " + Isolation, null, token).ConfigureAwait(false);
            var servers = new List<(string, bool)>();
            foreach (var server in JArray.Parse(json))
            {
                var name = (string)server["name"];
                if (string.IsNullOrEmpty(name) || !Regex.IsMatch(name, @"\A[A-Za-z0-9_-]+\z"))
                    throw new AICallException("CODEX_CONFIG", "无法安全禁用个人 MCP 服务，请检查服务名称");
                servers.Add((name, server["enabled"]?.Type == JTokenType.Boolean && (bool)server["enabled"]));
            }
            return servers;
        }

        // CLI 会合并用户配置，覆盖空表无法关闭其中已声明的 MCP 服务。
        private static string DisableServers(List<(string name, bool enabled)> servers, CodexMcpPolicy policy)
        {
            var options = new StringBuilder();
            foreach (var server in servers)
                if (!server.enabled || !policy.Allows(server.name))
                    options.Append("-c mcp_servers.").Append(server.name).Append(".enabled=false ");
            return options.ToString();
        }

        private static async Task<string> RunAsync(string executable, string dir, string home, string arguments, string prompt,
            CancellationToken token)
        {
            var start = new ProcessStartInfo
            {
                FileName = executable, Arguments = arguments, WorkingDirectory = dir,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            start.EnvironmentVariables.Remove("AICALL_TOKEN");
            start.EnvironmentVariables["CODEX_HOME"] = home;
            using var process = new Process { StartInfo = start };
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(prompt == null ? 20 : 90));
            token.ThrowIfCancellationRequested();
            try
            {
                if (!process.Start()) throw new AICallException("CODEX_START", "无法启动本机 Codex");
                using var stop = deadline.Token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                });
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (prompt != null)
                {
                    byte[] input = Utf8.GetBytes(prompt);
                    await process.StandardInput.BaseStream.WriteAsync(input, 0, input.Length, deadline.Token)
                        .ConfigureAwait(false);
                }
                process.StandardInput.Close();
                await Task.WhenAll(output, errors).ConfigureAwait(false);
                process.WaitForExit();
                deadline.Token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                {
                    if (prompt == null) throw new AICallException("CODEX_CONFIG", "无法读取 Codex 的 MCP 服务列表，请检查 CLI 版本及个人配置");
                    throw new AICallException("CODEX_ERROR", $"Codex 退出码 {process.ExitCode}，请检查模型配置、服务鉴权、网络和额度");
                }
                return output.Result.Trim();
            }
            catch (Exception) when (deadline.IsCancellationRequested)
            {
                token.ThrowIfCancellationRequested();
                throw new AICallException("CODEX_TIMEOUT", "等待 Codex 超时，本轮已停止");
            }
            catch (Win32Exception)
            {
                throw new AICallException("CODEX_START", "无法启动 Codex，请确认 AICALL_CODEX_PATH 指向原生可执行文件");
            }
        }
    }
}
#endif
