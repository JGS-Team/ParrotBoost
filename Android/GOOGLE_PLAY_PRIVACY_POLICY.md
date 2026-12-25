# Privacy Policy for ParrotBoost Mobile (Google Play)

**Application:** ParrotBoost Mobile (`com.jgsteam.parrotboost`)  
**Developer / Publisher:** JGS-Team  
**Official Website:** [https://jgs-team.github.io/ParrotBoost/](https://jgs-team.github.io/ParrotBoost/)  
**Public Privacy URL:** [https://jgs-team.github.io/ParrotBoost/privacy-mobile.html](https://jgs-team.github.io/ParrotBoost/privacy-mobile.html)  
**Support & Issues:** [https://github.com/JGS-Team/ParrotBoost/issues](https://github.com/JGS-Team/ParrotBoost/issues)  
**Effective Date:** January 1, 2027

**ParrotBoost Mobile** is a lightweight device optimization and performance utility developed by **JGS-Team** for Android 7.0 and newer. We are committed to strict user privacy: **ParrotBoost Mobile does not collect, store on external servers, sell, or share any personal or device data.**

---

## 1. Google Play Data Safety Summary

- **Data Collected:** None. The app does not collect personal info, location, contacts, photos, financial info, app activity, or device identifiers.
- **Data Shared with Third Parties:** None. The app contains no advertising SDKs, no third-party analytics, and no crash-reporting trackers.
- **Internet / Cloud Storage:** ParrotBoost Mobile performs its optimization, RAM cleaning, hardware spec inspection, and backup operations locally on your device. No account or sign-in is required.

---

## 2. Permissions & Sensitive API Disclosures

ParrotBoost Mobile requests only the permissions required for its user-initiated features:

### A. Installed Applications (`QUERY_ALL_PACKAGES`)
- **Purpose:** Used strictly on-device to list installed user and system apps in the **Apps** tab, protect critical system/Google Play/telephony services from accidental termination or removal, and prepare the local app list and icons (`Downloads/ParrotBoost_Sync/pc_sync_bundle.json`) when you explicitly enable **ParrotBoost Link** for USB synchronization with your own PC.
- **Privacy Guarantee:** Your list of installed apps is never transmitted to JGS-Team or any external server.

### B. Accessibility Service (`BIND_ACCESSIBILITY_SERVICE`)
- **Purpose:** Used exclusively when you explicitly enable **Auto Force-Stop** in Settings -> Accessibility. It automates tapping the system "Force Stop" control for background apps when you tap **Boost** or **Force Stop All**, helping older and newer Android devices free RAM reliably.
- **Privacy Guarantee:** ParrotBoost Mobile does **not** use the Accessibility Service to read messages, passwords, keystrokes, screen content for analytics, or change settings without your action.

### C. Background Process & System Optimization Permissions
- `KILL_BACKGROUND_PROCESSES`, `ACCESS_NOTIFICATION_POLICY` (Game Focus Do Not Disturb), `WRITE_SETTINGS` / `WRITE_SYNC_SETTINGS`, `POST_NOTIFICATIONS` (persistent Performance Engine notification), `FOREGROUND_SERVICE_SPECIAL_USE`, `RECEIVE_BOOT_COMPLETED`, and `REQUEST_DELETE_PACKAGES` (standard Android uninstall prompt).
- All actions are initiated by the user and run strictly locally.

### D. Local Storage & Backups (`Downloads/ParrotBoost_Backups/`)
- When you create a backup or connect via **ParrotBoost Link** over USB, configuration snapshots (`JSON`) and optional `.apk` backups are stored locally in your device's `Downloads/ParrotBoost_Backups/` folder (and on your connected PC). You can delete these files anytime using your device's file manager.

---

## 3. Children's Privacy

ParrotBoost Mobile does not knowingly collect personal information from anyone, including children under 13.

---

## 4. Changes & Contact

Any updates to this Privacy Policy will be published with an updated Effective Date at [https://github.com/JGS-Team/ParrotBoost](https://github.com/JGS-Team/ParrotBoost).

If you have questions or privacy requests, contact **JGS-Team**:
- **GitHub Issues:** [https://github.com/JGS-Team/ParrotBoost/issues](https://github.com/JGS-Team/ParrotBoost/issues)
