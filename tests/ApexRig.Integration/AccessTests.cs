using System.Security.Principal;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using ApexRig.Windows;
using Microsoft.Win32;

namespace ApexRig.Integration;

public sealed class RegistryAccessTests : IDisposable
{
    private const string TestPath = @"SOFTWARE\ApexRig-Test";
    private static readonly string Sid = WindowsIdentity.GetCurrent().User!.Value;
    private static readonly InteractiveUser Me = new(Sid, WindowsIdentity.GetCurrent().Name, System.Diagnostics.Process.GetCurrentProcess().SessionId);

    public void Dispose()
    {
        Registry.Users.DeleteSubKeyTree($@"{Sid}\{TestPath}", throwOnMissingSubKey: false);
        if (Gate.IsAdmin)
            RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).DeleteSubKeyTree(TestPath, throwOnMissingSubKey: false);
    }

    public static TheoryData<RegistryValue> AllKinds() =>
    [
        new RegistryValue(RegKind.String, "x"),
        new RegistryValue(RegKind.ExpandString, "%WINDIR%\\x"),
        new RegistryValue(RegKind.DWord, uint.MaxValue),
        new RegistryValue(RegKind.QWord, ulong.MaxValue),
        new RegistryValue(RegKind.Binary, new byte[] { 0, 1, 255 }),
        new RegistryValue(RegKind.MultiString, new[] { "a", "b" }),
    ];

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void Registry_roundtrip_all_kinds_machine(RegistryValue v)
    {
        Gate.VmAdmin();
        var r = new RegistryAccess(Me);
        r.Write(RegHive.Machine, TestPath, "V", v);
        r.Read(RegHive.Machine, TestPath, "V").ShouldBe(v);
        r.Delete(RegHive.Machine, TestPath, "V");
        r.Read(RegHive.Machine, TestPath, "V").ShouldBeNull();
    }

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void Registry_roundtrip_all_kinds_user(RegistryValue v)
    {
        Gate.Vm();
        var r = new RegistryAccess(Me);
        r.Write(RegHive.User, TestPath, "V", v);
        r.Read(RegHive.User, TestPath, "V").ShouldBe(v);
    }

    [Fact]
    public void Registry_user_hive_writes_under_HKU_sid_not_HKCU()
    {
        Gate.Vm();
        new RegistryAccess(Me).Write(RegHive.User, TestPath, "Where", new RegistryValue(RegKind.DWord, 1u));
        using var k = Registry.Users.OpenSubKey($@"{Sid}\{TestPath}");
        k.ShouldNotBeNull();
        k.GetValue("Where").ShouldBe(1);
    }

    [Fact]
    public void Registry_read_missing_key_returns_null()
    {
        Gate.Vm();
        new RegistryAccess(Me).Read(RegHive.User, TestPath + @"\Nope", "V").ShouldBeNull();
    }

    [Fact]
    public void Registry_delete_missing_is_noop()
    {
        Gate.Vm();
        Should.NotThrow(() => new RegistryAccess(Me).Delete(RegHive.User, TestPath + @"\Nope", "V"));
    }

    [Fact]
    public void Registry_user_hive_without_user_throws()
    {
        Gate.Vm();
        Should.Throw<InvalidOperationException>(() => new RegistryAccess(null).Read(RegHive.User, TestPath, "V"));
    }
}

public class ServiceAccessTests
{
    [Fact]
    public void Service_read_start_type_of_known_service()
    {
        Gate.Vm();
        new ServiceAccess().GetStartType("Spooler").ShouldNotBeNull();
    }

    [Fact]
    public void Service_missing_returns_null()
    {
        Gate.Vm();
        new ServiceAccess().GetStartType("ApexRigDoesNotExist").ShouldBeNull();
    }

    /// <summary>Uses a harmless, normally idle service that exists on this PC (Fax is optional and often absent).</summary>
    [Fact]
    public void Service_set_and_restore_start_type()
    {
        Gate.VmAdmin();
        var s = new ServiceAccess();
        var name = new[] { "RetailDemo", "MapsBroker", "Fax" }.FirstOrDefault(n => s.GetStartType(n) is not null);
        Assert.SkipWhen(name is null, "None of the candidate test services exist on this PC.");
        var original = s.GetStartType(name!)!.Value;
        try
        {
            s.SetStartType(name!, ServiceStart.Disabled);
            s.GetStartType(name!).ShouldBe(ServiceStart.Disabled);
            s.SetStartType(name!, ServiceStart.AutomaticDelayed);
            s.GetStartType(name!).ShouldBe(ServiceStart.AutomaticDelayed);
        }
        finally { s.SetStartType(name!, original); }
        s.GetStartType(name!).ShouldBe(original);
    }

    /// <summary>bthserv has running dependents on most PCs; the VM round-trip showed Stop threw ERROR_DEPENDENT_SERVICES_RUNNING.</summary>
    [Fact]
    public void Stop_of_service_with_running_dependents_does_not_throw()
    {
        Gate.VmAdmin();
        var s = new ServiceAccess();
        Assert.SkipWhen(s.GetStartType("bthserv") is null, "No Bluetooth Support Service on this PC.");
        s.Start("bthserv"); // make sure it's running (its audio/LE dependents usually are too)
        Should.NotThrow(() => s.Stop("bthserv"));
        s.Start("bthserv");
    }
}

public sealed class ScheduledTaskAccessTests : IDisposable
{
    private const string TaskName = "ApexRig-Integration-Test";
    private const string TaskPath = @"\" + TaskName;

    public void Dispose()
    {
        if (Gate.IsVm && Gate.IsAdmin) TestTasks.Delete(TaskName);
    }

    [Fact]
    public void Task_missing_returns_null()
    {
        Gate.Vm();
        new ScheduledTaskAccess().IsEnabled(@"\ApexRig\DoesNotExist").ShouldBeNull();
    }

    [Fact]
    public void Task_enable_disable_roundtrip_on_test_task()
    {
        Gate.VmAdmin();
        TestTasks.Create(TaskName);
        var t = new ScheduledTaskAccess();
        t.IsEnabled(TaskPath).ShouldBe(true);
        t.SetEnabled(TaskPath, false);
        t.IsEnabled(TaskPath).ShouldBe(false);
        t.SetEnabled(TaskPath, true);
        t.IsEnabled(TaskPath).ShouldBe(true);
    }
}

internal static class TestTasks
{
    private const string Xml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Settings><Enabled>true</Enabled></Settings>
          <Actions><Exec><Command>cmd.exe</Command><Arguments>/c exit 0</Arguments></Exec></Actions>
        </Task>
        """;

    public static void Create(string name)
    {
        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        svc.Connect();
        svc.GetFolder(@"\").RegisterTask(name, Xml, 6 /* CREATE_OR_UPDATE */, null, null, 3 /* INTERACTIVE_TOKEN */, null);
    }

    public static void Delete(string name)
    {
        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        svc.Connect();
        // The dynamic COM binder surfaces "not found" as FileNotFoundException, not COMException.
        try { svc.GetFolder(@"\").DeleteTask(name, 0); } catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) { }
    }
}
