using System.Reflection;

namespace ApexRig.App;

/// <summary>The running build's version, from the assembly's informational version ("0.4.0" or "0.4.0+commit").</summary>
public static class AppInfo
{
    private static readonly string Informational =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public static string Version => VersionOf(Informational);
    public static string? Commit => CommitOf(Informational);
    public static string DisplayText => Format(Informational);

    internal static string VersionOf(string informational) => informational.Split('+')[0];

    internal static string? CommitOf(string informational) =>
        informational.Split('+') is [_, var hash, ..] && hash.Length > 0 ? hash[..Math.Min(7, hash.Length)] : null;

    internal static string Format(string informational) =>
        CommitOf(informational) is { } c ? $"Version {VersionOf(informational)} ({c})" : $"Version {VersionOf(informational)}";
}
