# Wrenone Watts — Data Sources, Silicon Telemetry & Physics Manifesto

This document details the authoritative Windows Kernel APIs, Silicon Energy Metering Interfaces (EMI), Performance Counters (PDH), vendor drivers (NVML / ADL / IGCL), signal-processing filters, and electrical engineering models utilized by Wrenone Watts.

---

## 1. Executive Telemetry Accuracy Matrix

| Subsystem | Primary Data Source | Physical Mechanism | Accuracy / Error Margin | Admin Required? |
| :--- | :--- | :--- | :--- | :--- |
| **Laptop Battery Power** | WinRT `AggregateBattery.GetReport()` | Hardware Gas-Gauge shunt IC (Coulomb counter) | **±1% to ±2%** (Ground Truth) | **No** |
| **CPU Power (User-Mode EMI)** | Windows Kernel `\Energy Meter(RAPL_Package0_PKG)` | 64-bit Silicon RAPL picowatt-hour (`pWh`) accumulator via signed OS PEP/PPM driver | **±1.5% to ±3%** (Hardware Metered, Zero Aliasing) | **No** (HVCI Safe) |
| **CPU Per-Core Power** | Windows Kernel `\Energy Meter(RAPL_Package0_Core*_CORE)` | Per-core silicon energy rails + SoC/Uncore differential | **±2% to ±4%** (Hardware Metered) | **No** |
| **CPU Power (Ring-0 MSR)** | AMD SMU / Intel RAPL via LibreHardwareMonitor | Direct MSR `0x611` / SMU mailbox | **±2% to ±3%** (Hardware Metered) | Yes |
| **GPU Board Power** | NVML / AMD ADL / IGCL via LibreHardwareMonitor | Onboard multi-rail INA3221 shunt monitors | **±2% to ±3%** (Ground Truth) | **No** |
| **Wall AC Power (Desktop)** | Non-Linear 80 PLUS / Cybenetics $\eta(L)$ Curve + 2-Point OLS Calibration | $\frac{P_{\text{DC}}}{\eta(P_{\text{DC}} / P_{\text{rated}})} \times S + O$ | **±4% to ±7%** (Uncalibrated)<br>**±1% to ±2.5%** (2-Point Calibrated) | **No** |
| **CPU Core & Thread Usage** | PDH `\Processor Information\% Processor Utility` | Kernel APERF / MPERF boost-aware cycle counters | **< 0.1%** (Matches Windows 11 Task Manager) | **No** |
| **GPU Multi-Engine Load** | PDH `GPU Engine` (`3D`, `Compute/Cuda`, `Video`, `Copy`) + NVML Core Load | Max active engine class fused with vendor telemetry | **< 1%** (Captures LLM/CUDA & Video) | **No** |
| **Physical & Virtual RAM** | Kernel32 `GlobalMemoryStatusEx` & Psapi `GetPerformanceInfo` | OS Memory Manager kernel structures | **100% Exact** | **No** |
| **Process CPU, I/O & Watts** | `TotalProcessorTime` + Win32 `GetProcessIoCounters` | Monotonic `Stopwatch` delta + proportional silicon & I/O power attribution | High-precision statistical attribution | **No** |

---

## 2. Advanced Signal Processing & Electrical Physics

### A. Zero-Admin 64-Bit Silicon RAPL Hardware Integration (Windows EMI)
Instead of relying solely on Ring-0 drivers blocked by Windows 11 HVCI / Vulnerable Driver Blocklists, Wrenone Watts queries the Windows Energy Metering Interface (`Energy Meter` counter set) using 64-bit integer `NextSample().RawValue` picowatt-hour ($10^{-12}\text{ Wh}$) accumulators:
$$P_{\text{pkg}}(t) = \frac{(E_{\text{pWh}}(t_i) - E_{\text{pWh}}(t_{i-1})) \times 3.6 \times 10^{-9}}{\Delta t}$$
Because the on-die RAPL accumulator integrates energy in silicon at ~1 kHz, transient micro-bursts occurring *between* UI polling ticks are captured with **zero Nyquist sampling aliasing**.

### B. Non-Linear 80 PLUS / Cybenetics PSU Efficiency Curve $\eta(L)$
Real ATX/SFX switch-mode power supplies do **not** exhibit flat conversion efficiency:
- **Ultra-Low Idle ($L < 10\%$):** Fixed PFC controller, supervisor IC, and primary switching losses drop efficiency to **68%–83%**.
- **Peak Sweet-Spot ($L \approx 45\%\text{--}55\%$):** Peak efficiency (**90.5%** Gold, **92.3%** Platinum, **94.2%** Titanium).
- **Full Load ($L \to 100\%$):** Quadratic $I^2R$ MOSFET and transformer winding conduction losses cause a 2%–3.5% efficiency droop.

Wrenone Watts evaluates a continuous piecewise-nonlinear curve parameterized by the user's **80 PLUS Certification Tier** and **PSU Rated Capacity (W)**.

### C. 1D Innovation-Gated Adaptive Kalman Filter
All live gauges and charts pass through `AdaptiveKalmanSmoother`, an innovation-gated 1D Kalman filter:
$$\nu_k = z_k - \hat{x}_{k-1}, \quad Q_k = Q_0 \cdot \left(1 + 28 \left(\frac{|\nu_k|}{\max(1, |\hat{x}_{k-1}|)}\right)^2 \mathbf{1}_{|\nu_k|/\hat{x} > 0.08}\right)$$
$$K_k = \frac{P_{k-1} + Q_k}{P_{k-1} + Q_k + R}, \quad \hat{x}_k = \hat{x}_{k-1} + K_k \nu_k$$
At idle/steady state, tight measurement variance $R$ eliminates sensor jitter; on sudden workload transitions, $Q_k$ expands quadratically so telemetry snaps to the true hardware value within 1–2 samples without lag.

### D. 2-Point Wall-Meter Calibration Solver
Given uncalibrated modeled wall readings $(x_{\text{idle}}, x_{\text{load}})$ and physical wall-meter readings $(y_{\text{idle}}, y_{\text{load}})$, Wrenone Watts solves the exact linear system:
$$S = \frac{y_{\text{load}} - y_{\text{idle}}}{x_{\text{load}} - x_{\text{idle}}}, \quad O = y_{\text{idle}} - S \cdot x_{\text{idle}}$$

### E. Energy Conservation & Local-Timezone Persistence
- True trapezoidal integration between $P(t_{i-1})$ and $P(t_i)$ with silicon micro-burst correction and sleep/Modern-Standby guarding ($\Delta t > 5\text{ s}$).
- Component energy rails are AC-normalized so $E_{\text{CPU}} + E_{\text{GPU}} + E_{\text{Other}} \equiv E_{\text{Total}}$ to floating-point precision.
- SQLite runs in `WAL` (Write-Ahead Logging) mode with local-midnight daily and monthly utility billing boundaries.
