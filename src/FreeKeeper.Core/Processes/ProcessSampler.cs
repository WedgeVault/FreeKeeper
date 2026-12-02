using System.Diagnostics;
using System.Runtime.InteropServices;
using FreeKeeper.Core.Util;

namespace FreeKeeper.Core.Processes;

public sealed class ProcSample
{
    public int Pid;
    public int ParentPid;
    public string Name = "";
    public long CreateTime;
    public double Cpu;
    public long PrivateWorkingSet;
    public long IoBytesPerSec;
    public int Threads;
    public int Handles;
    public int SessionId;
}

/// <summary>
/// Samples every process with a single NtQuerySystemInformation call — no per-process handles,
/// which is what keeps the live view cheap.
/// </summary>
public sealed unsafe class ProcessSampler : IDisposable
{
    void* _buffer;
    int _size = 1 << 20;
    Dictionary<int, (long Create, long Cpu, long Io)> _prev = new();
    long _prevStamp;

    public double TotalCpu { get; private set; }

    public List<ProcSample> Sample()
    {
        int status;
        while (true)
        {
            if (_buffer == null) _buffer = NativeMemory.Alloc((nuint)_size);
            status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, _buffer, _size, out int needed);
            if (status != Native.STATUS_INFO_LENGTH_MISMATCH) break;
            NativeMemory.Free(_buffer);
            _buffer = null;
            _size = Math.Max(_size * 2, needed + 65536);
        }
        if (status != 0) throw new InvalidOperationException($"NtQuerySystemInformation failed (0x{status:X8})");

        long now = Stopwatch.GetTimestamp();
        double elapsed100ns = _prevStamp == 0 ? 0 : (now - _prevStamp) * 1e7 / Stopwatch.Frequency;
        int cpus = Environment.ProcessorCount;
        var next = new Dictionary<int, (long, long, long)>(_prev.Count + 16);
        var list = new List<ProcSample>(Math.Max(256, _prev.Count));
        double total = 0;

        byte* p = (byte*)_buffer;
        while (true)
        {
            var spi = (Native.SYSTEM_PROCESS_INFORMATION*)p;
            int pid = (int)spi->UniqueProcessId;
            long cpu = spi->UserTime + spi->KernelTime;
            long io = spi->ReadTransferCount + spi->WriteTransferCount;

            if (pid != 0)
            {
                var s = new ProcSample
                {
                    Pid = pid,
                    ParentPid = (int)spi->InheritedFromUniqueProcessId,
                    Name = spi->NameBuffer == IntPtr.Zero ? "System" : new string((char*)spi->NameBuffer, 0, spi->NameLength / 2),
                    CreateTime = spi->CreateTime,
                    PrivateWorkingSet = spi->WorkingSetPrivateSize,
                    Threads = (int)spi->NumberOfThreads,
                    Handles = (int)spi->HandleCount,
                    SessionId = (int)spi->SessionId,
                };
                if (elapsed100ns > 0 && _prev.TryGetValue(pid, out var prev) && prev.Create == spi->CreateTime)
                {
                    s.Cpu = Math.Clamp((cpu - prev.Cpu) / elapsed100ns / cpus * 100.0, 0, 100);
                    s.IoBytesPerSec = (long)Math.Max(0, (io - prev.Io) * 1e7 / elapsed100ns);
                }
                total += s.Cpu;
                list.Add(s);
            }
            next[pid] = (spi->CreateTime, cpu, io);

            if (spi->NextEntryOffset == 0) break;
            p += spi->NextEntryOffset;
        }

        _prev = next;
        _prevStamp = now;
        TotalCpu = Math.Min(100, total);
        return list;
    }

    public void Dispose()
    {
        if (_buffer != null) { NativeMemory.Free(_buffer); _buffer = null; }
    }
}
