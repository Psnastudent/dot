using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Dot.Assistant;

/// <summary>Owns a private server and verifies each connection before any HTTP bytes are sent.</summary>
internal sealed class OllamaServer : IDisposable
{
    private readonly SafeFileHandle job;
    private readonly Process process;
    private readonly IPEndPoint endpoint;
    public bool HasExited => process.HasExited;
    public Uri Address => new($"http://{endpoint}/");

    public OllamaServer()
    {
        // Pin the installed binary rather than resolving an unknown executable on PATH.
        const string executable = @"D:\Ollama\ollama.exe";
        if (!File.Exists(executable)) throw new InvalidOperationException(@"Dot needs the local Ollama installation in D:\Ollama.");
        var models = Environment.GetEnvironmentVariable("OLLAMA_MODELS", EnvironmentVariableTarget.User);
        if (string.IsNullOrEmpty(models) || !OnDataDrive(models) || !Directory.Exists(models))
            throw new InvalidOperationException(@"Set OLLAMA_MODELS to the local models folder on D:.");
        using var identity = WindowsIdentity.GetCurrent();
        var home = Path.Combine(AppContext.BaseDirectory, "data", identity.User!.Value, "ollama");
        if (!OnDataDrive(home)) throw new InvalidOperationException("Run Dot from D: to keep local AI files there.");
        var temp = Directory.CreateDirectory(Path.Combine(home, "tmp")).FullName;
        // Reserve a random free port. Another process could race the handoff, so ConnectAsync
        // checks both the listening PID and the established connection's PID.
        using (var reservation = new TcpListener(IPAddress.Loopback, 0))
        {
            reservation.ExclusiveAddressUse = true;
            reservation.Start();
            endpoint = (IPEndPoint)reservation.LocalEndpoint;
        }
        var start = new ProcessStartInfo(executable, "serve")
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        // Keep Ollama's configuration, cache, and temporary files separate from the user's
        // ordinary Ollama service. Do not inherit API keys, proxies, logging or remote hosts.
        start.Environment.Clear();
        foreach (var name in new[] { "SystemRoot", "windir", "ComSpec", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE" })
            start.Environment[name] = Environment.GetEnvironmentVariable(name);
        start.Environment["PATH"] = start.WorkingDirectory + ";" + Environment.SystemDirectory;
        foreach (var name in new[] { "USERPROFILE", "HOME", "LOCALAPPDATA", "APPDATA" })
            start.Environment[name] = home;
        start.Environment["TEMP"] = start.Environment["TMP"] = temp;
        start.Environment["HTTP_PROXY"] = start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:0";
        start.Environment["NO_PROXY"] = "127.0.0.1,localhost,::1";
        start.Environment["OLLAMA_MODELS"] = models;
        start.Environment["OLLAMA_HOST"] = endpoint.ToString();
        start.Environment["OLLAMA_NO_CLOUD"] = "1";
        start.Environment["OLLAMA_KEEP_ALIVE"] = "0";
        start.Environment["OLLAMA_NOPRUNE"] = "1";
        start.Environment["OLLAMA_MAX_LOADED_MODELS"] = "1";
        start.Environment["OLLAMA_NUM_PARALLEL"] = "1";
        // This i3 laptop has only an integrated GPU. Skip the costly Vulkan probe.
        start.Environment["OLLAMA_VULKAN"] = "0";
        start.Environment["GGML_VK_VISIBLE_DEVICES"] = "-1";
        start.Environment["OLLAMA_CONTEXT_LENGTH"] = "2048";

        // Windows will stop this server and its model workers even if Dot exits unexpectedly.
        job = CreateJobObjectW(IntPtr.Zero, null);
        try
        {
            const int extendedLimitInformation = 9;
            const uint killOnJobClose = 0x2000;
            var limits = new ExtendedLimits { LimitFlags = killOnJobClose };
            if (job.IsInvalid || !SetInformationJobObject(job, extendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception();
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Ollama.");
            if (!AssignProcessToJobObject(job, process.SafeHandle))
            {
                var error = new Win32Exception();
                using (process) if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw error;
            }
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    private static bool OnDataDrive(string path) =>
        Path.IsPathFullyQualified(path) && string.Equals(Path.GetPathRoot(path), @"D:\", StringComparison.OrdinalIgnoreCase)
        && new DriveInfo("D").DriveType == DriveType.Fixed;

    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        const string unavailable = "Dot could not verify its private Ollama connection. Please retry.";
        if (context.DnsEndPoint.Host != "127.0.0.1" || context.DnsEndPoint.Port != endpoint.Port)
            throw new InvalidOperationException(unavailable);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited) throw new InvalidOperationException(unavailable);
            var listener = Owner(endpoint.Port, 0);
            if (listener == process.Id) break;
            if (listener != 0) throw new InvalidOperationException(unavailable);
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, ct).ConfigureAwait(false);
            int localPort = ((IPEndPoint)socket.LocalEndPoint!).Port;
            if (Owner(endpoint.Port, localPort) != process.Id || process.HasExited)
                throw new InvalidOperationException(unavailable);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    // MIB_TCPTABLE_OWNER_PID contains a row count followed by six DWORDs per IPv4 socket.
    // Match the server's end of this exact socket. An address/port check alone is insufficient.
    internal static int Owner(int serverPort, int clientPort)
    {
        const uint insufficientBuffer = 122, ipv4 = 2, listeners = 3, connections = 4;
        uint table = clientPort == 0 ? listeners : connections;
        var state = clientPort == 0 ? TcpState.Listen : TcpState.Established;
        uint loopback = BitConverter.ToUInt32(IPAddress.Loopback.GetAddressBytes());
        static ushort Port(uint n) => unchecked((ushort)IPAddress.NetworkToHostOrder((short)n));
        int size = 8192;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var bytes = new byte[size];
            uint error = GetExtendedTcpTable(bytes, ref size, false, ipv4, table, 0);
            if (error == insufficientBuffer) { size += 1024; continue; }
            if (error != 0) throw new Win32Exception((int)error);
            var rows = MemoryMarshal.Cast<byte, uint>(bytes);
            for (int i = 1; i <= rows[0] * 6; i += 6)
            {
                if (rows[i] != (uint)state || rows[i+1] != loopback || Port(rows[i+2]) != serverPort) continue;
                if (clientPort != 0 && (rows[i+3] != loopback || Port(rows[i+4]) != clientPort)) continue;
                return (int)rows[i+5];
            }
            return 0;
        }
        throw new InvalidOperationException("Windows could not verify the local AI connection.");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable([Out] byte[] table, ref int size, bool sorted,
        uint addressFamily, uint tableClass, uint reserved);

    public void Dispose()
    {
        job.Dispose();
        process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
