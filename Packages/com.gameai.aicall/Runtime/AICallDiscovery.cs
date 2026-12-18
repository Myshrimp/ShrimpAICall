#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
using Microsoft.Win32.SafeHandles;
#endif

namespace GameAI.Calls
{
    internal sealed class AICallDiscovery : IDisposable
    {
        internal const string FileName = ".aicall-17861.json";

        internal AICallDiscovery(string token, bool allowWrites)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathRooted(home)) throw new IOException("找不到当前用户目录");
            var data = new JObject { ["url"] = AICallHttpServer.BaseUrl, ["token"] = token,
                ["allowWrites"] = allowWrites };
            Publish(Path.Combine(home, FileName), Encoding.UTF8.GetBytes(data.ToString(Formatting.None)));
        }

#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr Descriptor;
            public int InheritHandle;
        }

        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr buffer, int size, out int needed);
        [DllImport("advapi32.dll", EntryPoint = "ConvertSidToStringSidW", ExactSpelling = true)]
        private static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr value);
        [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision,
            out IntPtr descriptor, IntPtr size);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CreateFile(string path, uint access, uint share, ref SecurityAttributes security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        private static extern bool WriteFile(SafeFileHandle file, byte[] data, int length, out int written, IntPtr overlapped);

        private SafeFileHandle _file;

        private static string UserSid()
        {
            const uint tokenQuery = 8;
            const int tokenUser = 1;
            if (!OpenProcessToken(new IntPtr(-1), tokenQuery, out var token)) throw new UnauthorizedAccessException();
            IntPtr buffer = IntPtr.Zero;
            IntPtr sid = IntPtr.Zero;
            try
            {
                GetTokenInformation(token, tokenUser, IntPtr.Zero, 0, out int size);
                if (size <= 0) throw new UnauthorizedAccessException();
                buffer = Marshal.AllocHGlobal(size);
                if (!GetTokenInformation(token, tokenUser, buffer, size, out _) ||
                    !ConvertSidToStringSid(Marshal.ReadIntPtr(buffer), out sid)) throw new UnauthorizedAccessException();
                return Marshal.PtrToStringUni(sid);
            }
            finally
            {
                if (sid != IntPtr.Zero) LocalFree(sid);
                Marshal.FreeHGlobal(buffer);
                CloseHandle(token);
            }
        }

        private void Publish(string path, byte[] data)
        {
            // 创建时即限当前 SID 访问。句柄关闭时由系统删除，包括进程异常退出。
            string acl = $"D:P(A;;FA;;;{UserSid()})";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(acl, 1, out var descriptor, IntPtr.Zero))
                throw new UnauthorizedAccessException();
            try
            {
                var security = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
                const uint write = 0x40000000, shareRead = 1, createNew = 1, deleteOnClose = 0x04000000;
                _file = new SafeFileHandle(CreateFile(path, write, shareRead, ref security, createNew,
                    deleteOnClose | (uint)FileAttributes.Temporary | (uint)FileAttributes.Hidden, IntPtr.Zero), true);
                if (_file.IsInvalid || !WriteFile(_file, data, data.Length, out int written, IntPtr.Zero) || written != data.Length)
                    throw new IOException("无法创建当前用户的临时连接文件");
            }
            catch { _file?.Dispose(); throw; }
            finally { LocalFree(descriptor); }
        }

        public void Dispose() => _file?.Dispose();
#else
        [DllImport("libc")]
        private static extern int open(string path, int flags, int mode);
        [DllImport("libc")]
        private static extern IntPtr write(int fd, byte[] data, UIntPtr length);
        [DllImport("libc")]
        private static extern int close(int fd);
        private string _path;

        private void Publish(string path, byte[] data)
        {
#if UNITY_EDITOR_OSX || (!UNITY_EDITOR && UNITY_STANDALONE_OSX)
            const int createExclusive = 0x200 | 0x800;
#else
            const int createExclusive = 0x40 | 0x80;
#endif
            const int writeOnly = 1, userReadWrite = 384; // 0600
            int fd = open(path, writeOnly | createExclusive, userReadWrite);
            if (fd < 0) throw new IOException("无法创建当前用户的临时连接文件");
            _path = path;
            try
            {
                if (write(fd, data, (UIntPtr)data.Length).ToInt64() != data.Length) throw new IOException("连接文件写入失败");
            }
            catch { Dispose(); throw; }
            finally { close(fd); }
        }

        public void Dispose()
        {
            if (_path == null) return;
            File.Delete(_path);
            _path = null;
        }
#endif
    }
}
#endif
