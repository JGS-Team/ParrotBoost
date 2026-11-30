# Privacy Policy

**Product:** ParrotBoost (`v3.0.4 Stable`)  
**Publisher / Data Controller:** JGS-Team  
**Repository & Support:** [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost)  
**Effective Date:** November 23, 2026

This Privacy Policy explains how **JGS-Team** handles information when you install, configure, or use **ParrotBoost** (including the desktop application, installer, and associated documentation). ParrotBoost is engineered on a **local-first, zero-telemetry** principle: we do not collect, sell, rent, track, or store your personal data.

---

## 1. Information We Do Not Collect

ParrotBoost contains **no** developer-operated analytics servers, behavioral tracking, crash-upload services, advertising SDKs, telemetry beacons, or user accounts.

Specifically, **JGS-Team does not collect or receive**:
- Your name, email address, account credentials, or contact details;
- Device identifiers, hardware serial numbers, MAC addresses, or Windows product keys;
- Hardware telemetry metrics, sensor temperatures, CPU/GPU/RAM usage history, or installed device/process lists;
- Browsing history, cleaned file names, system configuration backups, or usage statistics.

All hardware monitoring, performance diagnostics, and optimization workflows execute **strictly locally** on your Windows device.

---

## 2. Information Processed & Stored Locally on Your Device

To display live metrics and operate safely and reversibly, ParrotBoost reads and stores technical data **solely on your local machine**:

### A. Real-Time Hardware & System Diagnostics (In-Memory Only)
When running, ParrotBoost reads CPU model, clock frequencies, core/thread topology, temperatures, GPU/iGPU usage and VRAM percentage, installed GPU driver versions, memory consumption, disk capacity labels, Plug and Play (PnP) device health, active processes (for ProBalance / working-set management), power plan status, and system idle/fullscreen state via native Win32 APIs, WMI, and LibreHardwareMonitor. This data remains in volatile memory (RAM) and is discarded when the application closes.

### B. Configuration & Reversible Baseline Files
ParrotBoost stores configuration and backup files inside `Source\` next to the executable (or in `%LocalAppData%\ParrotBoost\Source\` if the install directory is read-only):
- `default_settings.json` — default factory preset template;
- `settings.json` & `settings.json.bak` — your selected preferences (theme, language, optimization toggles, power plan GUIDs, and original Windows service/registry baseline states saved before applying Boost so **Slow Down** and **Restore Factory Defaults** can restore them).

### C. Local Diagnostic Logs
Operational events and local errors are logged exclusively on your device at:
- `%LocalAppData%\ParrotBoost\logs\parrotboost.log` (and up to 2 rotated archive files, max 5 MB each);
- `%LocalAppData%\ParrotBoost\logs\internal-nlog.txt`.

Logs are never uploaded automatically. They are only shared if you manually attach or paste them into a support request (e.g., a GitHub Issue).

### D. Windows Registry & System Configuration State
Depending on the options you enable, ParrotBoost writes strictly local state to Windows:
- `HKEY_CURRENT_USER\Software\JGS\ParrotBoost` (`Enabled` DWORD flag tracking Boost active status);
- Optional Task Scheduler entry `ParrotBoostStartup` (only when *Launch at Windows startup* is enabled);
- Optional power plans ("Turbo Parrot") and Windows privacy, AI policy, service, or performance settings explicitly enabled by you.

---

## 3. Outbound Network Requests & Third-Party Endpoints

ParrotBoost connects to the internet **only** for two read-only version-checking features (and to download an update installer if you click **Update Now**):

| Purpose | Destination Endpoints | Data Sent in Request | User Control |
| :--- | :--- | :--- | :--- |
| **Application Update Check** | `https://api.github.com/repos/JGS-Team/ParrotBoost/releases/latest` (and `https://github.com/JGS-Team/ParrotBoost/releases` to download `ParrotBoost-Setup-x64.exe` when triggered) | Standard HTTP headers (`User-Agent: ParrotBoost/3.0.4`, `Accept: application/vnd.github.v3+json`) and your public IP address (required by TCP/IP/HTTPS). | Toggle *Check for updates on startup* off in **Settings → General**. Downloads require clicking **Update Now**. |
| **NVIDIA GPU Driver Check** *(only if NVIDIA GPU detected)* | `https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php` | Generic product/family/OS lookup IDs (`psid`, `pfid`, `osID`), WHQL/DCH query flags, and standard browser-like HTTP headers. No hardware serials or user IDs. | Read-only check; driver installers are never auto-downloaded. Clicking the link opens NVIDIA's site in your default browser. |
| **AMD GPU Driver Check** *(only if AMD GPU detected)* | `https://raw.githubusercontent.com/GPUOpen-Drivers/amd-vulkan-versions/master/amdversions.xml` and `https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-LATEST.html` | Standard HTTP GET headers and your public IP address. | Same as above. |
| **Intel GPU Driver Check** *(only if Intel GPU detected)* | `https://dsadata.intel.com/data/en` and Intel Arc/Iris Windows driver pages on `https://www.intel.com/` | Standard HTTP GET headers and your public IP address. | Same as above. |

### Browser Links Opened Only on Click
Links in the footer (`github.com/JGS-Team`, `github.com/JGS-Team/ParrotBoost`), the **Help** tab (`github.com/JGS-Team/ParrotBoost/issues`), or the GPU driver notification (opening your vendor's official driver page or local vendor app) are launched in your default web browser **only** when you explicitly click them.

### Third-Party Privacy Policies
When ParrotBoost queries public release feeds, or when you open external links or submit a public issue, those independent providers process network metadata (such as your IP address and HTTP headers) under their own privacy policies:
- **GitHub:** [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-privacy-statement)
- **NVIDIA:** [NVIDIA Privacy Policy](https://www.nvidia.com/en-us/about-nvidia/privacy-policy/)
- **AMD:** [AMD Privacy Notice](https://www.amd.com/en/legal/privacy.html)
- **Intel:** [Intel Privacy Notice](https://www.intel.com/content/www/us/en/privacy/intel-privacy-notice.html)

---

## 4. Windows Privacy Controls & System Cleanup Tools

- **Windows Privacy & AI Policies:** ParrotBoost offers toggles to locally configure Windows telemetry, Advertising ID, Activity History, Location permissions, Feedback frequency, Copilot, Recall, ClickToDo, Generative Search AI, App AI features, and Edge AI policies in your Windows Registry. These changes affect Windows features locally and do not transmit data to JGS-Team.
- **System Cleanup:** When you click **Clean Now**, ParrotBoost permanently deletes local files **only** from categories you select (e.g., Temp folders, Windows Update cache, Stale Prefetch >14 days, Recycle Bin, Browser caches, Thumbnails, Windows Error Reporting dumps, or Setup logs). Cleared files are never inspected for content or uploaded.

---

## 5. Administrator Privileges

ParrotBoost requests Windows Administrator elevation (`requireAdministrator`) strictly to perform local kernel, timer (`NtSetTimerResolution`), standby RAM purge (`SeProfileSingleProcessPrivilege`), power scheme, Windows service, scheduled task, `bcdedit`, and `HKLM` Registry operations requested by you. Elevated privileges are never used to collect or exfiltrate personal data.

---

## 6. Data Retention, Deletion & Your Privacy Rights

Because **JGS-Team** collects no personal data, maintains no cloud databases, and **never sells or shares personal information** (including within the meaning of the **GDPR** in the EU/EEA/UK and the **CCPA/CPRA** in California):

- **Access, Portability & Erasure (Local Data):** All data created by ParrotBoost lives on your computer and is under your full control. You can:
  1. Revert applied system tweaks anytime via **Slow Down** or **Restore Factory Defaults**;
  2. Disable startup update checks or Windows startup launch in **Settings → General**;
  3. Uninstall ParrotBoost via Windows **Installed Apps** (the uninstaller removes the application folder, `ParrotBoostStartup` scheduled task, and app-folder logs);
  4. Manually delete `%LocalAppData%\ParrotBoost\` (and `Source\settings.json*` in portable folders) to erase all remaining logs and settings files.
- **Public GitHub Submissions:** If you voluntarily post bug reports, system screenshots, or logs on GitHub Issues, that content becomes publicly visible on GitHub and is governed by GitHub's data retention and deletion controls.

---

## 7. Children's Privacy

ParrotBoost is a general-purpose PC system utility and is not directed to children under the age of 13 (or the applicable age of digital consent in your jurisdiction). We do not knowingly collect personal information from children.

---

## 8. Changes to This Privacy Policy

We may update this Privacy Policy from time to time to reflect changes in ParrotBoost features or applicable legal requirements. Updates will be published in the official repository (`PRIVACY_POLICY.md`) with a revised Effective Date.

---

## 9. Contact

If you have questions about this Privacy Policy or ParrotBoost's data practices, please contact **JGS-Team** via:
- **GitHub Issues:** [https://github.com/JGS-Team/ParrotBoost/issues](https://github.com/JGS-Team/ParrotBoost/issues)
- **Project Repository:** [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost)
