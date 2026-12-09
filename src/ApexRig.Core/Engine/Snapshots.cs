using System.Text.Json;
using System.Text.Json.Serialization;
using ApexRig.Core.Catalog;

namespace ApexRig.Core.Engine;

public enum ActionState { Applied, NotApplied, TargetMissing }

/// <summary>The original state of one action's target, captured before it is changed.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(RegistrySnapshot), "reg")]
[JsonDerivedType(typeof(ServiceSnapshot), "svc")]
[JsonDerivedType(typeof(TaskSnapshot), "task")]
[JsonDerivedType(typeof(PowerSnapshot), "power")]
[JsonDerivedType(typeof(NvidiaSnapshot), "nvidia")]
[JsonDerivedType(typeof(AmdFeatureSnapshot), "amdFeature")]
[JsonDerivedType(typeof(AmdProfileCreateSnapshot), "amdCreate")]
[JsonDerivedType(typeof(AmdPropertySnapshot), "amdProp")]
[JsonDerivedType(typeof(IntelFeatureSnapshot), "intelFeature")]
[JsonDerivedType(typeof(IntelAppEntrySnapshot), "intelEntry")]
[JsonDerivedType(typeof(IntelPerAppSwitchSnapshot), "intelSwitch")]
public abstract record ActionSnapshot;

public sealed record RegistrySnapshot(RegHive Hive, string Path, string Name, RegistryValue? Original) : ActionSnapshot;
public sealed record ServiceSnapshot(string ServiceName, ServiceStart Original) : ActionSnapshot;
public sealed record TaskSnapshot(string TaskPath, bool OriginalEnabled) : ActionSnapshot;
/// <summary>Records the concrete plan, so a revert hits the plan that was changed even if another plan is active later.</summary>
public sealed record PowerSnapshot(Guid Scheme, Guid Subgroup, Guid Setting, uint Ac, uint Dc) : ActionSnapshot;

public static class SnapshotJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions { WriteIndented = false };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new RegistryValueConverter());
        return o;
    }
}

/// <summary>Writes {"kind":..,"data":..} and reads data back as the CLR type the kind requires.</summary>
public sealed class RegistryValueConverter : JsonConverter<RegistryValue>
{
    public override RegistryValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var kind = Enum.Parse<RegKind>(root.GetProperty("kind").GetString()!);
        var data = root.GetProperty("data");
        object value = kind switch
        {
            RegKind.String or RegKind.ExpandString => data.GetString()!,
            RegKind.DWord => data.GetUInt32(),
            RegKind.QWord => data.GetUInt64(),
            RegKind.Binary => data.GetBytesFromBase64(),
            RegKind.MultiString => data.EnumerateArray().Select(e => e.GetString()!).ToArray(),
            _ => throw new JsonException($"unknown registry kind {kind}"),
        };
        return new RegistryValue(kind, value);
    }

    public override void Write(Utf8JsonWriter writer, RegistryValue value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", value.Kind.ToString());
        writer.WritePropertyName("data");
        switch (value.Data)
        {
            case string s: writer.WriteStringValue(s); break;
            case uint u: writer.WriteNumberValue(u); break;
            case ulong l: writer.WriteNumberValue(l); break;
            case byte[] b: writer.WriteBase64StringValue(b); break;
            case string[] arr:
                writer.WriteStartArray();
                foreach (var x in arr) writer.WriteStringValue(x);
                writer.WriteEndArray();
                break;
            default: throw new JsonException($"unsupported registry data {value.Data.GetType()}");
        }
        writer.WriteEndObject();
    }
}

/// <summary>OriginalValue null = the profile did not set this value; restoring deletes it so the driver default applies.</summary>
public sealed record NvidiaSnapshot(string Profile, uint SettingId, uint? OriginalValue) : ActionSnapshot;

/// <summary>Every supported feature of the changed feature's linked group, as it was before.</summary>
public sealed record AmdFeatureSnapshot(IReadOnlyList<Platform.AmdFeatureState> Group) : ActionSnapshot;

/// <summary>Existed false: ApexRig created the profile, so revert deletes it.</summary>
public sealed record AmdProfileCreateSnapshot(string Profile, bool Existed) : ActionSnapshot;

/// <summary>Original null: the property wasn't set, so revert removes it.</summary>
public sealed record AmdPropertySnapshot(string Profile, string Property, string? Original) : ActionSnapshot;

public sealed record IntelFeatureValue(Platform.IntelFeature Feature, int Value);

/// <summary>The changed feature first, then each supported feature it conflicts with, at the same scope (App null = global).</summary>
public sealed record IntelFeatureSnapshot(string? App, IReadOnlyList<IntelFeatureValue> Group) : ActionSnapshot;

/// <summary>Existed false: ApexRig created the program's entry, so revert removes it if IGCL can.</summary>
public sealed record IntelAppEntrySnapshot(string App, bool Existed) : ActionSnapshot;

/// <summary>WasOn false: ApexRig turned the per-app switch on, so revert turns it off.</summary>
public sealed record IntelPerAppSwitchSnapshot(bool WasOn) : ActionSnapshot;
