# ParrotBoost Installer Exit Codes

**Installer:** `ParrotBoost-Setup-x64.exe` (Inno Setup, ParrotBoost v3.0.4 Stable)  
**Silent Install Switches:** `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`

If `ParrotBoost-Setup-x64.exe` exits with a non-zero return code, check the code below to diagnose the cause:

| Exit Code | Meaning | Resolution |
| :---: | :--- | :--- |
| **`0`** | Installation completed successfully. | No action required. |
| **`1`** | Setup failed to initialize. | Re-download the installer, run as Administrator, and check temporary folder permissions (`%TEMP%`). |
| **`2`** | Cancelled by user before installation started. | Re-run the installer and proceed through the wizard. |
| **`3`** | Fatal error preparing the next installation phase. | Free up system memory/resources, close conflicting apps, and retry. |
| **`4`** | Fatal error during file installation (e.g. disk full or file locked). | Ensure enough free disk space on the target drive, close running ParrotBoost processes, and retry. |
| **`5`** | Cancelled or aborted by user during installation. | Re-run the installer and allow installation to complete. |
| **`6`** | Setup process terminated externally. | Check security software / process interference and re-run as Administrator. |
| **`7`** | Preparing to Install checks determined Setup cannot proceed. | Close running ParrotBoost instances or pending system installers and retry. |
| **`8`** | System restart required before Setup can continue/complete. | Reboot Windows and run the installer again. |
