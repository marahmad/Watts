# Watts ⚡ (v2.1.0 — Silicon RAPL, Smart Plug & Analytics Edition)

A high-precision Windows 10/11 hardware power telemetry, per-app wattage, and electricity bill analytics application, built with WinUI 3 Fluent Design, Mica/Acrylic backdrops, zero-admin kernel energy metering, and adaptive signal processing.

[![GitHub Release](https://img.shields.io/badge/Release-v2.1.0-00D4AA?style=flat-square)](https://github.com/marahmad/Watts/releases/latest)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square)](https://github.com/marahmad/Watts/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg?style=flat-square)](LICENSE)

---

## 📥 Download Latest Release (`v2.1.0`)

Download the latest release directly from [**GitHub Releases**](https://github.com/marahmad/Watts/releases/latest):

| Distribution | Artifact | Notes |
| :--- | :--- | :--- |
| **Windows x64 Installer** *(Recommended)* | [**`Watts-v2.1.0-Setup-win-x64.exe`**](https://github.com/marahmad/Watts/releases/download/v2.1.0/Watts-v2.1.0-Setup-win-x64.exe) | Single-file self-contained **Inno Setup 6** installer (Start Menu & optional Desktop shortcuts + standard Windows uninstaller; recommended for most users). |
| **Portable ZIP** | [**`Watts-v2.1.0-win-x64-portable.zip`**](https://github.com/marahmad/Watts/releases/download/v2.1.0/Watts-v2.1.0-win-x64-portable.zip) | Self-contained portable archive — extract the **entire folder** (keeping companion DLLs, `resources.pri`, and `Assets\` together), then run **`Watts.exe`**; zero `.NET 9` or Windows App Runtime installation required. |

- **Zero-Admin Default Operation:** Runs out of the box without Administrator rights using HVCI-safe Windows Kernel `pWh` silicon RAPL energy meters, vendor GPU board shunts (`NVML` / `ADL` / `IGCL`), laptop battery gas-gauge shunts, and local LAN smart plugs.
- **Optional Elevated Desktop Sensors:** Right-click → **Run as administrator** if you want Ring-0 motherboard SuperIO fan speeds and temperature sensors unlocked on desktop PCs.

> [!NOTE]
> **Windows SmartScreen & SHA-256 Verification**
>
> Watts binaries are open-source and built reproducibly in GitHub Actions without a paid Authenticode certificate, so Windows may display a **Windows Defender SmartScreen** prompt (*Windows protected your PC*) on first launch. Verify the download against the `.sha256` checksum file published alongside each [GitHub Release](https://github.com/marahmad/Watts/releases/latest), then click **More info** → **Run anyway**:
>
> ```powershell
> Get-FileHash .\Watts-v2.1.0-Setup-win-x64.exe -Algorithm SHA256
> Get-FileHash .\Watts-v2.1.0-win-x64-portable.zip -Algorithm SHA256
> ```
>
> Compare the printed `Hash` (case-insensitive) with [`Watts-v2.1.0-Setup-win-x64.exe.sha256`](https://github.com/marahmad/Watts/releases/download/v2.1.0/Watts-v2.1.0-Setup-win-x64.exe.sha256) or [`Watts-v2.1.0-win-x64-portable.zip.sha256`](https://github.com/marahmad/Watts/releases/download/v2.1.0/Watts-v2.1.0-win-x64-portable.zip.sha256).

---

## 📸 Screenshots

### Dashboard (Dark Theme)
![Watts Dashboard — Dark Theme](docs/screenshots/dashboard_dark.png)
*Main telemetry dashboard in Dark theme with live wall wattage, hardware rail breakdown, session tracking, and rolling power/network history.*

### Dashboard (Light Theme)
![Watts Dashboard — Light Theme](docs/screenshots/dashboard_light.png)
*Main telemetry dashboard in Light theme with Fluent Design styling.*

### Energy & Cost Analytics
![Watts Energy & Cost Analytics](docs/screenshots/analytics.png)
*Dedicated Energy & Cost Analytics view showing stacked `CPU / GPU / System & AC Loss` breakdowns, tariff impact, and top cost-driving applications.*

### 2-Point Wall-Meter Calibration Wizard
![Watts 2-Point Calibration Wizard](docs/screenshots/calibration.png)
*Built-in 2-point idle/load calibration dialog solving exact `Scale × Offset` correction factors against a physical wall power meter or smart plug.*

### Always-on-Top Mini Overlay
![Watts Always-on-Top Mini Overlay](docs/screenshots/mini_overlay.png)
*Compact always-on-top `Watts Mini` overlay displaying live CPU, RAM, GPU, Wall Power, and network velocity.*

---

## 🌟 Key Capabilities

- **Hardware-Grade Power & Cost Analytics (Dashboard & Analytics)**:
  - **Zero-Admin Silicon RAPL Telemetry**: Queries 64-bit picowatt-hour (`pWh`) hardware energy accumulators via Windows Kernel Energy Metering (`\Energy Meter(...)`) alongside vendor board shunts (`NVML` / `ADL` / `IGCL`).
  - **Non-Linear 80 PLUS PSU & Laptop AC Brick Curves**: Models continuous load-dependent AC/DC efficiency ($\eta(L)$) for **80+ Titanium through White** PSUs, OR switches plugged-in notebooks automatically to a **Laptop GaN/AC Brick curve (`65W–300W`)** plus live **`ChargeRateMilliwatts`** battery charging power.
  - **USB-HID Digital PSU & LAN Wi-Fi Smart Plug Ground Truth**: Supports native USB-HID digital PSUs (`Corsair`, `NZXT`, `USB UPS`) as well as local LAN smart plugs (**Shelly Gen2/Gen1**, **Tasmota**, **TP-Link Kasa**, **Home Assistant / HTTP JSON**) with **2-point automatic Scale × Offset self-calibration**.
  - **Motherboard VRM Loss & Cubic Fan-Law Physics**: Models `12V → Vcore` MOSFET buck-converter losses ($\eta_{\text{VRM}}$) and $\text{RPM}^3$ cooling fan motor curves with live SuperIO speed sensors.
  - **Real Utility Billing Engine**: Combines **Daily Active Usage Hours (`0.5h–24h`)**, **Usage-Window Peak Overlap (`ActiveUsageStartHour` / SQLite Auto pattern)**, **Time-of-Use Peak/Off-Peak windows**, **Monthly Progressive kWh Slabs**, and **Utility Tax/Surcharge %** with tick-by-tick session cost integration.
  - **Dedicated Energy & Cost Analytics View**: Displays hourly/daily stacked rail breakdowns (`CPU / GPU / System & AC Loss`), peak tariff shares, CSV exports, and **Top Cost-Driving Applications** backed by SQLite `AppEnergyHistory`.
  - **High Idle Power Waste Alert**: Detects sustained elevated idle wattage (`<15%` CPU/GPU) and identifies the top background power consumer.

- **Per-App GPU + CPU + Disk Attribution (`Processes`)**:
  - Parses Windows `pid_*` `GPU Engine` performance counters weighted by engine class (`3D`/`Compute`, `Video`, `Copy`), fusing GPU board watts alongside CPU and disk I/O in `Est. Power` + live `GPU %` columns.

- **Hybrid Dual-GPU & Laptop Battery Protection**:
  - Aggregates secondary discrete GPU rails without double-counting integrated SoC graphics under RAPL, and automatically throttles discrete GPU sensor polling when a laptop runs idle on battery (`D3cold` sleep guard).

---

## 🚀 Building, Testing & Packaging

**Prerequisites:** Windows 10 (1809+) or Windows 11 (`x64`), **.NET 9 SDK** (`net9.0-windows10.0.26100.0`), and optionally **Inno Setup 6** (`iscc.exe`, e.g. `choco install innosetup`) when building the setup installer.

```powershell
# Run the automated unit & integration test suite
dotnet test tests/Watts.Tests/Watts.Tests.csproj -c Release

# Build self-contained release + portable ZIP bundle & SHA-256 in dist\
powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1

# Build both portable ZIP and Inno Setup 6 installer (.exe) + SHA-256 files in dist\
powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1 -BuildInstaller
```

`scripts/package-release.ps1` publishes a self-contained `win-x64` build to `publish\win-x64\`, strips `*.pdb` symbols, includes `README.md`, `LICENSE`, and `THIRD_PARTY_NOTICES.md`, packages `dist\Watts-v2.1.0-win-x64-portable.zip` (plus `.sha256`), and when `-BuildInstaller` is passed, compiles [`installer/Watts.iss`](installer/Watts.iss) into `dist\Watts-v2.1.0-Setup-win-x64.exe` (plus `.sha256`).

---

## 📚 Documentation, Support & License

- **Telemetry & Physics Reference:** See [docs/DATA_SOURCES.md](docs/DATA_SOURCES.md) for Windows EMI/PDH/NVML/ADL/IGCL sensor mechanisms, accuracy margins, Kalman filtering, and billing math derivations.
- **Releases & Bug Reports:** Download updates at [GitHub Releases](https://github.com/marahmad/Watts/releases/latest) or report issues on [GitHub Issues](https://github.com/marahmad/Watts/issues).
- **Licensing:** Released under the [MIT License](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for open-source dependency notices.
- **Credits:** Made by Wrenone.
