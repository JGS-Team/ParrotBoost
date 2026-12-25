# Privacy Policy

**Products:** ParrotBoost (`v3.2.6 Stable` for Windows) & ParrotBoost Mobile (`com.jgsteam.parrotboost` for Android)  
**Publisher / Data Controller:** JGS-Team  
**Official Website:** [https://jgs-team.github.io/ParrotBoost/](https://jgs-team.github.io/ParrotBoost/)  
**Microsoft Store:** [https://apps.microsoft.com/detail/9P2QGC36Q9MN](https://apps.microsoft.com/detail/9P2QGC36Q9MN) (`Store ID: 9P2QGC36Q9MN`)  
**Repository & Support:** [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost)  
**Effective Date:** January 1, 2027

This Privacy Policy explains how **JGS-Team** handles information when you install or use **ParrotBoost** (Microsoft Store MSIX and standalone/Inno Setup editions) and **ParrotBoost Mobile** (Android / Google Play edition). Both apps are built on a **local-first, zero-telemetry** principle: we do not collect, sell, rent, track, or store your personal data.

---

## 1. Information We Do Not Collect

ParrotBoost and ParrotBoost Mobile contain **no** developer-operated analytics servers, behavioral tracking, crash-upload services, advertising SDKs, telemetry beacons, or user accounts.

Specifically, **JGS-Team does not collect or receive**:
- Your name, email address, account credentials, or contact details;
- Device identifiers, hardware serial numbers, IMEI, MAC addresses, or Windows product keys;
- Hardware telemetry metrics, sensor temperatures, CPU/GPU/iGPU/RAM usage history, benchmark scores, or installed device/app lists;
- Browsing history, cleaned file names, mobile ADB backup files, or usage statistics.

---

## 2. Desktop Data Processed & Stored Locally

- **Real-Time Telemetry:** CPU (Intel Core 2 Duo E8400+ and AMD) and GPU (NVIDIA GeForce GTS 450+, AMD Radeon, Intel) temperatures and usage are read locally via Win32 APIs, WMI, Performance Counters, NVML, NVAPI, AMD ADL, and LibreHardwareMonitor in RAM only.
- **Settings, Rollback & Benchmarks:** Stored locally in `settings.json`, `%LocalAppData%\ParrotBoost\backups\backup-state.json`, and `%LocalAppData%\ParrotBoost\backups\benchmark-history.json`.
- **ParrotBoost Link (USB ADB Sync):** When you enable ParrotBoost Link and connect your phone over USB, app names, icons, and optional `.apk` backups are transferred strictly over your local USB cable and stored locally in `MobileBackups\` next to `ParrotBoost.exe`.
- **Outbound Update/Driver Checks:** Read-only version checks go only to Microsoft Store (MSIX), GitHub Releases (Standalone, optional), or public NVIDIA/AMD/Intel driver feeds.

---

## 3. Android (ParrotBoost Mobile & Google Play) Data & Permissions

For complete Google Play Data Safety details, see [Android/GOOGLE_PLAY_PRIVACY_POLICY.md](Android/GOOGLE_PLAY_PRIVACY_POLICY.md).

- **No Data Collected or Shared:** ParrotBoost Mobile operates 100% offline on your Android device (with optional local USB connection to your own PC via ParrotBoost Link). Zero data is sent to JGS-Team or third parties.
- **Installed App List (`QUERY_ALL_PACKAGES`):** Used strictly on-device to display running/installed apps, protect core Android/Google services, and export local app icons for ParrotBoost Link over USB.
- **Accessibility Service (`BIND_ACCESSIBILITY_SERVICE`):** Used solely when explicitly enabled by you to automate Force Stop on background apps when tapping Boost. It never reads passwords, messages, or personal screen content.
- **Local Backups:** Saved locally on your phone in `Downloads/ParrotBoost_Backups/`.

---

## 4. Children's Privacy & Contact

ParrotBoost and ParrotBoost Mobile do not knowingly collect personal information from anyone, including children under 13.

Questions regarding this Privacy Policy can be directed to **JGS-Team** via:
- **GitHub Issues:** [https://github.com/JGS-Team/ParrotBoost/issues](https://github.com/JGS-Team/ParrotBoost/issues)
- **Project Repository:** [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost)
