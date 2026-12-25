package com.jgsteam.parrotboost.hardware

import android.app.ActivityManager
import android.content.Context
import android.os.Process
import android.os.SystemClock
import com.jgsteam.parrotboost.apps.CoreAppSafetyShield
import com.jgsteam.parrotboost.data.PrefsManager
import java.io.File

data class LiveTelemetrySnapshot(
    val cpuPercent: Int,
    val ramUsedPercent: Int,
    val ramUsedMb: Int,
    val ramTotalMb: Int,
    val diskUsedPercent: Int,
    val diskUsedGb: Float,
    val diskTotalGb: Float,
    val activeAppsCount: Int
)

class LiveTelemetryProvider(
    private val context: Context,
    private val prefs: PrefsManager = PrefsManager(context)
) {

    private var prevTotalTicks = 0L
    private var prevIdleTicks = 0L
    private var procStatReadable: Boolean? = null

    private var prevAppCpuMs = 0L
    private var prevWallMs = 0L

    private var dynamicProtectedCache: Set<String>? = null

    private var lastSlowScanMs = 0L
    private var cachedDisk: Triple<Int, Float, Float> = Triple(0, 0f, 0f)
    private var cachedActiveAppsCount: Int = 1

    fun invalidateCache() {
        lastSlowScanMs = 0L
    }

    fun readSnapshot(): LiveTelemetrySnapshot {
        val (ramPct, ramUsedMb, ramTotalMb) = readRam()
        val cpuPct = readCpuUsagePercent(ramPct)

        val now = SystemClock.elapsedRealtime()
        if (lastSlowScanMs == 0L || now - lastSlowScanMs >= SLOW_CACHE_MS) {
            cachedDisk = readDiskUsage()
            cachedActiveAppsCount = readActiveAppsCount()
            lastSlowScanMs = now
        }

        return LiveTelemetrySnapshot(
            cpuPercent = cpuPct,
            ramUsedPercent = ramPct,
            ramUsedMb = ramUsedMb,
            ramTotalMb = ramTotalMb,
            diskUsedPercent = cachedDisk.first,
            diskUsedGb = cachedDisk.second,
            diskTotalGb = cachedDisk.third,
            activeAppsCount = cachedActiveAppsCount
        )
    }

    private fun readRam(): Triple<Int, Int, Int> {
        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
            ?: return Triple(0, 0, 0)
        val info = ActivityManager.MemoryInfo()
        am.getMemoryInfo(info)
        val totalMb = (info.totalMem / (1024L * 1024L)).toInt().coerceAtLeast(1)
        val availMb = (info.availMem / (1024L * 1024L)).toInt().coerceIn(0, totalMb)
        val usedMb = (totalMb - availMb).coerceAtLeast(0)
        val pct = ((usedMb * 100L) / totalMb).toInt().coerceIn(0, 100)
        return Triple(pct, usedMb, totalMb)
    }

    private fun readDiskUsage(): Triple<Int, Float, Float> {
        val intVol = HardwareSpecsProvider.readInternalStorage()
        val sdVol = HardwareSpecsProvider.detectRemovableSdCard(context)
        val totalBytes = intVol.totalBytes + (sdVol?.totalBytes ?: 0L)
        val freeBytes = intVol.freeBytes + (sdVol?.freeBytes ?: 0L)
        val usedBytes = (totalBytes - freeBytes).coerceAtLeast(0L)
        val pct = if (totalBytes > 0L) {
            ((usedBytes * 100L) / totalBytes).toInt().coerceIn(0, 100)
        } else 0
        val div = 1024f * 1024f * 1024f
        return Triple(pct, usedBytes / div, totalBytes / div)
    }

    private fun readActiveAppsCount(): Int {
        val pm = context.packageManager
        val installed = pm.getInstalledApplications(0)
        val protectedSet = dynamicProtectedCache ?: CoreAppSafetyShield.resolveDynamicProtectedPackages(context).also {
            dynamicProtectedCache = it
        }
        val blockedSet = prefs.systemBlockedStopPackages
        val selfPkg = context.packageName

        var activeCount = 0
        for (app in installed) {
            if (CoreAppSafetyShield.isControllableActiveApp(app, pm, protectedSet, blockedSet, selfPkg)) {
                activeCount++
            }
        }
        return activeCount.coerceAtLeast(1)
    }

    private fun readCpuUsagePercent(ramPct: Int): Int {
        if (procStatReadable != false) {
            val procStatPct = readCpuFromProcStat()
            if (procStatPct != null) {
                procStatReadable = true
                return procStatPct
            } else {
                procStatReadable = false
            }
        }

        val scaledPct = readDynamicCpuFreqPercent()
        if (scaledPct != null) return scaledPct

        val cores = Runtime.getRuntime().availableProcessors().coerceAtLeast(1)
        val nowWall = SystemClock.elapsedRealtime()
        val nowCpu = Process.getElapsedCpuTime()
        val appPct = if (prevWallMs > 0L && nowWall > prevWallMs) {
            val dCpu = (nowCpu - prevAppCpuMs).coerceAtLeast(0L)
            val dWall = (nowWall - prevWallMs) * cores
            ((dCpu * 100L) / dWall.coerceAtLeast(1L)).toInt()
        } else 2
        prevWallMs = nowWall
        prevAppCpuMs = nowCpu
        return (appPct + (ramPct / 9)).coerceIn(3, 100)
    }

    private fun readCpuFromProcStat(): Int? {
        return try {
            val line = File("/proc/stat").bufferedReader().use { it.readLine() } ?: return null
            if (!line.startsWith("cpu ")) return null
            val parts = line.trim().split(Regex("\\s+")).drop(1).mapNotNull { it.toLongOrNull() }
            if (parts.size < 4) return null
            val idle = parts[3] + (parts.getOrNull(4) ?: 0L)
            val total = parts.sum()
            val dTotal = total - prevTotalTicks
            val dIdle = idle - prevIdleTicks
            prevTotalTicks = total
            prevIdleTicks = idle
            if (dTotal <= 0L) return 0
            (((dTotal - dIdle) * 100L) / dTotal).toInt().coerceIn(0, 100)
        } catch (_: Throwable) {
            null
        }
    }

    private fun readDynamicCpuFreqPercent(): Int? {
        val cores = Runtime.getRuntime().availableProcessors().coerceAtLeast(1)
        var spanSum = 0L
        var activeAboveMinSum = 0L
        var dynamicCoresFound = 0

        for (i in 0 until cores) {
            val cur = readLong("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_cur_freq") ?: continue
            val min = readLong("/sys/devices/system/cpu/cpu$i/cpufreq/cpuinfo_min_freq")
                ?: readLong("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_min_freq") ?: 0L
            val max = readLong("/sys/devices/system/cpu/cpu$i/cpufreq/cpuinfo_max_freq")
                ?: readLong("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_max_freq") ?: continue

            if (max > min + 100_000L) {
                dynamicCoresFound++
                spanSum += (max - min)
                activeAboveMinSum += (cur - min).coerceIn(0L, max - min)
            }
        }
        if (dynamicCoresFound == 0 || spanSum <= 0L) return null
        return ((activeAboveMinSum * 100L) / spanSum).toInt().coerceIn(2, 100)
    }

    private fun readLong(path: String): Long? {
        return try {
            val f = File(path)
            if (!f.canRead()) return null
            f.readText().trim().toLongOrNull()
        } catch (_: Throwable) {
            null
        }
    }

    companion object {
        private const val SLOW_CACHE_MS = 4_000L
    }
}
