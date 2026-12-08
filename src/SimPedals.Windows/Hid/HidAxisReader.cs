using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SimPedals.Core.Model;
using Windows.Win32;
using Windows.Win32.Devices.HumanInterfaceDevice;
using Windows.Win32.Foundation;

namespace SimPedals.Windows.Hid;

/// <summary>
/// Reads one HID device on its own thread with overlapped <c>ReadFile</c> and extracts axis values with
/// <c>HidP_GetUsageValue</c>. The latest value of each axis is stored before <c>onSample</c> is called, and only
/// changed values are reported. Read errors (e.g. the device was unplugged) end the thread and call <c>onFailed</c>.
/// </summary>
internal sealed unsafe class HidAxisReader : IDisposable
{
    private const uint IoctlHidGetInputReport = 0x000B01A2; // HID_OUT_CTL_CODE(104)
    private const long NoValue = long.MinValue;
    private static readonly TimeSpan InitialReportTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan CancelTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>Events of abandoned I/O requests, kept open on purpose (see <see cref="TryReadInitialReport"/>).</summary>
    private static readonly ConcurrentBag<ManualResetEvent> AbandonedEvents = [];

    private readonly HidDeviceDescriptor _descriptor;
    private readonly SafeFileHandle _handle;
    private readonly PHIDP_PREPARSED_DATA _preparsed;
    private readonly Dictionary<string, int> _axisIndex;
    private readonly long[] _values;
    private readonly Action<AxisSample> _onSample;
    private readonly Action<HidAxisReader> _onFailed;
    private readonly ManualResetEvent _cancel = new(false);
    private readonly object _gate = new();
    private Thread? _thread;
    private bool _stopped;
    private bool _resourcesReleased;
    private volatile bool _stopRequested;
    private volatile bool _failed;

    private HidAxisReader(HidDeviceDescriptor descriptor, string key, SafeFileHandle handle, PHIDP_PREPARSED_DATA preparsed,
        Action<AxisSample> onSample, Action<HidAxisReader> onFailed)
    {
        _descriptor = descriptor;
        _handle = handle;
        _preparsed = preparsed;
        _onSample = onSample;
        _onFailed = onFailed;
        Info = descriptor.ToDeviceInfo(key);
        _axisIndex = descriptor.Axes.Select((a, i) => (a.Info.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.Ordinal);
        _values = new long[descriptor.Axes.Count];
        Array.Fill(_values, NoValue);
    }

    public DeviceInfo Info { get; }

    public string Key => Info.Key;

    public string Path => _descriptor.Path;

    /// <summary>True once the read loop ended because of an I/O error (not because of <see cref="Stop"/>).</summary>
    public bool Failed => _failed;

    /// <summary>Opens the device for reading; returns null (with the Win32 error) if it cannot be opened.</summary>
    public static HidAxisReader? TryOpen(HidDeviceDescriptor descriptor, string key, Action<AxisSample> onSample,
        Action<HidAxisReader> onFailed, out int error)
    {
        var handle = HidDeviceEnumerator.Open(descriptor.Path, forReading: true);
        if (handle.IsInvalid)
        {
            error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return null;
        }

        PHIDP_PREPARSED_DATA preparsed;
        if (!PInvoke.HidD_GetPreparsedData((HANDLE)handle.DangerousGetHandle(), &preparsed))
        {
            error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            return null;
        }

        error = 0;
        return new HidAxisReader(descriptor, key, handle, preparsed, onSample, onFailed);
    }

    public int? GetRaw(string axisKey)
    {
        if (!_axisIndex.TryGetValue(axisKey, out int index)) return null;
        long value = Volatile.Read(ref _values[index]);
        return value == NoValue ? null : (int)value;
    }

    /// <summary>Starts the read thread. Does nothing after <see cref="Stop"/>.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_stopped || _thread is not null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = $"SimPedals HID reader {Key}" };
            _thread.Start();
        }
    }

    /// <summary>
    /// Stops the read thread and waits for it, unless called from that thread (e.g. from a sample handler).
    /// Idempotent. No sample is reported after this returns.
    /// </summary>
    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            _stopRequested = true;
            thread = _thread;
            if (!_resourcesReleased) _cancel.Set();
        }

        if (thread is null)
        {
            ReleaseResources();
        }
        else if (thread != Thread.CurrentThread)
        {
            thread.Join();
        }
        // When called from the read thread, the thread releases its resources when it unwinds.
    }

    public void Dispose() => Stop();

    private void Run()
    {
        int reportLength = Math.Max((int)_descriptor.InputReportLength, 1);
        var overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        var buffer = (byte*)NativeMemory.AllocZeroed((nuint)reportLength);
        var ioDone = new ManualResetEvent(false);
        try
        {
            overlapped->EventHandle = ioDone.SafeWaitHandle.DangerousGetHandle();
            ReadCurrentState(reportLength);

            while (!_stopRequested)
            {
                bool started = PInvoke.ReadFile(Handle, buffer, (uint)reportLength, null, overlapped);
                var outcome = Complete(started, overlapped, ioDone, out uint bytes, out int error);
                if (outcome == IoOutcome.Cancelled) break;
                if (outcome == IoOutcome.Failed)
                {
                    Fail($"ReadFile failed ({error})");
                    break;
                }
                ProcessReport(buffer, bytes);
            }
        }
        catch (Exception ex)
        {
            Fail(ex.ToString());
        }
        finally
        {
            NativeMemory.Free(buffer);
            NativeMemory.Free(overlapped);
            ioDone.Dispose();
            ReleaseResources();
        }
    }

    /// <summary>
    /// Asks the device for its current input reports, so values are known even if the device only sends reports on
    /// change. Best effort: not every device supports it. Stops at the first request that times out.
    /// </summary>
    private void ReadCurrentState(int reportLength)
    {
        foreach (byte reportId in _descriptor.Axes.Select(a => a.ReportId).Distinct())
        {
            if (_stopRequested || !TryReadInitialReport(reportId, reportLength)) return;
        }
    }

    /// <summary>An answer to <c>IOCTL_HID_GET_INPUT_REPORT</c> is used only if it has the full input report length.</summary>
    internal static bool IsCompleteReport(uint bytesTransferred, int reportLength) =>
        reportLength > 0 && bytesTransferred == (uint)reportLength;

    /// <summary>
    /// One <c>IOCTL_HID_GET_INPUT_REPORT</c>, limited to <see cref="InitialReportTimeout"/> so that firmware which pends
    /// or NAKs it cannot keep the reader from reaching its read loop. On timeout (or Stop) the request is cancelled and
    /// awaited for at most <see cref="CancelTimeout"/>. If the driver does not complete the cancellation in that time,
    /// the request's OVERLAPPED, buffer and event are deliberately leaked (a few dozen bytes once per device start):
    /// the driver may still write to them, so freeing them could corrupt memory. Returns false when no further report
    /// should be requested (timed out or stopping).
    /// </summary>
    private bool TryReadInitialReport(byte reportId, int reportLength)
    {
        var overlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        var buffer = (byte*)NativeMemory.AllocZeroed((nuint)reportLength);
        var ioDone = new ManualResetEvent(false);
        bool abandoned = false;
        try
        {
            overlapped->EventHandle = ioDone.SafeWaitHandle.DangerousGetHandle();
            buffer[0] = reportId;
            bool started = PInvoke.DeviceIoControl(Handle, IoctlHidGetInputReport, buffer, (uint)reportLength,
                buffer, (uint)reportLength, null, overlapped);
            if (!started && Marshal.GetLastPInvokeError() != (int)WIN32_ERROR.ERROR_IO_PENDING) return true; // unsupported

            int signalled = WaitHandle.WaitAny([_cancel, ioDone], InitialReportTimeout);
            if (signalled == 1)
            {
                uint bytes;
                if (PInvoke.GetOverlappedResult(Handle, overlapped, &bytes, false) && IsCompleteReport(bytes, reportLength))
                {
                    ProcessReport(buffer, bytes);
                }
                return true;
            }

            if (signalled == WaitHandle.WaitTimeout)
            {
                Trace.TraceInformation($"SimPedals HID: {Key} did not answer GET_INPUT_REPORT within " +
                    $"{InitialReportTimeout.TotalMilliseconds} ms; reading reports as they arrive.");
            }
            PInvoke.CancelIoEx(Handle, overlapped);
            if (ioDone.WaitOne(CancelTimeout))
            {
                uint ignored;
                PInvoke.GetOverlappedResult(Handle, overlapped, &ignored, false);
            }
            else
            {
                abandoned = true;
                Trace.TraceWarning($"SimPedals HID: {Key} ignored the cancellation of GET_INPUT_REPORT; the request is abandoned.");
            }
            return false;
        }
        finally
        {
            if (abandoned)
            {
                AbandonedEvents.Add(ioDone); // keep the event handle open; overlapped and buffer stay allocated
            }
            else
            {
                NativeMemory.Free(buffer);
                NativeMemory.Free(overlapped);
                ioDone.Dispose();
            }
        }
    }

    private enum IoOutcome { Completed, Cancelled, Failed }

    /// <summary>
    /// Waits for an overlapped <c>ReadFile</c>; on <see cref="Stop"/> cancels it and waits until it is aborted
    /// (reads are completed by the HID class driver, which honours cancellation).
    /// </summary>
    private IoOutcome Complete(bool started, NativeOverlapped* overlapped, ManualResetEvent ioDone, out uint bytes, out int error)
    {
        bytes = 0;
        error = 0;
        if (!started)
        {
            error = Marshal.GetLastPInvokeError();
            if (error != (int)WIN32_ERROR.ERROR_IO_PENDING) return IoOutcome.Failed;
        }

        // _cancel first: WaitAny reports the lowest signalled index, so a busy device cannot starve Stop.
        if (WaitHandle.WaitAny([_cancel, ioDone]) == 0)
        {
            PInvoke.CancelIoEx(Handle, overlapped);
            uint ignored;
            PInvoke.GetOverlappedResult(Handle, overlapped, &ignored, true); // the buffer must not be freed before the I/O ends
            return IoOutcome.Cancelled;
        }

        uint transferred;
        if (!PInvoke.GetOverlappedResult(Handle, overlapped, &transferred, false))
        {
            error = Marshal.GetLastPInvokeError();
            return _stopRequested ? IoOutcome.Cancelled : IoOutcome.Failed;
        }
        bytes = transferred;
        return IoOutcome.Completed;
    }

    private void ProcessReport(byte* report, uint length)
    {
        var axes = _descriptor.Axes;
        for (int i = 0; i < axes.Count; i++)
        {
            var axis = axes[i];
            uint value;
            var status = PInvoke.HidP_GetUsageValue(HIDP_REPORT_TYPE.HidP_Input, axis.Info.UsagePage, axis.LinkCollection,
                axis.Info.Usage, &value, _preparsed, report, length);
            if (status != NTSTATUS.HIDP_STATUS_SUCCESS) continue; // e.g. the axis is in another report id

            int raw = HidValue.SignExtend(value, axis.BitSize, axis.Info.LogicalMin);
            if (Volatile.Read(ref _values[i]) == raw) continue;

            Volatile.Write(ref _values[i], raw);
            if (_stopRequested) return;
            _onSample(new AxisSample(Key, axis.Info.Key, raw));
        }
    }

    private void Fail(string reason)
    {
        if (_stopRequested) return;
        Trace.TraceInformation($"SimPedals HID: reader for {Key} stopped: {reason}");
        _failed = true;
        _onFailed(this);
    }

    private HANDLE Handle => (HANDLE)_handle.DangerousGetHandle();

    private void ReleaseResources()
    {
        lock (_gate)
        {
            if (_resourcesReleased) return;
            _resourcesReleased = true;
            _cancel.Dispose();
        }
        PInvoke.HidD_FreePreparsedData(_preparsed);
        _handle.Dispose();
    }
}
