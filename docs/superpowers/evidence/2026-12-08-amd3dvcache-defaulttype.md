# Evidence: `amd3dvcache\Preferences\DefaultType` (for owner approval)

**Question:** which value of `HKLM\SYSTEM\CurrentControlSet\Services\amd3dvcache\Preferences\DefaultType` (REG_DWORD)
makes AMD's 3D V-Cache driver prefer the cache CCD on dual-CCD Ryzen X3D processors, and which prefers the frequency
CCD?

**Answer proposed for the tweak:** `1` = prefer the cache CCD, `0` = prefer the frequency CCD.

**Nobody on the project has an X3D processor, so this is untested on real hardware.** AMD doesn't document this
value. The tweak `amd.x3d.prefer-cache-cores` ships only if the owner approves this evidence; otherwise its commit is
reverted before merge.

## Sources (read 2026-12-08)

### 1. cocafe/vcache-tray (C, 44 stars, last push 2024-01-30), https://github.com/cocafe/vcache-tray

A tray utility that writes `DefaultType`. Its author describes the key as AMD's own interface:

> "I found that AMD put a registry interface `HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\amd3dvcache\Preferences`
> to allow change things on the fly. It will take a **while**, like, up to several minutes to take effect without
> restarting the 3dvcache service." (readme.md)

`src/registry.h`:

```c
#define REG_KEY_PREFERENCES     L"SYSTEM\\CurrentControlSet\\Services\\amd3dvcache\\Preferences"
#define REG_VAL_DEFAULT_TYPE    L"DefaultType"
enum {
        PREFER_FREQ = 0,
        PREFER_CACHE,
        NUM_PREFER_OPTS,
```

`src/registry.c` writes that enum value as a REG_DWORD to `DefaultType`
(`RegSetValueEx(key_prefer, REG_VAL_DEFAULT_TYPE, 0, REG_DWORD, ...)`), and `src/main.c` labels it
`[PREFER_CACHE] = "cache", [PREFER_FREQ] = "freq"`. So in this tool **0 = frequency, 1 = cache**.

The readme also says the BIOS option `CPPC Dynamic Preferred Cores` (AMD CBS/SMU) must be `Auto` or `Driver` for the
driver to have control, and it warns against forcing a service restart:

> "`Restart Service on Apply` is NOT recommended, just wait for 3dvcache polling the registry changes"

Coldblackice/AMD-X3D-Vcache-tray is a fork with the same source tree, so it's not an independent second source.

### 2. DarthAffe/AMD3DConfigurator (C#, 2 stars, last push 2023-03-31), https://github.com/DarthAffe/AMD3DConfigurator

This tool writes **per-application** entries under `...\amd3dvcache\Preferences\App\<name>`, value `Type`, not
`DefaultType`. `Model/CoreType.cs`:

```csharp
public enum CoreType { NonCache = 0, Cache = 1, }
```

It's independent of source 1 and uses the same encoding (0 = non-cache/frequency, 1 = cache) for the per-app value
under the same key. That supports the encoding, but it isn't the same value. It restarts `amd3dvcacheSvc` after
writing.

### 3. Background

- Linux's `amd_x3d_vcache` driver (kernel 6.13+) exposes the same choice as `frequency` / `cache`, and Phoronix
  reports `frequency` as the default on a 9950X3D. Whether the Windows driver's default is also frequency (0) isn't
  confirmed.

## Where the sources disagree or fall short

- Neither source is AMD's, and no published measurement on Windows was found.
- Only source 1 writes `DefaultType` itself; source 2 corroborates the encoding through the per-app `Type` value.
- The driver's own default value on Windows isn't confirmed. The tweak's "not applied" default is set to `0`
  (frequency), matching Linux's default. Revert restores whatever value was there before applying, from History.
- How the change takes effect: source 1 says the driver polls the key ("up to several minutes"); source 2 restarts the
  service. The tweak says a restart is needed, which is always enough.

## What ships if approved

`amd.x3d.prefer-cache-cores` (AMD CPU, advanced, evidence `reported`, dual-CCD X3D only): `DefaultType = 1`,
default `0`, restart required. The V-Cache driver check's fix text mentions it.
