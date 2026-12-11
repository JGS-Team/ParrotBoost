# Privacy Policy

**Product:** ParrotBoost (`v3.1.5 Stable`)  
**Publisher / Data Controller:** JGS-Team  
**Official Website:** [https://jgs-team.github.io/ParrotBoost/](https://jgs-team.github.io/ParrotBoost/)  
**Microsoft Store:** [https://apps.microsoft.com/detail/9P2QGC36Q9MN](https://apps.microsoft.com/detail/9P2QGC36Q9MN) (`Store ID: 9P2QGC36Q9MN`)  
**Repository & Support:** [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost)  
**Effective Date:** December 6, 2026

This Privacy Policy explains how **JGS-Team** handles information when you install, configure, or use **ParrotBoost** (both the Microsoft Store MSIX edition and the standalone / Inno Setup desktop edition). ParrotBoost is engineered on a **local-first, zero-telemetry** principle: we do not collect, sell, rent, track, or store your personal data.

---

## 1. Information We Do Not Collect

ParrotBoost contains **no** developer-operated analytics servers, behavioral tracking, crash-upload services, advertising SDKs, telemetry beacons, or user accounts.

Specifically, **JGS-Team does not collect or receive**:
- Your name, email address, account credentials, or contact details;
- Device identifiers, hardware serial numbers, MAC addresses, or Windows product keys;
- Hardware telemetry metrics, sensor temperatures, CPU/GPU/iGPU/RAM usage history, benchmark scores, or installed device/process lists;
- Browsing history, cleaned file names, system configuration backups, or usage statistics.

All hardware monitoring, performance benchmarks, curated tweaks, system repair checks, and Boost workflows execute **strictly locally** on your Windows device.

---

## 2. Information Processed & Stored Locally on Your Device

To display live metrics, track local benchmark history, and guarantee safe one-click rollback, ParrotBoost reads and stores technical data **solely on your local machine**:

### A. Real-Time Hardware, Sensor & Repair Diagnostics (In-Memory Only)
When running, ParrotBoost reads CPU model, clock frequencies, core/thread topology, temperatures, discrete GPU and integrated GPU (iGPU) temperatures and utilization (`%`), installed GPU driver versions, RAM consumption, disk labels, network adapter state (e.g., active IPv6 / Wi-Fi / Ethernet presence for Smart Repair filtering), Plug and Play (PnP) device health, active processes (for ProBalance / working-set management), and power plan status via native Win32 APIs, WMI, Performance Counters, NVML, and LibreHardwareMonitor. This live state remains in volatile memory (RAM) and is discarded when the application closes.

### B. Configuration, Rollback & Local Benchmark Files
ParrotBoost stores local settings and state files on your PC:
- `Source\default_settings.json`, `settings.json`, and `settings.json.bak` (next to the executable, or inside `%LocalAppData%\ParrotBoost\Source\` when installed in a read-only/packaged folder such as `Program Files` or `WindowsApps`) stores theme, language, optimization toggles, power plan GUIDs, and Boost baseline snapshots so **Slow Down** and **Restore Factory Defaults** can revert changes;
- `%LocalAppData%\ParrotBoost\backups\backup-state.json` stores original registry values, service start types, and power settings prior to applying entries in the **Tweaks & Privacy** catalog so **Rollback All** can restore them;
- `%LocalAppData%\ParrotBoost\backups\benchmark-history.json` stores local scores from the **Benchmarks** tab (CPU, GPU, RAM, Disk, Smoothness). You can permanently erase this file at any time using the **Clear History** button inside the **Benchmarks** tab.

### C. Local Diagnostic Logs
Operational events and local errors are logged exclusively on your device at:
- `%LocalAppData%\ParrotBoost\logs\parrotboost.log` (and up to 2 rotated archive files, max 5 MB each);
- `%LocalAppData%\ParrotBoost\logs\internal-nlog.txt`.

Logs are never uploaded automatically. They are only shared if you manually attach or paste them into a support request (e.g., a GitHub Issue).

### D. Windows Registry & System Configuration State
Depending on the options you explicitly enable, ParrotBoost writes strictly local state to Windows:
- `HKEY_CURRENT_USER\Software\JGS\ParrotBoost` (`Enabled` DWORD flag tracking Boost active status);
- Optional Task Scheduler entry `ParrotBoostStartup` (only when *Launch at Windows startup* is enabled);
- Optional power plans ("Turbo Parrot") and Windows privacy, AI policy, GPU/input, network, or service settings explicitly toggled by you.

---

## 3. Outbound Network Requests & Third-Party Endpoints

ParrotBoost connects to external endpoints **only** for read-only version checks, varying by installation channel:

| Purpose | Edition / Applicability | Destination Endpoints | Data Sent in Request | User Control |
| :--- | :--- | :--- | :--- | :--- |
| **Application Updates (Microsoft Store MSIX)** | Microsoft Store edition (`JGS-Team.ParrotBoost`) | **None automatically.** GitHub update checks and `.exe` downloads are disabled in MSIX builds. Clicking manual update check opens the local `ms-windows-store://pdp/?productid=9P2QGC36Q9MN` URI. | Handled natively by the Windows Microsoft Store client under your OS settings. | Managed in the Microsoft Store app (*Library → Get updates*). |
| **Application Updates (Standalone / Setup `.exe`)** | Standalone & Inno Setup edition | `https://api.github.com/repos/JGS-Team/ParrotBoost/releases/latest` (and `https://github.com/JGS-Team/ParrotBoost/releases` only if you click **Update Now**) | Standard HTTP headers (`User-Agent: ParrotBoost/3.1.5`) and your public IP address (required by HTTPS). | Toggle *Check for updates on startup* off in **Settings → General**. |
| **NVIDIA GPU Driver Check** | Only if NVIDIA GPU detected | `https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php` | Generic product/family/OS lookup IDs (`psid`, `pfid`, `osID`) and WHQL/DCH query flags. No hardware serials or user IDs. | Read-only version lookup; drivers are never auto-downloaded. |
| **AMD GPU Driver Check** | Only if AMD GPU detected | `https://raw.githubusercontent.com/GPUOpen-Drivers/amd-vulkan-versions/master/amdversions.xml` and `https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-LATEST.html` | Standard HTTP GET headers and your public IP address. | Read-only version lookup; drivers are never auto-downloaded. |
| **Intel GPU Driver Check** | Only if Intel GPU detected | `https://dsadata.intel.com/data/en` and Intel Arc/Iris Windows driver pages on `https://www.intel.com/` | Standard HTTP GET headers and your public IP address. | Read-only version lookup; drivers are never auto-downloaded. |

### Third-Party Privacy Policies
When your PC connects to Microsoft Store, GitHub, or GPU vendor release feeds, those independent providers process standard network metadata under their own privacy policies:
- **Microsoft Store / Windows:** [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement)
- **GitHub:** [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-privacy-statement)
- **NVIDIA:** [NVIDIA Privacy Policy](https://www.nvidia.com/en-us/about-nvidia/privacy-policy/)
- **AMD:** [AMD Privacy Notice](https://www.amd.com/en/legal/privacy.html)
- **Intel:** [Intel Privacy Notice](https://www.intel.com/content/www/us/en/privacy/intel-privacy-notice.html)

---

## 4. Windows Privacy Controls & System Cleanup Tools

- **Windows Privacy & AI Policies:** ParrotBoost offers local toggles to configure Windows diagnostic telemetry, Advertising ID, Activity History, Location permissions, Feedback prompts, Copilot, Recall, ClickToDo, Search AI, and Edge AI policies in your Windows Registry. These changes act locally on Windows and never send data to JGS-Team.
- **System Cleanup:** When you run cleanup actions, ParrotBoost deletes local cached/temporary files **only** from categories you select (e.g., Temp folders, Shader cache, DNS resolver cache, Windows Update cache, Stale Prefetch, Recycle Bin, Browser caches, Thumbnails, or Error Reporting dumps). Files are never read for personal content or uploaded.

---

## 5. Administrator Privileges

ParrotBoost requests Windows Administrator elevation (`requireAdministrator` / `allowElevation`) strictly to execute local kernel timer (`NtSetTimerResolution`), standby RAM purge (`SeProfileSingleProcessPrivilege`), power scheme, hardware sensor, Windows service, scheduled task, `bcdedit`, and `HKLM` Registry operations requested by you.

---

## 6. Data Retention, Deletion & Your Privacy Rights

Because **JGS-Team** collects no personal data, maintains no cloud databases, and **never sells or shares personal information** (including under **GDPR** in the EU/EEA/UK and **CCPA/CPRA** in California), every file created by ParrotBoost resides on your computer under your control:
1. Revert applied optimizations anytime via **Slow Down**, **Rollback All**, or **Restore Factory Defaults**;
2. Clear saved benchmark runs anytime via **Clear History** in the **Benchmarks** tab;
3. Uninstall ParrotBoost via Windows **Installed Apps**;
4. Delete `%LocalAppData%\ParrotBoost\` to remove all remaining local backups, benchmark history, logs, and settings.

---

## 7. Children's Privacy & Policy Updates

ParrotBoost does not knowingly collect personal information from anyone, including children under 13. Any future updates to this Privacy Policy will be published in `PRIVACY_POLICY.md` in the official repository with a revised Effective Date.

---

## 8. Contact

Questions regarding this Privacy Policy can be directed to **JGS-Team** via:
- **GitHub Issues:** [https://github.com/JGS-Team/ParrotBoost/issues](https://github.com/JGS-Team/ParrotBoost/issues)
- **Project Repository:** [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost)
