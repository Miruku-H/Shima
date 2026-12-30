using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Shima.Plugins;

internal sealed class PluginProcessManager(string executable, string directory, string fixedArguments = "")
    : JobBoundProcess(RequireStandardUser(executable), directory, fixedArguments)
{
    private static string RequireStandardUser(string executable) =>
        Elevated ? throw new UnauthorizedAccessException() : executable;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int value, int size, out int returned);

    internal static bool Elevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            const int TokenElevation = 20;
            return !GetTokenInformation(identity.AccessToken, TokenElevation, out var elevated, sizeof(int), out _) ||
                elevated != 0 || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

}

// The job is never inheritable. Windows applies both lists before any child code can run.
internal abstract class JobBoundProcess : IDisposable
{
    private readonly SafeFileHandle _job;
    private int _jobTerminated;
    private int _disposed;
    internal AnonymousPipeServerStream Input { get; }
    internal AnonymousPipeServerStream Output { get; }
    internal AnonymousPipeServerStream Error { get; }
    internal Process Process { get; }

    protected JobBoundProcess(string executable, string directory, string fixedArguments)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("Absolute paths required.");
        _job = CreateJobObjectW(0, null);
        try
        {
            Check(!_job.IsInvalid);
            Input = new(PipeDirection.Out, HandleInheritability.Inheritable);
            Output = new(PipeDirection.In, HandleInheritability.Inheritable);
            Error = new(PipeDirection.In, HandleInheritability.Inheritable);
            Process = Launch(executable, directory, fixedArguments);
            Input.DisposeLocalCopyOfClientHandle();
            Output.DisposeLocalCopyOfClientHandle();
            Error.DisposeLocalCopyOfClientHandle();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private unsafe Process Launch(string path, string directory, string arguments)
    {
        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, x64 / arm64.
        const uint KillOnJobClose = 0x2000, UseStdHandles = 0x100;
        const uint ExtendedStartupInfoPresent = 0x80000, NoWindow = 0x8000000;
        const int HandleList = 0x20002, JobList = 0x2000D;
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException();
        var limits = new JobLimits { Flags = KillOnJobClose };
        Check(SetInformationJobObject(_job, 9, ref limits, (uint)sizeof(JobLimits)));
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        Check(size > 0);
        nint list = Marshal.AllocHGlobal(checked((int)size));
        bool initialized = false;
        try
        {
            Check(initialized = InitializeProcThreadAttributeList(list, 2, 0, ref size));
            nint job = _job.DangerousGetHandle();
            nint* handles = stackalloc nint[] { Input.ClientSafePipeHandle.DangerousGetHandle(),
                Output.ClientSafePipeHandle.DangerousGetHandle(), Error.ClientSafePipeHandle.DangerousGetHandle() };
            Check(UpdateProcThreadAttribute(list, 0, HandleList, handles, 3 * (nuint)sizeof(nint), 0, 0));
            Check(UpdateProcThreadAttribute(list, 0, JobList, &job, (nuint)sizeof(nint), 0, 0));
            var startup = new StartupInfoEx
            {
                Size = (uint)sizeof(StartupInfoEx), Flags = UseStdHandles,
                Input = handles[0], Output = handles[1], Error = handles[2], Attributes = list
            };
            var command = ("\"" + path + "\" " + arguments + "\0").ToCharArray();
            Check(CreateProcessW(path, command, 0, 0, true, ExtendedStartupInfoPresent | NoWindow,
                0, directory, ref startup, out var child));
            try { return Process.GetProcessById(child.ProcessId); }
            finally { CloseHandle(child.Thread); CloseHandle(child.Handle); }
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
            GC.KeepAlive(this);
        }
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    /// <summary>
    /// 立即关闭 Job Object（触发 KillOnJobClose 终止子进程树）并对同步匿名管道发送 CancelIoEx
    /// 唤醒阻塞在 ReadFile/WriteFile 的后台线程。可安全在 UI 线程调用且幂等。
    /// </summary>
    internal void TerminateJob()
    {
        if (Interlocked.Exchange(ref _jobTerminated, 1) != 0) return;
        try { _job?.Dispose(); } catch (Exception ex) { Shima.Core.Diag.RecordSwallowed("PluginProcessManager", ex); }
        CancelPipeIo(Input);
        CancelPipeIo(Output);
        CancelPipeIo(Error);
    }

    private static void CancelPipeIo(AnonymousPipeServerStream? pipe)
    {
        if (pipe is null) return;
        try
        {
            var handle = pipe.SafePipeHandle;
            if (!handle.IsInvalid && !handle.IsClosed)
                _ = CancelIoEx(handle, 0);
        }
        catch (Exception ex)
        {
            Shima.Core.Diag.RecordSwallowed("PluginProcessManager", ex);
            // Ignore handles already closed during teardown.
        }
    }

    public void Dispose()
    {
        TerminateJob();
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { Input?.Dispose(); } catch (Exception ex) { Shima.Core.Diag.RecordSwallowed("PluginProcessManager", ex); }
        try { Output?.Dispose(); } catch (Exception ex) { Shima.Core.Diag.RecordSwallowed("PluginProcessManager", ex); }
        try { Error?.Dispose(); } catch (Exception ex) { Shima.Core.Diag.RecordSwallowed("PluginProcessManager", ex); }
        try { Process?.Dispose(); } catch (Exception ex) { Shima.Core.Diag.RecordSwallowed("PluginProcessManager", ex); }
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct JobLimits { [FieldOffset(16)] public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public uint Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort Show, ReservedSize;
        public nint ReservedData, Input, Output, Error, Attributes;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Handle, Thread; public int ProcessId, ThreadId; }

    private const string Kernel = "kernel32.dll";
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref JobLimits limits, uint length);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport(Kernel, SetLastError = true)]
    private static extern unsafe bool UpdateProcThreadAttribute(nint list, int flags, nint key, void* value, nuint size, nint old, nint returned);
    [DllImport(Kernel)]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string path, [In, Out] char[] command, nint processAttributes,
        nint threadAttributes, bool inherit, uint flags, nint environment, string directory, ref StartupInfoEx info, out ProcessInfo child);
    [DllImport(Kernel)]
    private static extern bool CloseHandle(nint handle);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool CancelIoEx(SafeHandle handle, nint overlapped);
}
