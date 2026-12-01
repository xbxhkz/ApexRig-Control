using System.ComponentModel;
using System.Runtime.InteropServices;
using ApexRig.Core.Catalog;
using ApexRig.Core.Platform;
using ApexRig.Windows.Native;
using Microsoft.Win32;

namespace ApexRig.Windows;

/// <summary>
/// Reads start types from the service's registry key (Start + DelayedAutostart) and changes them through
/// the Service Control Manager so the SCM's in-memory state stays consistent.
/// </summary>
public sealed class ServiceAccess : IServiceAccess
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

    public ServiceStart? GetStartType(string name)
    {
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            .OpenSubKey($@"{ServicesKey}\{name}");
        if (key?.GetValue("Start") is not int start) return null;
        var delayed = key.GetValue("DelayedAutostart") is int d && d != 0;
        return start switch
        {
            0 => ServiceStart.Boot,
            1 => ServiceStart.System,
            2 => delayed ? ServiceStart.AutomaticDelayed : ServiceStart.Automatic,
            3 => ServiceStart.Manual,
            4 => ServiceStart.Disabled,
            _ => null,
        };
    }

    public void SetStartType(string name, ServiceStart start)
    {
        uint startType = start switch
        {
            ServiceStart.Boot => 0,
            ServiceStart.System => 1,
            ServiceStart.Automatic or ServiceStart.AutomaticDelayed => 2,
            ServiceStart.Manual => 3,
            _ => 4,
        };
        WithService(name, Advapi32.SERVICE_CHANGE_CONFIG, h =>
        {
            if (!Advapi32.ChangeServiceConfig(h, Advapi32.SERVICE_NO_CHANGE, startType, Advapi32.SERVICE_NO_CHANGE,
                    null, null, 0, null, null, null, null))
                throw Error(name, "change the startup type of");
            if (startType == 2)
            {
                var info = new Advapi32.SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = start == ServiceStart.AutomaticDelayed ? 1 : 0 };
                if (!Advapi32.ChangeServiceConfig2(h, Advapi32.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref info))
                    throw Error(name, "set delayed start for");
            }
        });
    }

    /// <summary>
    /// Best-effort stop. A service that other running services depend on, or that is busy starting/stopping,
    /// can't be stopped now; its new start type still takes effect at the next restart (tweaks that stop
    /// services declare restart: reboot), so that is not treated as a failure of the change.
    /// </summary>
    public void Stop(string name) => WithService(name, Advapi32.SERVICE_STOP | Advapi32.SERVICE_QUERY_STATUS, h =>
    {
        if (Advapi32.ControlService(h, Advapi32.SERVICE_CONTROL_STOP, out _)) return;
        var err = Marshal.GetLastPInvokeError();
        if (err is Advapi32.ERROR_SERVICE_NOT_ACTIVE or Advapi32.ERROR_DEPENDENT_SERVICES_RUNNING or Advapi32.ERROR_SERVICE_CANNOT_ACCEPT_CTRL)
            return;
        throw Error(name, "stop");
    });

    public void Start(string name) => WithService(name, Advapi32.SERVICE_START, h =>
    {
        if (!Advapi32.StartService(h, 0, 0) && Marshal.GetLastPInvokeError() != Advapi32.ERROR_SERVICE_ALREADY_RUNNING)
            throw Error(name, "start");
    });

    private static void WithService(string name, uint access, Action<nint> act)
    {
        var scm = Advapi32.OpenSCManager(null, null, Advapi32.SC_MANAGER_CONNECT);
        if (scm == 0) throw Error(name, "open the Service Control Manager for");
        try
        {
            var svc = Advapi32.OpenService(scm, name, access);
            if (svc == 0)
            {
                if (Marshal.GetLastPInvokeError() == Advapi32.ERROR_SERVICE_DOES_NOT_EXIST)
                    throw new Core.Engine.TargetMissingException(name);
                throw Error(name, "open");
            }
            try { act(svc); }
            finally { Advapi32.CloseServiceHandle(svc); }
        }
        finally { Advapi32.CloseServiceHandle(scm); }
    }

    private static Exception Error(string name, string verb)
    {
        var code = Marshal.GetLastPInvokeError();
        var inner = new Win32Exception(code);
        return code == 5
            ? new UnauthorizedAccessException($"Windows did not allow ApexRig to {verb} the '{name}' service (it is protected).", inner)
            : new InvalidOperationException($"Could not {verb} the '{name}' service: {inner.Message}", inner);
    }
}
