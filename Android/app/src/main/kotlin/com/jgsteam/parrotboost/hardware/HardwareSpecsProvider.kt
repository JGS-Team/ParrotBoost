package com.jgsteam.parrotboost.hardware

import android.app.ActivityManager
import android.content.Context
import android.content.pm.PackageManager
import android.opengl.EGL14
import android.opengl.EGLConfig
import android.opengl.GLES20
import android.os.Build
import android.os.Environment
import android.os.StatFs
import android.os.storage.StorageManager
import android.util.DisplayMetrics
import android.view.WindowManager
import com.jgsteam.parrotboost.data.PrefsManager
import java.io.File
import java.util.Locale
import kotlin.math.roundToInt

data class StorageVolumeInfo(
    val label: String,
    val totalBytes: Long,
    val freeBytes: Long
)

data class DeviceSpecs(
    val cpuDescription: String,
    val gpuDescription: String,
    val ramTotalBytes: Long,
    val internalStorage: StorageVolumeInfo,
    val sdCardStorage: StorageVolumeInfo?,
    val displayDescription: String,
    val deviceDescription: String
)

object HardwareSpecsProvider {

    private val SOC_FRIENDLY_NAMES = mapOf(
        "exynos7870" to "Samsung Exynos 7870",
        "exynos7880" to "Samsung Exynos 7880",
        "exynos7885" to "Samsung Exynos 7885",
        "exynos7904" to "Samsung Exynos 7904",
        "exynos8890" to "Samsung Exynos 8890",
        "exynos8895" to "Samsung Exynos 8895",
        "exynos9611" to "Samsung Exynos 9611",
        "exynos9810" to "Samsung Exynos 9810",
        "exynos9820" to "Samsung Exynos 9820",
        "exynos990" to "Samsung Exynos 990",
        "exynos2100" to "Samsung Exynos 2100",
        "exynos2200" to "Samsung Exynos 2200",
        "exynos2400" to "Samsung Exynos 2400",
        "exynos1380" to "Samsung Exynos 1380",
        "exynos1480" to "Samsung Exynos 1480",
        "msm8953" to "Snapdragon 625",
        "sdm660" to "Snapdragon 660",
        "sdm710" to "Snapdragon 710",
        "sdm845" to "Snapdragon 845",
        "sm6115" to "Snapdragon 662",
        "sm6225" to "Snapdragon 680",
        "sm7125" to "Snapdragon 720G",
        "sm7250" to "Snapdragon 765G",
        "sm7325" to "Snapdragon 778G",
        "sm8150" to "Snapdragon 855",
        "sm8250" to "Snapdragon 865",
        "sm8350" to "Snapdragon 888",
        "sm8450" to "Snapdragon 8 Gen 1",
        "sm8550" to "Snapdragon 8 Gen 2",
        "sm8650" to "Snapdragon 8 Gen 3",
        "sm8750" to "Snapdragon 8 Elite",
        "mt6765" to "MediaTek Helio P35",
        "mt6768" to "MediaTek Helio G85",
        "mt6785" to "MediaTek Helio G90T",
        "mt6789" to "MediaTek Helio G99",
        "mt6833" to "MediaTek Dimensity 700",
        "mt6877" to "MediaTek Dimensity 900",
        "mt6893" to "MediaTek Dimensity 1200",
        "mt6983" to "MediaTek Dimensity 9000",
        "mt6989" to "MediaTek Dimensity 9300"
    )

    fun readDeviceSpecs(context: Context, prefs: PrefsManager): DeviceSpecs {
        return DeviceSpecs(
            cpuDescription = detectCpuDescription(),
            gpuDescription = detectGpuCached(context, prefs),
            ramTotalBytes = readTotalRamBytes(context),
            internalStorage = readInternalStorage(),
            sdCardStorage = detectRemovableSdCard(context),
            displayDescription = detectDisplayDescription(context),
            deviceDescription = detectDeviceOsDescription()
        )
    }

    private fun detectDisplayDescription(context: Context): String {
        val wm = context.getSystemService(Context.WINDOW_SERVICE) as? WindowManager
        var w = 0
        var h = 0
        var hz = 60
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && wm != null) {
                val bounds = wm.maximumWindowMetrics.bounds
                w = bounds.width()
                h = bounds.height()
                val dispHz = try {
                    context.display?.refreshRate
                } catch (_: Throwable) {
                    null
                } ?: @Suppress("DEPRECATION") wm.defaultDisplay?.refreshRate
                if (dispHz != null && dispHz > 1f) hz = dispHz.roundToInt()
            } else if (wm != null) {
                val dm = DisplayMetrics()
                @Suppress("DEPRECATION")
                wm.defaultDisplay?.getRealMetrics(dm)
                w = dm.widthPixels
                h = dm.heightPixels
                @Suppress("DEPRECATION")
                val dispHz = wm.defaultDisplay?.refreshRate ?: 60f
                if (dispHz > 1f) hz = dispHz.roundToInt()
            }
        } catch (_: Throwable) {
        }
        if (w <= 0 || h <= 0) {
            val dm = context.resources.displayMetrics
            w = dm.widthPixels
            h = dm.heightPixels
        }
        return "${w}x${h} · ${hz} Hz"
    }

    private fun detectDeviceOsDescription(): String {
        val mfg = Build.MANUFACTURER.orEmpty().trim().replaceFirstChar { it.titlecase(Locale.US) }
        val model = Build.MODEL.orEmpty().trim()
        val device = when {
            model.isEmpty() -> mfg.ifEmpty { "Android" }
            mfg.isEmpty() || model.startsWith(mfg, ignoreCase = true) -> model
            else -> "$mfg $model"
        }
        return "$device · Android ${Build.VERSION.RELEASE}"
    }

    private fun detectCpuDescription(): String {
        val cores = Runtime.getRuntime().availableProcessors().coerceAtLeast(1)
        val maxMhz = readMaxCpuMhz(cores)
        val cleanSoc = resolveFriendlySocName(detectRawSocName())
        val freqPart = if (maxMhz > 0) String.format(Locale.US, " @ %.2f GHz", maxMhz / 1000f) else ""
        return "$cleanSoc (${cores}C$freqPart)"
    }

    private fun detectRawSocName(): String {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val socModel = Build.SOC_MODEL.orEmpty().trim()
            val socMfg = Build.SOC_MANUFACTURER.orEmpty().trim()
            if (socModel.isNotEmpty() && !socModel.equals("unknown", ignoreCase = true)) {
                return if (socMfg.isNotEmpty() && !socModel.contains(socMfg, ignoreCase = true)) {
                    "$socMfg $socModel"
                } else {
                    socModel
                }
            }
        }
        try {
            val lines = File("/proc/cpuinfo").readLines()
            val modelName = lines.firstOrNull { it.startsWith("model name", ignoreCase = true) }
                ?.substringAfter(":")?.trim()
            val hw = lines.firstOrNull { it.startsWith("Hardware", ignoreCase = true) }
                ?.substringAfter(":")?.trim()
            if (!hw.isNullOrEmpty()) return hw
            if (!modelName.isNullOrEmpty()) return modelName
        } catch (_: Throwable) {
        }
        val hardware = Build.HARDWARE.orEmpty().trim()
        val board = Build.BOARD.orEmpty().trim()
        return when {
            hardware.isNotEmpty() && !hardware.equals("unknown", true) -> hardware
            board.isNotEmpty() && !board.equals("unknown", true) -> board
            else -> "ARM Processor"
        }
    }

    private fun resolveFriendlySocName(raw: String): String {
        val normalized = raw.lowercase(Locale.US).replace(" ", "").replace("-", "").replace("_", "")
        for ((key, friendly) in SOC_FRIENDLY_NAMES) {
            if (normalized.contains(key)) return friendly
        }
        return raw.replaceFirstChar { it.titlecase(Locale.US) }
    }

    private fun readMaxCpuMhz(cores: Int): Int {
        var highestKhz = 0L
        for (i in 0 until cores) {
            val kHz = readLongFromFile("/sys/devices/system/cpu/cpu$i/cpufreq/cpuinfo_max_freq")
                ?: readLongFromFile("/sys/devices/system/cpu/cpu$i/cpufreq/scaling_max_freq")
            if (kHz != null && kHz > highestKhz) highestKhz = kHz
        }
        return (highestKhz / 1000L).toInt()
    }

    private fun detectGpuCached(context: Context, prefs: PrefsManager): String {
        prefs.cachedGpuInfo?.takeIf { it.isNotBlank() }?.let { return it }

        val rawRenderer = readGpuViaOffscreenEgl()
        val cleanGpu = cleanGpuName(rawRenderer)
        val vulkan = context.packageManager.hasSystemFeature(PackageManager.FEATURE_VULKAN_HARDWARE_LEVEL)
        val result = if (cleanGpu != null) {
            if (vulkan) "$cleanGpu · Vulkan" else cleanGpu
        } else {
            val gl = (context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager)
                ?.deviceConfigurationInfo?.glEsVersion ?: "3.0"
            "OpenGL ES $gl"
        }
        prefs.cachedGpuInfo = result
        return result
    }

    private fun cleanGpuName(raw: String?): String? {
        if (raw.isNullOrBlank()) return null

        val translatorPrefix = "Android Emulator OpenGL ES Translator ("
        if (raw.contains(translatorPrefix)) {
            val inner = raw.substringAfter(translatorPrefix).substringBeforeLast(")")
            return inner.substringBefore("/").trim().ifBlank { raw }
        }
        return raw.substringBefore("/PCIe").trim()
    }

    private fun readGpuViaOffscreenEgl(): String? {
        return try {
            val display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY)
            if (display == EGL14.EGL_NO_DISPLAY) return null
            val version = IntArray(2)
            if (!EGL14.eglInitialize(display, version, 0, version, 1)) return null

            val configAttribs = intArrayOf(
                EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT,
                EGL14.EGL_SURFACE_TYPE, EGL14.EGL_PBUFFER_BIT,
                EGL14.EGL_RED_SIZE, 8,
                EGL14.EGL_GREEN_SIZE, 8,
                EGL14.EGL_BLUE_SIZE, 8,
                EGL14.EGL_NONE
            )
            val configs = arrayOfNulls<EGLConfig>(1)
            val numConfigs = IntArray(1)
            if (!EGL14.eglChooseConfig(display, configAttribs, 0, configs, 0, 1, numConfigs, 0) || numConfigs[0] == 0) {
                EGL14.eglTerminate(display)
                return null
            }

            val ctxAttribs = intArrayOf(EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE)
            val eglCtx = EGL14.eglCreateContext(display, configs[0], EGL14.EGL_NO_CONTEXT, ctxAttribs, 0)
            val surfAttribs = intArrayOf(EGL14.EGL_WIDTH, 1, EGL14.EGL_HEIGHT, 1, EGL14.EGL_NONE)
            val surface = EGL14.eglCreatePbufferSurface(display, configs[0], surfAttribs, 0)

            var renderer: String? = null
            if (EGL14.eglMakeCurrent(display, surface, surface, eglCtx)) {
                renderer = GLES20.glGetString(GLES20.GL_RENDERER)?.trim()
            }

            EGL14.eglMakeCurrent(display, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT)
            EGL14.eglDestroySurface(display, surface)
            EGL14.eglDestroyContext(display, eglCtx)
            EGL14.eglTerminate(display)
            renderer
        } catch (_: Throwable) {
            null
        }
    }

    fun readTotalRamBytes(context: Context): Long {
        val am = context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager
        if (am != null) {
            val info = ActivityManager.MemoryInfo()
            am.getMemoryInfo(info)
            if (info.totalMem > 0L) return info.totalMem
        }
        return 0L
    }

    fun readInternalStorage(): StorageVolumeInfo {
        return try {
            val stat = StatFs(Environment.getDataDirectory().path)
            StorageVolumeInfo("Storage", stat.totalBytes, stat.availableBytes)
        } catch (_: Throwable) {
            StorageVolumeInfo("Storage", 0L, 0L)
        }
    }

    fun detectRemovableSdCard(context: Context): StorageVolumeInfo? {
        try {
            val sm = context.getSystemService(Context.STORAGE_SERVICE) as? StorageManager
            if (sm != null) {
                for (vol in sm.storageVolumes) {
                    if (vol.isRemovable && vol.state == Environment.MEDIA_MOUNTED) {
                        val dir: File? = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                            vol.directory
                        } else {
                            findRemovableMountRoot(context)
                        }
                        if (dir != null && dir.exists()) {
                            val stat = StatFs(dir.path)
                            if (stat.totalBytes > 0L) {
                                return StorageVolumeInfo("SD Card", stat.totalBytes, stat.availableBytes)
                            }
                        }
                    }
                }
            }
        } catch (_: Throwable) {
        }

        val fallbackRoot = findRemovableMountRoot(context)
        if (fallbackRoot != null && fallbackRoot.exists()) {
            return try {
                val stat = StatFs(fallbackRoot.path)
                if (stat.totalBytes > 0L) StorageVolumeInfo("SD Card", stat.totalBytes, stat.availableBytes) else null
            } catch (_: Throwable) {
                null
            }
        }
        return null
    }

    private fun findRemovableMountRoot(context: Context): File? {
        return try {
            val dirs = context.getExternalFilesDirs(null)
            for (i in 1 until dirs.size) {
                val f = dirs[i] ?: continue
                if (Environment.isExternalStorageRemovable(f) &&
                    Environment.getExternalStorageState(f) == Environment.MEDIA_MOUNTED
                ) {
                    return f
                }
            }
            null
        } catch (_: Throwable) {
            null
        }
    }

    private fun readLongFromFile(path: String): Long? {
        return try {
            val file = File(path)
            if (!file.canRead()) return null
            file.readText().trim().toLongOrNull()
        } catch (_: Throwable) {
            null
        }
    }

    fun formatBytesGb(bytes: Long): String {
        val gb = bytes / (1024.0 * 1024.0 * 1024.0)
        return if (gb >= 1.0) {
            String.format(Locale.US, "%.1f GB", gb)
        } else {
            val mb = bytes / (1024.0 * 1024.0)
            String.format(Locale.US, "%.0f MB", mb)
        }
    }
}
