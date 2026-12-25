package com.jgsteam.parrotboost.apps

import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.os.Build
import android.os.Process
import android.provider.Settings
import android.provider.Telephony
import android.telecom.TelecomManager

object CoreAppSafetyShield {

    val CRITICAL_EXACT_PACKAGES: Set<String> = setOf(
        "android",
        "com.android.systemui",
        "com.android.settings",
        "com.android.settings.intelligence",
        "com.android.shell",
        "com.android.keychain",
        "com.android.packageinstaller",
        "com.google.android.packageinstaller",
        "com.samsung.android.packageinstaller",
        "com.miui.packageinstaller",
        "com.android.permissioncontroller",
        "com.google.android.permissioncontroller",
        "com.samsung.android.permissioncontroller",
        "com.android.providers.settings",
        "com.android.providers.downloads",
        "com.android.providers.media",
        "com.android.providers.media.module",
        "com.google.android.providers.media.module",
        "com.android.providers.contacts",
        "com.android.providers.calendar",
        "com.android.providers.blockednumber",
        "com.android.providers.userdictionary",
        "com.android.externalstorage",
        "com.android.documentsui",
        "com.google.android.documentsui",
        "com.android.webview",
        "com.google.android.webview",
        "com.android.bluetooth",
        "com.google.android.bluetooth",
        "com.android.nfc",
        "com.android.se",
        "com.android.vpndialogs",
        "com.android.inputdevices",
        "com.android.certinstaller",
        "com.android.location.fused",
        "com.android.emergency",
        "com.android.credentialmanager",
        "com.google.android.credentialmanager",
        "com.android.intentresolver",
        "com.android.deskclock",
        "com.google.android.deskclock",
        "com.sec.android.app.clockpackage",
        "com.android.camera",
        "com.android.camera2",
        "com.google.android.GoogleCamera",
        "com.sec.android.app.camera",
        "com.miui.camera",
        "com.android.phone",
        "com.android.server.telecom",
        "com.android.providers.telephony",
        "com.android.mms.service",
        "com.android.calllogbackup",
        "com.android.stk",
        "com.android.dialer",
        "com.google.android.dialer",
        "com.samsung.android.dialer",
        "com.samsung.android.incallui",
        "com.samsung.android.messaging",
        "com.google.android.apps.messaging",
        "com.android.contacts",
        "com.google.android.contacts",
        "com.samsung.android.app.contacts",
        "com.android.vending",
        "com.google.android.gms",
        "com.google.android.gsf",
        "com.google.android.gsf.login",
        "com.google.android.ims",
        "com.google.android.tts",
        "com.google.android.ext.services",
        "com.google.android.ext.shared",
        "com.google.android.onetimeinitializer",
        "com.google.android.partnersetup",
        "com.google.android.configupdater",
        "com.sec.android.app.launcher",
        "com.sec.android.emergencylauncher",
        "com.samsung.android.biometrics.app.setting",
        "com.samsung.android.knox.containercore",
        "com.samsung.android.MtpApplication",
        "com.samsung.android.communicationservice",
        "com.samsung.android.SettingsReceiver",
        "com.samsung.android.app.telephonyui",
        "com.samsung.android.app.aodservice",
        "com.miui.home",
        "com.miui.core",
        "com.miui.rom",
        "com.miui.system",
        "com.miui.powerkeeper",
        "com.miui.securitycenter",
        "com.miui.securitycore",
        "com.lbe.security.miui",
        "com.xiaomi.xmsf",
        "com.xiaomi.finddevice",
        "com.oppo.launcher",
        "com.coloros.safecenter",
        "com.coloros.phonemanager",
        "com.huawei.android.launcher",
        "com.huawei.systemmanager",
        "com.google.android.apps.nexuslauncher",
        "com.motorola.launcher3",
        "com.google.android.inputmethod.latin",
        "com.samsung.android.honeyboard",
        "com.sec.android.inputmethod",
        "com.jgsteam.parrotboost",
        "com.jgsteam.parrotboost.debug"
    )

    val OEM_THROTTLE_AND_BLOAT_PACKAGES: Set<String> = setOf(
        "com.android.vending",
        "com.android.providers.downloads",
        "com.android.providers.downloads.ui",
        "com.google.android.apps.maps",
        "com.google.android.googlequicksearchbox",
        "com.google.android.videos",
        "com.google.android.apps.tachyon",
        "com.google.android.apps.youtube.music",
        "com.google.android.apps.docs",
        "com.google.android.apps.photos",
        "com.samsung.android.game.gos",
        "com.samsung.android.game.gametools",
        "com.samsung.android.game.gamehome",
        "com.samsung.android.lool",
        "com.sec.android.sdhms",
        "com.sec.android.app.samsungapps",
        "com.samsung.android.app.spage",
        "com.samsung.android.bixby.agent",
        "com.samsung.android.bixby.wakeup",
        "com.samsung.android.bixby.service",
        "com.samsung.android.visionintelligence",
        "com.samsung.android.rubin.app",
        "com.samsung.android.scloud",
        "com.samsung.android.voc",
        "com.samsung.android.aremoji",
        "com.samsung.android.arzone",
        "com.samsung.android.mdx",
        "com.samsung.android.mdx.kit",
        "com.samsung.android.mdx.quickboard",
        "com.samsung.android.beaconmanager",
        "com.samsung.android.ipsgeofence",
        "com.samsung.android.kidsinstaller",
        "com.samsung.android.mateagent",
        "com.samsung.android.oneconnect",
        "com.sec.android.app.shealth",
        "com.samsung.android.tvplus",
        "com.samsung.android.samsungpass",
        "com.samsung.android.samsungpassautofill",
        "com.samsung.android.app.tips",
        "com.samsung.android.app.watchmanager",
        "com.samsung.android.app.watchmanagerstub",
        "com.samsung.android.forest",
        "com.samsung.android.fmm",
        "com.sec.spp.push",
        "com.osp.app.signin",
        "com.hiya.star",
        "com.facebook.services",
        "com.facebook.system",
        "com.facebook.appmanager",
        "com.microsoft.appmanager",
        "com.microsoft.skydrive",
        "de.axelspringer.yana.zeropage",
        "flipboard.boxer.app",
        "com.netflix.partner.activation",
        "com.miui.msa.global",
        "com.miui.msa",
        "com.miui.analytics",
        "com.xiaomi.joyose",
        "com.xiaomi.mipicks",
        "com.xiaomi.glgm",
        "com.miui.yellowpage",
        "com.miui.bugreport",
        "com.huawei.appmarket",
        "com.huawei.himovie",
        "com.huawei.hicloud",
        "com.huawei.bd",
        "com.huawei.hiview",
        "com.huawei.gamebox",
        "com.huawei.phoneservice",
        "com.huawei.tips",
        "com.sonymobile.entrance",
        "com.sonyericsson.trackid",
        "com.sonymobile.lifelog",
        "com.sonymobile.support",
        "com.sonymobile.xperiatransfermobile",
        "com.lge.lgworld",
        "com.lge.updatecenter",
        "com.lge.lifetracker",
        "com.lge.qhelp",
        "com.lge.SpringCleaning",
        "com.lge.BNR",
        "com.heytap.market",
        "com.heytap.browser",
        "com.coloros.gamespace",
        "com.vivo.appstore",
        "com.NearMe.gamecenter"
    )

    private val SAMSUNG_AND_OEM_BLOAT_PREFIXES: List<String> = listOf(
        "com.samsung.android.game.",
        "com.samsung.android.bixby.",
        "com.samsung.android.aremoji",
        "com.samsung.android.arzone",
        "com.samsung.android.mdx",
        "com.samsung.android.rubin",
        "com.samsung.android.smartmirroring",
        "com.samsung.android.stickercenter",
        "com.samsung.android.app.spage",
        "com.samsung.android.app.reminder",
        "com.samsung.android.app.routines",
        "com.samsung.android.app.dressroom",
        "com.samsung.android.app.omcagent",
        "com.samsung.android.app.WatchManager",
        "com.aura.oobe.",
        "com.facebook.appmanager",
        "com.facebook.services",
        "com.facebook.system",
        "com.microsoft.appmanager"
    )

    val CRITICAL_PREFIXES: List<String> = listOf(
        "com.android.internal.",
        "com.android.server.",
        "com.android.providers.telephony",
        "com.android.providers.settings",
        "com.android.providers.contacts",
        "com.android.providers.media",
        "com.android.networkstack",
        "com.google.android.networkstack",
        "com.android.wifi",
        "com.google.android.wifi",
        "com.android.connectivity",
        "com.google.android.connectivity",
        "com.google.android.modulemetadata",
        "com.google.android.captiveportallogin",
        "com.google.android.cellbroadcast",
        "com.android.cellbroadcast",
        "com.android.ims",
        "com.android.carrier",
        "com.google.android.carrier",
        "com.qualcomm.qti.telephony",
        "com.qualcomm.qcrilmsgtunnel",
        "com.qualcomm.qti.ims",
        "com.sec.ims",
        "com.sec.epdg",
        "com.sec.phone",
        "com.sec.modem",
        "com.sec.unifiedwfc",
        "com.sec.android.provider.",
        "com.samsung.android.provider.",
        "com.samsung.android.providers.",
        "com.samsung.android.settings",
        "com.samsung.android.ims",
        "com.samsung.android.knox",
        "com.samsung.android.biometrics",
        "com.samsung.android.wifi",
        "com.samsung.android.networkstack",
        "com.samsung.android.accessibility",
        "com.samsung.android.wallpaper",
        "com.sec.android.wallpapercropper",
        "com.samsung.android.app.telephonyui",
        "com.mediatek.telephony",
        "com.mediatek.ims",
        "org.codeaurora.ims"
    )

    fun isSamsungDevice(): Boolean {
        return Build.MANUFACTURER.equals("samsung", ignoreCase = true) ||
            Build.BRAND.equals("samsung", ignoreCase = true)
    }

    fun isOemBloatCandidate(packageName: String): Boolean {
        if (packageName in CRITICAL_EXACT_PACKAGES) return false
        if (packageName in OEM_THROTTLE_AND_BLOAT_PACKAGES) return true
        return SAMSUNG_AND_OEM_BLOAT_PREFIXES.any { packageName.startsWith(it, ignoreCase = true) }
    }

    fun isProtectedCorePackage(packageName: String, dynamicProtected: Set<String> = emptySet()): Boolean {
        val pkg = packageName.trim()
        if (pkg.isEmpty()) return true
        if (pkg in CRITICAL_EXACT_PACKAGES) return true
        if (pkg in dynamicProtected) return true
        if (CRITICAL_PREFIXES.any { pkg.startsWith(it) }) return true
        if (pkg.endsWith(".overlay") || pkg.contains(".auto_generated_rro")) return true
        if (pkg.startsWith("com.monotype.android.font.")) return true
        return false
    }

    fun isProtectedForBackgroundKill(packageName: String, dynamicProtected: Set<String> = emptySet()): Boolean {
        val pkg = packageName.trim()
        if (pkg.isEmpty()) return true
        if (pkg in OEM_THROTTLE_AND_BLOAT_PACKAGES) return false
        if (SAMSUNG_AND_OEM_BLOAT_PREFIXES.any { pkg.startsWith(it, ignoreCase = true) }) return false
        return isProtectedCorePackage(pkg, dynamicProtected)
    }

    private fun isSamsungAggressiveTarget(app: ApplicationInfo, pm: PackageManager): Boolean {
        if (!isSamsungDevice()) return false
        val pkg = app.packageName
        if (pkg.startsWith("com.facebook.") ||
            pkg.startsWith("com.microsoft.") ||
            pkg.startsWith("com.aura.") ||
            pkg.startsWith("com.osp.") ||
            pkg.startsWith("com.hiya.") ||
            pkg.startsWith("de.axelspringer.") ||
            pkg.startsWith("flipboard.")
        ) {
            return true
        }
        if (pkg.startsWith("com.samsung.") || pkg.startsWith("com.sec.")) {
            if (isOemBloatCandidate(pkg)) return true
            if (hasAnyLauncherActivity(pm, pkg)) return true
            if ((app.flags and ApplicationInfo.FLAG_UPDATED_SYSTEM_APP) != 0) return true
        }
        return false
    }

    fun isProtectedAppInfo(
        app: ApplicationInfo,
        pm: PackageManager,
        dynamicProtected: Set<String>
    ): Boolean {
        if (app.uid < Process.FIRST_APPLICATION_UID) return true
        if ((app.flags and ApplicationInfo.FLAG_PERSISTENT) != 0) return true
        val pkg = app.packageName
        if (isProtectedCorePackage(pkg, dynamicProtected)) return true
        if (isOemBloatCandidate(pkg) || isSamsungAggressiveTarget(app, pm)) return false
        val isSystem = (app.flags and ApplicationInfo.FLAG_SYSTEM) != 0
        val isUpdatedSystem = (app.flags and ApplicationInfo.FLAG_UPDATED_SYSTEM_APP) != 0
        val launcherExists = hasAnyLauncherActivity(pm, pkg)
        if (isSystem && !isUpdatedSystem && !launcherExists) {
            return true
        }
        return false
    }

    private fun hasAnyLauncherActivity(pm: PackageManager, pkg: String): Boolean {
        if (pm.getLaunchIntentForPackage(pkg) != null) return true
        return try {
            val intent = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER).setPackage(pkg)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                pm.queryIntentActivities(
                    intent,
                    PackageManager.ResolveInfoFlags.of(PackageManager.MATCH_DISABLED_COMPONENTS.toLong())
                ).isNotEmpty()
            } else {
                @Suppress("DEPRECATION")
                pm.queryIntentActivities(intent, PackageManager.MATCH_DISABLED_COMPONENTS).isNotEmpty()
            }
        } catch (_: Throwable) {
            false
        }
    }

    fun isControllableActiveApp(
        app: ApplicationInfo,
        pm: PackageManager,
        dynamicProtected: Set<String>,
        systemBlockedStop: Set<String>,
        selfPackage: String
    ): Boolean {
        if (!app.enabled) return false
        val pkg = app.packageName
        if (pkg == selfPackage) return true
        if ((app.flags and ApplicationInfo.FLAG_STOPPED) != 0) return false
        val isSystem = (app.flags and ApplicationInfo.FLAG_SYSTEM) != 0
        if (isSystem && pkg in systemBlockedStop) return false
        if (isProtectedAppInfo(app, pm, dynamicProtected)) return false
        return true
    }

    fun resolveDynamicProtectedPackages(context: Context): Set<String> {
        val result = mutableSetOf<String>()
        result.add(context.packageName)

        try {
            val homeIntent = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME)
            val resolved = context.packageManager.resolveActivity(homeIntent, PackageManager.MATCH_DEFAULT_ONLY)
            resolved?.activityInfo?.packageName?.let { result.add(it) }
        } catch (_: Throwable) {
        }

        try {
            val tm = context.getSystemService(Context.TELECOM_SERVICE) as? TelecomManager
            tm?.defaultDialerPackage?.let { result.add(it) }
        } catch (_: Throwable) {
        }

        try {
            Telephony.Sms.getDefaultSmsPackage(context)?.let { result.add(it) }
        } catch (_: Throwable) {
        }

        try {
            val ime = Settings.Secure.getString(context.contentResolver, Settings.Secure.DEFAULT_INPUT_METHOD)
            if (!ime.isNullOrBlank() && ime.contains("/")) {
                result.add(ime.substringBefore("/"))
            }
        } catch (_: Throwable) {
        }

        return result
    }
}
