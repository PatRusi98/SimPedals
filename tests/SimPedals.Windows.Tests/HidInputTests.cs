using System.Collections.Concurrent;
using System.Diagnostics;
using SimPedals.Core.Model;
using SimPedals.Windows.Hid;

namespace SimPedals.Windows.Tests;

public class HidInputTests
{
    private const ushort FanatecVid = 0x0EB7;
    private const ushort CslPedalsLckPid = 0x6205;

    // ---- Hot-plug planning (no hardware) ----

    [Fact]
    public void PlanHotplug_NewDevice_IsConnected()
    {
        var plan = HidInput.PlanHotplug(Active(), Set(), Present(("p1", "K1")), Set());

        Assert.Empty(plan.Disconnect);
        Assert.Equal(["p1"], plan.Connect);
    }

    [Fact]
    public void PlanHotplug_UnchangedDevice_DoesNothing()
    {
        var plan = HidInput.PlanHotplug(Active(("p1", "K1")), Set(), Present(("p1", "K1")), Set());

        Assert.Empty(plan.Disconnect);
        Assert.Empty(plan.Connect);
    }

    [Fact]
    public void PlanHotplug_MissingDevice_IsDisconnected()
    {
        var plan = HidInput.PlanHotplug(Active(("p1", "K1"), ("p2", "K2")), Set(), Present(("p2", "K2")), Set());

        Assert.Equal(["p1"], plan.Disconnect);
        Assert.Empty(plan.Connect);
    }

    [Fact]
    public void PlanHotplug_KeyChanged_IsDisconnectedAndReconnected()
    {
        var plan = HidInput.PlanHotplug(Active(("p1", "K1")), Set(), Present(("p1", "K1#2")), Set());

        Assert.Equal(["p1"], plan.Disconnect);
        Assert.Equal(["p1"], plan.Connect);
    }

    [Fact]
    public void PlanHotplug_FailedReader_IsDisconnectedAndReopenedWhenStillPresent()
    {
        var plan = HidInput.PlanHotplug(Active(("p1", "K1")), Set("p1"), Present(("p1", "K1")), Set());

        Assert.Equal(["p1"], plan.Disconnect);
        Assert.Equal(["p1"], plan.Connect);
    }

    [Fact]
    public void PlanHotplug_DeferredPath_IsNotConnectedYet()
    {
        var plan = HidInput.PlanHotplug(Active(("p1", "K1")), Set("p1"), Present(("p1", "K1"), ("p2", "K2")), Set("p1"));

        Assert.Equal(["p1"], plan.Disconnect);
        Assert.Equal(["p2"], plan.Connect);
    }

    [Fact]
    public void PlanHotplug_InstanceIdChanged_IsDisconnectedAndReconnected()
    {
        // A first description may have fallen back (e.g. instance id = device path); a corrected one must reach consumers.
        var active = new Dictionary<string, HotplugIdentity> { ["p1"] = new("K1", @"\\?\hid#p1", "Pedals") };
        var plan = HidInput.PlanHotplug(active, Set(), [("p1", new HotplugIdentity("K1", @"HID\VID_0EB7&PID_6205\1", "Pedals"))], Set());

        Assert.Equal(["p1"], plan.Disconnect);
        Assert.Equal(["p1"], plan.Connect);
    }

    [Fact]
    public void PlanHotplug_ProductNameChanged_IsDisconnectedAndReconnected()
    {
        var active = new Dictionary<string, HotplugIdentity> { ["p1"] = new("K1", "I1", "HID device VID_0EB7&PID_6205") };
        var plan = HidInput.PlanHotplug(active, Set(), [("p1", new HotplugIdentity("K1", "I1", "FANATEC CSL Pedals LCK"))], Set());

        Assert.Equal(["p1"], plan.Disconnect);
        Assert.Equal(["p1"], plan.Connect);
    }

    // ---- Descriptor cache (no hardware) ----

    [Fact]
    public void ShouldCache_TransientFailure_IsNotCached() => Assert.False(HidInput.ShouldCache(queried: false, null));

    [Fact]
    public void ShouldCache_NotAGameController_IsCached() => Assert.True(HidInput.ShouldCache(queried: true, null));

    [Fact]
    public void ShouldCache_CompleteDescriptor_IsCached() => Assert.True(HidInput.ShouldCache(queried: true, Descriptor(isComplete: true)));

    [Fact]
    public void ShouldCache_DescriptorWithFallbacks_IsNotCached() =>
        Assert.False(HidInput.ShouldCache(queried: true, Descriptor(isComplete: false)));

    // ---- Lifecycle (no hardware needed) ----

    [Fact]
    public void Dispose_IsIdempotent_AndStartAfterDisposeThrows()
    {
        var input = new HidInput(TimeSpan.FromSeconds(1));
        input.Dispose();
        input.Dispose();

        Assert.Throws<ObjectDisposedException>(input.Start);
    }

    [Fact]
    public void GetRaw_UnknownDevice_IsNull()
    {
        using var input = new HidInput(TimeSpan.FromSeconds(1));

        Assert.Null(input.GetRaw("VID_0000&PID_0000&LOC_x", "1:48#0"));
        Assert.Null(input.GetDevicePath("VID_0000&PID_0000&LOC_x"));
    }

    // ---- Hardware (skipped unless a Fanatec device is connected) ----

    [Fact]
    public void Fanatec_CslPedalsLck_HasXYZAxes()
    {
        Assert.SkipUnless(HidInputProbe.HasVid(FanatecVid), "No Fanatec device (VID 0x0EB7) connected.");

        using var input = new HidInput(TimeSpan.FromSeconds(1));
        input.Start();

        var device = Assert.Single(input.Devices, d => d.VendorId == FanatecVid && d.ProductId == CslPedalsLckPid);
        var usages = device.Axes.Where(a => a.UsagePage == 0x01).Select(a => a.Usage).ToList();
        Assert.Contains((ushort)0x30, usages);
        Assert.Contains((ushort)0x31, usages);
        Assert.Contains((ushort)0x32, usages);
        Assert.All(device.Axes, a => Assert.True(a.LogicalMax > a.LogicalMin, $"{a.Key}: {a.LogicalMin}..{a.LogicalMax}"));
        Assert.StartsWith(@"HID\VID_0EB7&PID_6205", device.InstanceId, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("VID_0EB7&PID_6205&", device.Key);
        Assert.False(string.IsNullOrWhiteSpace(device.LocationPath));
        Assert.False(string.IsNullOrWhiteSpace(device.ProductName));
        Assert.NotNull(input.GetDevicePath(device.Key));
        Assert.DoesNotContain(input.Devices, d => d.VendorId == 0x1234 && d.ProductId == 0xBEAD); // never vJoy itself
    }

    [Fact]
    public void Fanatec_DeviceReport_IncludesBitSizesReadFromTheDevice()
    {
        Assert.SkipUnless(HidInputProbe.HasVid(FanatecVid), "No Fanatec device (VID 0x0EB7) connected.");

        using var input = new HidInput(TimeSpan.FromSeconds(1));
        input.Start();
        var device = input.Devices.First(d => d.VendorId == FanatecVid);

        var json = DeviceReport.ToJson(device, input.GetDevicePath(device.Key)!);
        TestContext.Current.TestOutputHelper?.WriteLine(json);

        var axes = System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("axes").EnumerateArray().ToList();
        Assert.Equal(device.Axes.Count, axes.Count);
        Assert.All(axes, a => Assert.True(a.GetProperty("bitSize").GetInt32() > 0));
    }

    [Fact]
    public void Fanatec_DisposeFromSampleHandler_DoesNotDeadlock()
    {
        Assert.SkipUnless(HidInputProbe.HasVid(FanatecVid), "No Fanatec device (VID 0x0EB7) connected.");

        var input = new HidInput(TimeSpan.FromSeconds(1));
        try
        {
            using var sampled = new ManualResetEventSlim();
            using var disposed = new ManualResetEventSlim();
            input.Sample += _ =>
            {
                sampled.Set();
                input.Dispose(); // runs on the reader thread, which cannot join itself
                disposed.Set();
            };
            input.Start();

            bool done = disposed.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.SkipWhen(!done && !sampled.IsSet, "Device idle, no report within 3 s.");
            Assert.True(done, "Dispose from the sample handler hung.");
            Assert.Empty(input.Devices);
        }
        finally
        {
            input.Dispose();
        }
    }

    [Fact]
    public void Fanatec_Start_RaisesConnectedBeforeSamples_AndReadsAFirstValue()
    {
        Assert.SkipUnless(HidInputProbe.HasVid(FanatecVid), "No Fanatec device (VID 0x0EB7) connected.");

        using var input = new HidInput(TimeSpan.FromSeconds(1));
        var events = new ConcurrentQueue<string>();
        string? fanatecKey = null;
        input.DeviceConnected += d =>
        {
            if (d.VendorId == FanatecVid) fanatecKey = d.Key;
            events.Enqueue("connected:" + d.Key);
        };
        input.Sample += s =>
        {
            Assert.Equal(s.Raw, input.GetRaw(s.DeviceKey, s.AxisKey)); // GetRaw is updated before Sample
            events.Enqueue("sample:" + s.DeviceKey);
        };

        input.Start();

        Assert.NotNull(fanatecKey);
        var x = input.Devices.Single(d => d.Key == fanatecKey).Axes.First(a => a.UsagePage == 0x01 && a.Usage == 0x30);
        Assert.SkipWhen(!SpinWait.SpinUntil(() => input.GetRaw(fanatecKey, x.Key) is not null, TimeSpan.FromSeconds(3)),
            "Device idle, no report within 3 s.");
        var raw = input.GetRaw(fanatecKey, x.Key)!.Value;
        Assert.InRange(raw, x.LogicalMin, x.LogicalMax);

        // GetRaw is updated just before Sample is raised, so wait for the event itself.
        Assert.True(SpinWait.SpinUntil(() => events.Contains("sample:" + fanatecKey), TimeSpan.FromSeconds(1)));
        var forDevice = events.Where(e => e.EndsWith(":" + fanatecKey, StringComparison.Ordinal)).ToList();
        Assert.Equal("connected:" + fanatecKey, forDevice[0]);
    }

    [Fact]
    public void Fanatec_Dispose_StopsReadersQuickly_AndNoEventsAfterwards()
    {
        Assert.SkipUnless(HidInputProbe.HasVid(FanatecVid), "No Fanatec device (VID 0x0EB7) connected.");

        var input = new HidInput(TimeSpan.FromSeconds(1));
        int eventsAfterDispose = 0;
        bool disposed = false;
        input.Sample += _ => { if (Volatile.Read(ref disposed)) Interlocked.Increment(ref eventsAfterDispose); };
        input.DeviceDisconnected += _ => { if (Volatile.Read(ref disposed)) Interlocked.Increment(ref eventsAfterDispose); };
        input.Start();
        Thread.Sleep(200);

        var sw = Stopwatch.StartNew();
        input.Dispose();
        sw.Stop();
        Volatile.Write(ref disposed, true);
        Thread.Sleep(200);

        Assert.True(sw.ElapsedMilliseconds < 1000, $"Dispose took {sw.ElapsedMilliseconds} ms.");
        Assert.Equal(0, eventsAfterDispose);
        Assert.Empty(input.Devices);
        input.Dispose();
    }

    /// <summary>
    /// Manual check: prints the connected devices and their samples for 10 s while you press the pedals.
    /// Run: <c>dotnet test --project tests/SimPedals.Windows.Tests -- --filter-method "*Manual_PrintSamples" --explicit only</c>.
    /// </summary>
    [Fact(Explicit = true)]
    public void Manual_PrintSamples()
    {
        var output = TestContext.Current.TestOutputHelper!;
        using var input = new HidInput(TimeSpan.FromSeconds(1));
        var last = new ConcurrentDictionary<(string, string), int>();
        input.DeviceConnected += d => output.WriteLine(Describe(d, input));
        input.DeviceDisconnected += k => output.WriteLine($"disconnected: {k}");
        input.Sample += s => last[(s.DeviceKey, s.AxisKey)] = s.Raw;
        input.Start();

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(250);
            foreach (var device in input.Devices)
            {
                var values = device.Axes.Select(a => $"{a.DefaultName}={input.GetRaw(device.Key, a.Key)?.ToString() ?? "-"}");
                output.WriteLine($"{sw.Elapsed.TotalSeconds,5:0.00}s {device.Key}: {string.Join("  ", values)}");
            }
        }
        output.WriteLine($"distinct axes that sent samples: {last.Count}");
    }

    private static string Describe(DeviceInfo d, HidInput input) =>
        $"connected: {d.Key}\n  product: {d.ProductName}\n  instance: {d.InstanceId}\n  location: {d.LocationPath}\n  path: {input.GetDevicePath(d.Key)}\n" +
        string.Join("\n", d.Axes.Select(a => $"  axis {a.Key} {a.DefaultName}: {a.LogicalMin}..{a.LogicalMax}"));

    private static Dictionary<string, HotplugIdentity> Active(params (string Path, string Key)[] active) =>
        active.ToDictionary(a => a.Path, a => Identity(a.Key));

    private static List<(string Path, HotplugIdentity Identity)> Present(params (string Path, string Key)[] present) =>
        [.. present.Select(p => (p.Path, Identity(p.Key)))];

    private static HotplugIdentity Identity(string key) => new(key, "instance-" + key, "Pedals");

    private static HidDeviceDescriptor Descriptor(bool isComplete) =>
        new("p1", @"HID\VID_0EB7&PID_6205\1", 0x0EB7, 0x6205, "Pedals", null, "loc", 8, [], isComplete);

    private static HashSet<string> Set(params string[] paths) => [.. paths];
}
