package com.jgsteam.parrotboost.engine

import android.app.ActivityManager
import android.content.Context
import android.content.pm.ApplicationInfo
import android.graphics.Bitmap
import android.os.Looper
import com.jgsteam.parrotboost.MainActivity
import com.jgsteam.parrotboost.apps.CoreAppSafetyShield
import com.jgsteam.parrotboost.data.PrefsManager
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

enum class ToggleAppResult {
    SUCCESS,
    FALLBACK_FORCE_STOPPED,
    BLOCKED_BY_SYSTEM,
    NEEDS_PERMISSION
}

data class ForceStopResult(
    val stoppedCount: Int,
    val blockedPackages: List<String>,
    val needsAccessibilityPermission: Boolean
)

class ProcessKillerEngine(
    private val context: Context,
    private val prefs: PrefsManager
) {

    fun collectKillablePackages(respectTopThree: Boolean = false): List<String> {
        val pm = context.packageManager
        val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
        val blockedSet = prefs.systemBlockedStopPackages
        val installed = pm.getInstalledApplications(0)
        val selfPkg = context.packageName

        val keepTopThree = if (respectTopThree) {
            resolveKeepTopThreePackages(dynamicProtected)
        } else {
            emptySet()
        }

        val keep = buildSet {
            addAll(dynamicProtected)
            addAll(PrefsManager.PROTECTED_BACKGROUND_MEDIA)
            addAll(keepTopThree)
            add(selfPkg)
        }

        val candidates = LinkedHashSet<String>()

        for (app in installed) {
            val pkg = app.packageName
            if (pkg in keep) continue
            if (CoreAppSafetyShield.isControllableActiveApp(app, pm, dynamicProtected, blockedSet, selfPkg)) {
                candidates.add(pkg)
            }
        }

        return candidates.toList()
    }

    private fun resolveKeepTopThreePackages(dynamicProtected: Set<String>): Set<String> {
        val accRecent = prefs.recentUserApps.filter {
            !CoreAppSafetyShield.isProtectedCorePackage(it, dynamicProtected) && it != context.packageName
        }
        return capKeepPackages(accRecent, MAX_KEEP_BACKGROUND_APPS)
    }

    private suspend fun captureFrozenScreenOnMain(): Bitmap? {
        return if (Looper.myLooper() == Looper.getMainLooper()) {
            MainActivity.captureFrozenScreen()
        } else {
            withContext(Dispatchers.Main) {
                MainActivity.captureFrozenScreen()
            }
        }
    }

    suspend fun realForceStopPackages(
        packages: List<String>,
        allowSeamlessOverlay: Boolean = true
    ): ForceStopResult = withContext(Dispatchers.IO) {
        val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
        val safeTargets = packages.filter { pkg ->
            pkg != context.packageName && !CoreAppSafetyShield.isProtectedForBackgroundKill(pkg, dynamicProtected)
        }

        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
        am?.let { mgr ->
            for (pkg in safeTargets) {
                try {
                    mgr.killBackgroundProcesses(pkg)
                } catch (_: Throwable) {
                }
            }
            for (oemPkg in CoreAppSafetyShield.OEM_THROTTLE_AND_BLOAT_PACKAGES) {
                if (oemPkg != context.packageName) {
                    try {
                        mgr.killBackgroundProcesses(oemPkg)
                    } catch (_: Throwable) {
                    }
                }
            }
        }

        if (safeTargets.isEmpty()) {
            trimOwnMemoryCaches()
            return@withContext ForceStopResult(0, emptyList(), needsAccessibilityPermission = false)
        }

        if (RootShellHelper.tryRootForceStop(safeTargets)) {
            trimOwnMemoryCaches()
            return@withContext ForceStopResult(safeTargets.size, emptyList(), needsAccessibilityPermission = false)
        }

        if (!allowSeamlessOverlay) {
            trimOwnMemoryCaches()
            return@withContext ForceStopResult(safeTargets.size, emptyList(), needsAccessibilityPermission = false)
        }

        val svc = ForceStopAccessibilityService.instance
        if (svc == null) {
            return@withContext ForceStopResult(0, emptyList(), needsAccessibilityPermission = true)
        }

        prefs.autoForceStopEnabled = true
        val batch = safeTargets.take(120)
        val snapshot = captureFrozenScreenOnMain()
        val done = CompletableDeferred<AccessibilityBatchReport>()
        svc.startForceStopBatch(batch, snapshot) { report ->
            if (!done.isCompleted) done.complete(report)
        }
        val report = withTimeoutOrNull(batch.size * 3800L + 5000L) { done.await() }
            ?: AccessibilityBatchReport(0, emptyMap())

        val newlyBlockedSystem = ArrayList<String>()
        val blockedAll = ArrayList<String>()
        val pm = context.packageManager

        for ((pkg, outcome) in report.outcomes) {
            if (outcome == PackageActionOutcome.OS_BUTTON_LOCKED) {
                blockedAll.add(pkg)
                try {
                    val ai = pm.getApplicationInfo(pkg, 0)
                    val isSys = (ai.flags and ApplicationInfo.FLAG_SYSTEM) != 0
                    if (isSys) {
                        newlyBlockedSystem.add(pkg)
                    }
                } catch (_: Throwable) {
                }
            } else if (outcome == PackageActionOutcome.SUCCESS || outcome == PackageActionOutcome.FALLBACK_FORCE_STOPPED) {
                prefs.removeSystemBlockedStopPackage(pkg)
            }
        }

        if (newlyBlockedSystem.isNotEmpty()) {
            prefs.addSystemBlockedStopPackages(newlyBlockedSystem)
        }

        trimOwnMemoryCaches()
        ForceStopResult(report.successCount, blockedAll, needsAccessibilityPermission = false)
    }

    suspend fun realSetSystemAppEnabled(packageName: String, enable: Boolean): ToggleAppResult = withContext(Dispatchers.IO) {
        val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
        if (CoreAppSafetyShield.isProtectedCorePackage(packageName, dynamicProtected)) {
            return@withContext ToggleAppResult.BLOCKED_BY_SYSTEM
        }

        if (!enable) {
            val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
            try {
                am?.killBackgroundProcesses(packageName)
            } catch (_: Throwable) {
            }
        }

        if (RootShellHelper.tryRootSetEnabled(packageName, enable)) {
            return@withContext ToggleAppResult.SUCCESS
        }

        val svc = ForceStopAccessibilityService.instance
            ?: return@withContext ToggleAppResult.NEEDS_PERMISSION

        val snapshot = captureFrozenScreenOnMain()
        val done = CompletableDeferred<AccessibilityBatchReport>()
        if (enable) {
            svc.startEnablePackage(packageName, snapshot) { if (!done.isCompleted) done.complete(it) }
        } else {
            svc.startDisablePackage(packageName, snapshot) { if (!done.isCompleted) done.complete(it) }
        }
        val report = withTimeoutOrNull(5500L) { done.await() }
            ?: return@withContext ToggleAppResult.BLOCKED_BY_SYSTEM

        when (report.outcomes[packageName]) {
            PackageActionOutcome.SUCCESS -> {
                prefs.removeSystemBlockedStopPackage(packageName)
                ToggleAppResult.SUCCESS
            }
            PackageActionOutcome.FALLBACK_FORCE_STOPPED -> {
                prefs.removeSystemBlockedStopPackage(packageName)
                ToggleAppResult.FALLBACK_FORCE_STOPPED
            }
            PackageActionOutcome.OS_BUTTON_LOCKED -> {
                if (!enable) {
                    prefs.addSystemBlockedStopPackages(listOf(packageName))
                }
                ToggleAppResult.BLOCKED_BY_SYSTEM
            }
            else -> ToggleAppResult.BLOCKED_BY_SYSTEM
        }
    }

    private fun trimOwnMemoryCaches() {
        try {
            context.cacheDir?.listFiles()?.forEach { file ->
                if (file.isFile && file.length() > 65536L) {
                    file.delete()
                }
            }
        } catch (_: Throwable) {
        }
        try {
            Runtime.getRuntime().gc()
        } catch (_: Throwable) {
        }
    }

    suspend fun cleanRamBackgroundSweep(): Int = withContext(Dispatchers.IO) {
        val respectRecent = !CoreAppSafetyShield.isSamsungDevice()
        val targets = collectKillablePackages(respectTopThree = respectRecent)
        realForceStopPackages(targets, allowSeamlessOverlay = false).stoppedCount
    }

    suspend fun executeInteractiveCleanRam(): ForceStopResult = withContext(Dispatchers.IO) {
        val targets = collectKillablePackages(respectTopThree = false)
        realForceStopPackages(targets, allowSeamlessOverlay = true)
    }

    suspend fun executeBoost(): ForceStopResult = withContext(Dispatchers.IO) {
        val targets = collectKillablePackages(respectTopThree = false)
        val res = realForceStopPackages(targets, allowSeamlessOverlay = true)
        if (!res.needsAccessibilityPermission) {
            prefs.isBoostActive = true
        }
        res
    }

    companion object {
        const val MAX_KEEP_BACKGROUND_APPS = 3

        fun capKeepPackages(packages: List<String>, limit: Int = MAX_KEEP_BACKGROUND_APPS): Set<String> {
            if (limit <= 0) return emptySet()
            return LinkedHashSet(packages).take(limit).toSet()
        }
    }
}
