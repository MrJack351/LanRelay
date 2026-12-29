using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace LanRelay
{
    // The only outbound route for client traffic. No public API, config file or
    // credentials are needed. The Windows job closes the child on application exit.
    public sealed class GostCore : IDisposable
    {
        public const string Version = "3.3.3";
        const string BinaryHash = "029EDDDBC674D2798B92BBFBCE1337C601E9DB1AFEB8C837B426A6226F59DD95";
        Process child;
        IntPtr job;
        public int Port { get; private set; }
        public bool Running { get { return child != null && !child.HasExited; } }

        private GostCore() { }

        static bool Matches(Stream file)
        {
            using (var digest = SHA256.Create())
                return BitConverter.ToString(digest.ComputeHash(file)).Replace("-", "") == BinaryHash;
        }

        static string Extract()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                      "LanRelay", "engine", Version + "-x64");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, "gost.exe");
            if (File.Exists(target))
            {
                using (var input = File.OpenRead(target))
                    if (Matches(input)) return target;
                throw new InvalidDataException("GOST SHA-256 mismatch: " + target);
            }
            string temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var zip = new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("gost.zip"), ZipArchiveMode.Read))
                using (var file = zip.GetEntry("gost.exe").Open())
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    file.CopyTo(output);
                    output.Position = 0;
                    if (!Matches(output)) throw new InvalidDataException("Invalid embedded GOST binary");
                }
                try { File.Move(temp, target); }
                catch (IOException) { if (!File.Exists(target)) throw; } // Concurrent startup verifies below.
                return target;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static GostCore Start(string host, int upstreamPort)
        {
            string name; int port;
            if (!NetworkInfo.TryParseProxy(host + ":" + upstreamPort, out name, out port) || name != host)
                throw new ArgumentException("Invalid upstream proxy");
            string file = Extract();
            var core = new GostCore();
            try
            {
                var reserve = new TcpListener(IPAddress.Loopback, 0);
                try
                {
                    reserve.Start();
                    core.Port = ((IPEndPoint)reserve.LocalEndpoint).Port;
                }
                finally { reserve.Stop(); }
                // An explicit inline configuration avoids loading gost.yml from
                // a working directory. Only validated host and port values enter it.
                string config = @"{""services"":[{""name"":""lanrelay"",""addr"":""127.0.0.1:" + core.Port +
                    @""",""handler"":{""type"":""http"",""chain"":""local""},""listener"":{""type"":""tcp""}}]," +
                    @"""chains"":[{""name"":""local"",""hops"":[{""name"":""proxy"",""nodes"":[{""name"":""system"",""addr"":""" +
                    host + ":" + port + @""",""connector"":{""type"":""http""},""dialer"":{""type"":""tcp""}}]}]}]," +
                    @"""log"":{""output"":""discard"",""level"":""error""}}";
                core.CreateJob();
                using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!Matches(locked)) throw new InvalidDataException("Invalid GOST binary");
                    core.child = Process.Start(new ProcessStartInfo(file, "-C \"" + config.Replace("\"", "\\\"") + "\"") {
                        WorkingDirectory = Path.GetDirectoryName(file),
                        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                    });
                    if (!AssignProcessToJobObject(core.job, core.child.Handle)) throw new Win32Exception();
                }
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 6500 && core.Running)
                {
                    try
                    {
                        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                        {
                            IAsyncResult result = socket.BeginConnect(IPAddress.Loopback, core.Port, null, null);
                            using (var wait = result.AsyncWaitHandle)
                            {
                                if (!wait.WaitOne(110)) continue;
                                socket.EndConnect(result);
                            }
                            if (!core.child.WaitForExit(50)) return core;
                        }
                    }
                    catch (SocketException) { Thread.Sleep(60); }
                }
                throw new IOException("GOST did not start");
            }
            catch { core.Dispose(); throw; }
        }

        void CreateJob()
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception();
            var limits = new JobLimits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(JobLimits))))
                throw new Win32Exception();
        }

        public void Dispose()
        {
            if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
            if (child != null)
            {
                try
                {
                    if (!child.WaitForExit(300)) { child.Kill(); child.WaitForExit(1000); }
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                child.Dispose();
                child = null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr Minimum, Maximum;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
            public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int info, ref JobLimits limits, int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr child);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
    }
}
