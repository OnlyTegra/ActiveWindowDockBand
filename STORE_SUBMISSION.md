# Microsoft Store Submission Guide (Partner Center)

`ActiveWindowDockBand` is packaged as a clean, Store-ready MSIX extension (`AppListEntry="none"`, complete `scale-100`/`scale-200` + unplated assets, theme-aware Dock icons, zero test or dev artifacts inside the package).

## 1. Replace Reserved Identity Values

Before building the `.msixupload` / `.msix` package for Partner Center, reserve your app name in **Microsoft Partner Center → Apps and games → Product identity**, then update these two values in [`ActiveWindowDockBand/Package.appxmanifest`](ActiveWindowDockBand/Package.appxmanifest):

```xml
<Identity
  Name="YOUR_PARTNER_CENTER_PACKAGE_IDENTITY_NAME"
  Publisher="CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX"
  Version="1.0.0.0" />
```

Also verify `<PublisherDisplayName>` under `<Properties>` matches your Partner Center publisher display name.

## 2. `runFullTrust` Restricted Capability Justification

In **Partner Center → Submission → Properties / Notes for certification**, include the following justification for `rescap:Capability Name="runFullTrust"`:

> **Why `runFullTrust` is required:**
> ActiveWindowDockBand is an out-of-process extension for **Microsoft PowerToys Command Palette (`com.microsoft.commandpalette`)**. Per the official PowerToys Command Palette extension model, extensions run as full-trust out-of-process COM servers (`-RegisterProcessAsComServer`) and require Win32 APIs (`SetWinEventHook`, `GetForegroundWindow`, `GetWindowText`, `QueryFullProcessImageName`, `WM_GETICON`, `ExtractIconEx`) to observe the active foreground window title and icon in real time.
>
> The extension does not request administrator elevation, makes no network requests, collects no telemetry, and stores only local user preferences (`settings.json`). Because it lives inside PowerToys Command Palette Dock, `AppListEntry="none"` is intentionally set so it does not create a standalone Start Menu entry.

## 3. Build the Store Package

```powershell
# Build Release MSIX for Store upload (x64 + ARM64 bundle)
dotnet build ActiveWindowDockBand\ActiveWindowDockBand.csproj `
    -c Release `
    -p:Platform=x64 `
    -p:GenerateAppxPackageOnBuild=true `
    -p:UapAppxPackageBuildMode=StoreUpload `
    -p:AppxBundle=Always `
    -p:AppxBundlePlatforms="x64|arm64"
```

> Note: Microsoft Store automatically signs Store packages during ingestion — do **not** commit `.pfx` certificates into Git.
