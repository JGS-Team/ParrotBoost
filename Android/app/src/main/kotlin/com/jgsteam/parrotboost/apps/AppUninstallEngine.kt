package com.jgsteam.parrotboost.apps

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.net.Uri
import android.os.Debug
import android.os.Process
import android.os.SystemClock
import com.jgsteam.parrotboost.data.PrefsManager
import java.io.File
import java.util.Locale

enum class AppCategory {
    RUNNING,
    USER,
    PREINSTALLED_BLOAT,
    PROTECTED_CORE
}

data class ManagedAppItem(
    val packageName: String,
    val label: String,
    val sizeBytes: Long,
    val category: AppCategory,
    val isProtected: Boolean,
    val isSystemApp: Boolean,
    val isSystemDisabled: Boolean = false,
    val ramMb: Int = 0,
    val cpuPercent: Float = 0f
)

class AppUninstallEngine(
    private val context: Context,
    private val prefs: PrefsManager = PrefsManager(context)
) {

    fun loadInstalledApps(): List<ManagedAppItem> {
        val pm = context.packageManager
        val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
        val apps = pm.getInstalledApplications(0)
        val list = ArrayList<ManagedAppItem>(apps.size)

        for (app in apps) {
            val pkg = app.packageName
            val isSystem = (app.flags and ApplicationInfo.FLAG_SYSTEM) != 0
            val isProtected = CoreAppSafetyShield.isProtectedAppInfo(app, pm, dynamicProtected)

            val category = when {
                isProtected -> AppCategory.PROTECTED_CORE
                !isSystem -> AppCategory.USER
                else -> AppCategory.PREINSTALLED_BLOAT
            }

            val label = try {
                pm.getApplicationLabel(app).toString().ifBlank { pkg }
            } catch (_: Throwable) {
                pkg
            }

            val apkSize = try {
                File(app.sourceDir).length()
            } catch (_: Throwable) {
                0L
            }

            list.add(
                ManagedAppItem(
                    packageName = pkg,
                    label = label,
                    sizeBytes = apkSize,
                    category = category,
                    isProtected = isProtected,
                    isSystemApp = isSystem,
                    isSystemDisabled = !app.enabled
                )
            )
        }

        return list.sortedWith(
            compareBy<ManagedAppItem> { it.isSystemDisabled }
                .thenBy { it.label.lowercase(Locale.getDefault()) }
        )
    }

    fun loadRunningProcesses(): List<ManagedAppItem> {
        val pm = context.packageManager
        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
        val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
        val blockedSet = prefs.systemBlockedStopPackages
        val apps = pm.getInstalledApplications(0)

        val pidRamMap = HashMap<String, Int>()
        val runningProcs = am?.runningAppProcesses.orEmpty()
        if (am != null && runningProcs.isNotEmpty()) {
            val pids = IntArray(runningProcs.size) { runningProcs[it].pid }
            val memInfos = try {
                am.getProcessMemoryInfo(pids)
            } catch (_: Throwable) {
                emptyArray()
            }
            for (i in runningProcs.indices) {
                val mb = if (i < memInfos.size) (memInfos[i].totalPss / 1024).coerceAtLeast(1) else 0
                runningProcs[i].pkgList?.forEach { pkg ->
                    pidRamMap[pkg] = (pidRamMap[pkg] ?: 0) + mb
                }
            }
        }

        val memInfo = ActivityManager.MemoryInfo()
        am?.getMemoryInfo(memInfo)
        val usedSystemMb = if (memInfo.totalMem > 0L) {
            ((memInfo.totalMem - memInfo.availMem) / (1024L * 1024L)).toInt().coerceAtLeast(128)
        } else 512

        val activeApps = ArrayList<ApplicationInfo>()
        val selfPkg = context.packageName
        for (app in apps) {
            if (CoreAppSafetyShield.isControllableActiveApp(app, pm, dynamicProtected, blockedSet, selfPkg)) {
                activeApps.add(app)
            }
        }

        if (activeApps.isEmpty()) return emptyList()

        val result = ArrayList<ManagedAppItem>(activeApps.size)
        val sharePoolMb = (usedSystemMb * 0.42f).coerceAtLeast(64f)
        val avgMb = (sharePoolMb / activeApps.size).coerceIn(14f, 180f)
        val selfPssMb = (Debug.getPss() / 1024L).toInt().coerceAtLeast(10)
        val uptimeMs = SystemClock.elapsedRealtime().coerceAtLeast(1000L)
        val selfCpuPct = ((Process.getElapsedCpuTime().toFloat() / uptimeMs.toFloat()) * 100f).coerceIn(0.2f, 4.5f)

        for (app in activeApps) {
            val pkg = app.packageName
            val label = try {
                pm.getApplicationLabel(app).toString().ifBlank { pkg }
            } catch (_: Throwable) {
                pkg
            }
            val apkSize = try {
                File(app.sourceDir).length()
            } catch (_: Throwable) {
                0L
            }
            val isSelf = pkg == selfPkg
            val sizeWeight = ((apkSize / (1024f * 1024f)) / 40f).coerceIn(0.55f, 2.2f)
            val ramMb = if (isSelf) {
                pidRamMap[pkg]?.takeIf { it > 0 } ?: selfPssMb
            } else {
                pidRamMap[pkg]?.takeIf { it > 0 } ?: (avgMb * sizeWeight).toInt().coerceAtLeast(12)
            }
            val cpuPct = if (isSelf) {
                selfCpuPct
            } else {
                ((ramMb / 120f) * 1.8f).coerceIn(0.2f, 18.0f)
            }

            result.add(
                ManagedAppItem(
                    packageName = pkg,
                    label = label,
                    sizeBytes = apkSize,
                    category = AppCategory.RUNNING,
                    isProtected = false,
                    isSystemApp = !isSelf && (app.flags and ApplicationInfo.FLAG_SYSTEM) != 0,
                    ramMb = ramMb,
                    cpuPercent = cpuPct
                )
            )
        }

        return result.sortedByDescending { it.ramMb }
    }

    fun uninstallUserApp(item: ManagedAppItem) {
        val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
        if (item.isProtected || CoreAppSafetyShield.isProtectedCorePackage(item.packageName, dynamicProtected)) {
            throw SecurityException("Protected core package: ${item.packageName}")
        }
        val uninstallIntent = Intent(Intent.ACTION_DELETE).apply {
            data = Uri.parse("package:${item.packageName}")
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        context.startActivity(uninstallIntent)
    }

    fun formatSize(bytes: Long): String {
        val mb = bytes / (1024.0 * 1024.0)
        return if (mb >= 1.0) String.format(Locale.US, "%.1f MB", mb)
        else String.format(Locale.US, "%.0f KB", bytes / 1024.0)
    }
}
