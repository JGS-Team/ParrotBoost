# ParrotBoost Installer & Package Exit Codes

**Version:** `ParrotBoost v3.1.5 Stable` (`3.1.5.0`, x64)  
**Publisher:** JGS-Team

---

## 1. Standalone Windows Installer (`ParrotBoost-Setup-x64.exe`)

**Packager:** Inno Setup (`x64`)  
**Silent Install Switches:**
```powershell
.\ParrotBoost-Setup-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

If `ParrotBoost-Setup-x64.exe` exits with a non-zero return code, check the table below to diagnose the cause:

| Exit Code | Meaning | Resolution |
| :---: | :--- | :--- |
| **`0`** | Installation completed successfully. | No action required. |
| **`1`** | Setup failed to initialize. | Re-download the installer, run as Administrator, and verify `%TEMP%` folder permissions. |
| **`2`** | Cancelled by user before installation started. | Re-run the installer and proceed through the wizard. |
| **`3`** | Fatal error preparing the next installation phase. | Free up system memory/resources, close conflicting installers, and retry. |
| **`4`** | Fatal error during file installation (e.g., disk full or file locked). | Ensure sufficient free disk space on the system drive, close running `ParrotBoost.exe` instances, and retry. |
| **`5`** | Cancelled or aborted by user during installation. | Re-run the installer and allow installation to finish. |
| **`6`** | Setup process terminated externally. | Check security software / process interference and re-run as Administrator. |
| **`7`** | Preparing to Install checks determined Setup cannot proceed. | Close running ParrotBoost instances or pending Windows installers and retry. |
| **`8`** | System restart required before Setup can continue/complete. | Reboot Windows and run the installer again. |

---

## 2. Microsoft Store / MSIX Edition (`ParrotBoost_3.1.5.0_x64.msix`)

- **Microsoft Store Listing:** `https://apps.microsoft.com/detail/9P2QGC36Q9MN` (`ms-windows-store://pdp/?productid=9P2QGC36Q9MN`)
- **Package Identity:** `JGS-Team.ParrotBoost` (`Version="3.1.5.0"`, `ProcessorArchitecture="x64"`)
- **Update Channel:** Updates are managed exclusively via Microsoft Store (GitHub `.exe` updater is automatically disabled when running inside an MSIX package identity).

---

## 3. CLI Self-Diagnostics Exit Codes (`ParrotBoost.exe --self-diagnostics`)

| Exit Code | Meaning |
| :---: | :--- |
| **`0`** | All internal non-destructive verification checks passed (`ProductionVerificationSuite`). |
| **`1`** | One or more verification assertions failed (details written to `%LocalAppData%\ParrotBoost\logs\parrotboost.log`). |
