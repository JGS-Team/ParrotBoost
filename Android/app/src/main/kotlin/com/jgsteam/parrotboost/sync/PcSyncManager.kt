package com.jgsteam.parrotboost.sync

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Build
import android.os.Environment
import android.os.SystemClock
import android.provider.MediaStore
import android.provider.Settings
import android.util.Base64
import com.jgsteam.parrotboost.apps.CoreAppSafetyShield
import com.jgsteam.parrotboost.engine.RootShellHelper
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.CopyOnWriteArrayList

data class DeviceSupportStatus(
    val isSupported: Boolean,
    val isBrandSupported: Boolean,
    val isAndroidSupported: Boolean,
    val manufacturer: String,
    val brand: String,
    val model: String,
    val androidVersion: String,
    val sdkInt: Int
)

object PcSyncManager {

    const val SUPPORT_ISSUES_URL = "https://github.com/JGS-Team/ParrotBoost/issues"
    private const val HEARTBEAT_TIMEOUT_MS = 6500L

    @Volatile
    private var lastPcHeartbeatElapsedMs: Long = 0L

    private val connectionListeners = CopyOnWriteArrayList<(Boolean) -> Unit>()

    private val SUPPORTED_BRAND_KEYWORDS = listOf(
        "samsung", "google", "lenovo", "poco", "xiaomi", "redmi",
        "oppo", "honor", "vivo", "realme", "huawei", "nothing",
        "oneplus", "motorola", "sony", "lge", "lg", "asus",
        "zte", "nokia", "hmd", "tecno", "infinix", "meizu"
    )

    fun registerConnectionListener(listener: (Boolean) -> Unit) {
        connectionListeners.add(listener)
    }

    fun unregisterConnectionListener(listener: (Boolean) -> Unit) {
        connectionListeners.remove(listener)
    }

    fun markPcConnected() {
        val wasConnected = isActivelyConnectedToPc()
        lastPcHeartbeatElapsedMs = SystemClock.elapsedRealtime()
        if (!wasConnected) {
            notifyListeners(true)
        }
    }

    fun markPcDisconnected() {
        val hadHeartbeat = lastPcHeartbeatElapsedMs > 0L
        lastPcHeartbeatElapsedMs = 0L
        if (hadHeartbeat) {
            notifyListeners(false)
        }
    }

    fun isActivelyConnectedToPc(): Boolean {
        val last = lastPcHeartbeatElapsedMs
        if (last <= 0L) return false
        return (SystemClock.elapsedRealtime() - last) <= HEARTBEAT_TIMEOUT_MS
    }

    fun checkHeartbeatTimeout(): Boolean {
        val active = isActivelyConnectedToPc()
        if (!active && lastPcHeartbeatElapsedMs > 0L) {
            lastPcHeartbeatElapsedMs = 0L
            notifyListeners(false)
        }
        return active
    }

    private fun notifyListeners(connected: Boolean) {
        for (l in connectionListeners) {
            try {
                l.invoke(connected)
            } catch (_: Throwable) {
            }
        }
    }

    fun evaluateDeviceSupport(): DeviceSupportStatus {
        val mfg = Build.MANUFACTURER.orEmpty().trim()
        val brand = Build.BRAND.orEmpty().trim()
        val model = Build.MODEL.orEmpty().trim()
        val combined = "$mfg $brand".lowercase(Locale.US)
        val brandOk = SUPPORTED_BRAND_KEYWORDS.any { combined.contains(it) }
        val androidOk = Build.VERSION.SDK_INT >= Build.VERSION_CODES.N
        return DeviceSupportStatus(
            isSupported = brandOk && androidOk,
            isBrandSupported = brandOk,
            isAndroidSupported = androidOk,
            manufacturer = mfg.ifEmpty { "Unknown" },
            brand = brand.ifEmpty { "Unknown" },
            model = model.ifEmpty { "Android Device" },
            androidVersion = Build.VERSION.RELEASE.orEmpty().ifEmpty { "?" },
            sdkInt = Build.VERSION.SDK_INT
        )
    }

    fun isUsbDebuggingEnabled(context: Context): Boolean =
        isGlobalSettingEnabled(context, Settings.Global.ADB_ENABLED)

    fun tryEnableUsbDebugging(context: Context): Boolean =
        tryEnableGlobalSetting(context, Settings.Global.ADB_ENABLED, "adb_enabled")

    fun isDeveloperOptionsEnabled(context: Context): Boolean =
        isGlobalSettingEnabled(context, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED)

    fun tryEnableDeveloperOptions(context: Context): Boolean =
        tryEnableGlobalSetting(context, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, "development_settings_enabled")

    private fun isGlobalSettingEnabled(context: Context, key: String): Boolean {
        return try {
            Settings.Global.getInt(context.contentResolver, key, 0) == 1
        } catch (_: Throwable) {
            false
        }
    }

    private fun tryEnableGlobalSetting(context: Context, key: String, shellKey: String): Boolean {
        if (isGlobalSettingEnabled(context, key)) return true
        val directOk = try {
            Settings.Global.putInt(context.contentResolver, key, 1)
        } catch (_: Throwable) {
            false
        }
        if (directOk && isGlobalSettingEnabled(context, key)) return true

        if (RootShellHelper.tryRootShellCommand("settings put global $shellKey 1")) {
            if (isGlobalSettingEnabled(context, key)) return true
        }
        return false
    }

    fun buildDeveloperSettingsIntent(): Intent {
        return Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
    }

    fun getPcSyncDir(context: Context): File {
        val dir = context.getExternalFilesDir("pc_sync") ?: File(context.filesDir, "pc_sync")
        if (!dir.exists()) dir.mkdirs()
        return dir
    }

    fun getLocalBackupDir(context: Context): File {
        val dir = File(
            Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS),
            "ParrotBoost_Backups"
        )
        return try {
            if (!dir.exists()) dir.mkdirs()
            if (dir.canWrite()) dir else (context.getExternalFilesDir("backups") ?: File(context.filesDir, "backups"))
        } catch (_: Throwable) {
            context.getExternalFilesDir("backups") ?: File(context.filesDir, "backups")
        }
    }

    fun exportCatalogForPcSync(
        context: Context,
        onProgress: ((done: Int, total: Int) -> Unit)? = null
    ): File? {
        return try {
            val syncDir = getPcSyncDir(context)
            val iconsDir = File(syncDir, "icons")
            if (!iconsDir.exists()) iconsDir.mkdirs()

            val pm = context.packageManager
            val dynamicProtected = CoreAppSafetyShield.resolveDynamicProtectedPackages(context)
            val apps = pm.getInstalledApplications(0)
            val support = evaluateDeviceSupport()

            val appsArray = JSONArray()
            val total = apps.size.coerceAtLeast(1)
            var processed = 0

            for (app in apps) {
                processed++
                if (processed == 1 || processed % 10 == 0 || processed == total) {
                    onProgress?.invoke(processed, total)
                }

                val pkg = app.packageName
                val isSystem = (app.flags and ApplicationInfo.FLAG_SYSTEM) != 0
                val isProtected = CoreAppSafetyShield.isProtectedAppInfo(app, pm, dynamicProtected)
                if (isProtected) {
                    continue
                }

                val isSafeBloat = CoreAppSafetyShield.isOemBloatCandidate(pkg) ||
                    (isSystem && isKnownBloatPackage(pkg))

                val category = when {
                    isSafeBloat -> "SAFE_DEBLOAT"
                    isSystem -> "CAUTION"
                    else -> "USER"
                }

                val label = try {
                    pm.getApplicationLabel(app).toString().ifBlank { pkg }
                } catch (_: Throwable) {
                    pkg
                }

                val description = describePackageForUser(pkg, category, isSystem)
                val iconFile = File(iconsDir, "$pkg.png")
                var iconBase64 = ""

                try {
                    val pngBytes: ByteArray = if (iconFile.exists() && iconFile.length() > 32L) {
                        iconFile.readBytes()
                    } else {
                        val drawable = pm.getApplicationIcon(app)
                        val size = 48
                        val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
                        val canvas = Canvas(bmp)
                        drawable.setBounds(0, 0, size, size)
                        drawable.draw(canvas)
                        val baos = ByteArrayOutputStream(2048)
                        bmp.compress(Bitmap.CompressFormat.PNG, 90, baos)
                        bmp.recycle()
                        val bytes = baos.toByteArray()
                        FileOutputStream(iconFile).use { it.write(bytes) }
                        bytes
                    }
                    if (pngBytes.isNotEmpty()) {
                        iconBase64 = Base64.encodeToString(pngBytes, Base64.NO_WRAP)
                    }
                } catch (_: Throwable) {
                }

                val obj = JSONObject()
                obj.put("packageName", pkg)
                obj.put("label", label)
                obj.put("category", category)
                obj.put("isSystem", isSystem)
                obj.put("enabled", app.enabled)
                obj.put("description", description)
                obj.put("apkPath", app.sourceDir ?: "")
                if (iconBase64.isNotEmpty()) {
                    obj.put("iconBase64", iconBase64)
                }
                appsArray.put(obj)
            }

            val isoFmt = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US).apply {
                timeZone = TimeZone.getTimeZone("UTC")
            }

            val root = JSONObject()
            root.put("manufacturer", support.manufacturer)
            root.put("brand", support.brand)
            root.put("model", support.model)
            root.put("androidVersion", support.androidVersion)
            root.put("sdkInt", support.sdkInt)
            root.put("isSupported", support.isSupported)
            root.put("usbDebuggingEnabled", isUsbDebuggingEnabled(context))
            root.put("appPackage", context.packageName)
            root.put("exportedAtUtc", isoFmt.format(Date()))
            root.put("apps", appsArray)

            val jsonText = root.toString()
            val manifestFile = File(syncDir, "manifest.json")
            manifestFile.writeText(jsonText, Charsets.UTF_8)

            // Also publish public bundle to Downloads/ParrotBoost_Sync/pc_sync_bundle.json so PC adb pull works on Android 7-15!
            writePublicDownloadsBundle(context, jsonText)

            manifestFile
        } catch (_: Throwable) {
            null
        }
    }

    private fun writePublicDownloadsBundle(context: Context, jsonContent: String) {
        writeJsonToPublicDownloads(
            context = context,
            subFolder = "ParrotBoost_Sync",
            fileName = "pc_sync_bundle.json",
            jsonContent = jsonContent,
            replaceExisting = true
        )
    }

    fun saveBackupSnapshotToPhone(context: Context): String? {
        val manifest = exportCatalogForPcSync(context) ?: return null
        val content = manifest.readText(Charsets.UTF_8)
        val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(Date())
        val fileName = "parrotboost_mobile_backup_$stamp.json"

        return writeJsonToPublicDownloads(
            context = context,
            subFolder = "ParrotBoost_Backups",
            fileName = fileName,
            jsonContent = content,
            replaceExisting = false
        ) ?: try {
            val fallbackDir = context.getExternalFilesDir("backups") ?: File(context.filesDir, "backups")
            if (!fallbackDir.exists()) fallbackDir.mkdirs()
            val target = File(fallbackDir, fileName)
            target.writeText(content, Charsets.UTF_8)
            target.absolutePath
        } catch (_: Throwable) {
            null
        }
    }

    private fun writeJsonToPublicDownloads(
        context: Context,
        subFolder: String,
        fileName: String,
        jsonContent: String,
        replaceExisting: Boolean
    ): String? {
        return try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val resolver = context.contentResolver
                val relPath = "${Environment.DIRECTORY_DOWNLOADS}/$subFolder"
                if (replaceExisting) {
                    try {
                        resolver.delete(
                            MediaStore.Downloads.EXTERNAL_CONTENT_URI,
                            "${MediaStore.Downloads.DISPLAY_NAME}=? AND ${MediaStore.Downloads.RELATIVE_PATH}=?",
                            arrayOf(fileName, "$relPath/")
                        )
                    } catch (_: Throwable) {
                    }
                }
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                    put(MediaStore.Downloads.MIME_TYPE, "application/json")
                    put(MediaStore.Downloads.RELATIVE_PATH, relPath)
                }
                val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                if (uri != null) {
                    resolver.openOutputStream(uri, if (replaceExisting) "wt" else "w")?.use { out ->
                        out.write(jsonContent.toByteArray(Charsets.UTF_8))
                    }
                    return "Downloads/$subFolder/$fileName"
                }
            }
            val pubDir = File(
                Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS),
                subFolder
            )
            if (!pubDir.exists()) pubDir.mkdirs()
            val target = File(pubDir, fileName)
            target.writeText(jsonContent, Charsets.UTF_8)
            target.absolutePath
        } catch (_: Throwable) {
            null
        }
    }

    private fun isKnownBloatPackage(pkg: String): Boolean {
        val p = pkg.lowercase(Locale.US)
        return p.contains("facebook") || p.contains("bixby") || p.contains("analytics") ||
            p.contains("telemetry") || p.contains("netflix") || p.contains("tiktok") ||
            p.contains("booking") || p.contains("spotify") || p.contains("arzone") ||
            p.contains("aremoji") || p.contains("gamehome") || p.contains("gametools") ||
            p.contains("msa") || p.contains("joyose") || p.contains("mipicks") ||
            p.contains("himovie") || p.contains("heytap") || p.contains("nearme") ||
            p.contains("partnerbookmarks")
    }

    private fun describePackageForUser(pkg: String, category: String, isSystem: Boolean): String {
        val p = pkg.lowercase(Locale.US)
        return when {
            p.contains("facebook") -> "Preinstalled Facebook background service"
            p.contains("bixby") -> "Samsung Bixby assistant service"
            p.contains("game.gos") || p.contains("gametools") || p.contains("gamehome") -> "OEM gaming hub / throttling service"
            p.contains("analytics") || p.contains("msa") || p.contains("telemetry") -> "Telemetry & ad background daemon"
            p.contains("netflix") || p.contains("tiktok") || p.contains("booking") -> "Preinstalled partner promo app"
            p.contains("arzone") || p.contains("aremoji") -> "AR camera add-on bloatware"
            p.contains("heytap") || p.contains("nearme") || p.contains("mipicks") -> "OEM promo store hub"
            category == "SAFE_DEBLOAT" -> "Preinstalled bloatware · Safe to remove"
            isSystem -> "OEM system app"
            else -> "Installed user app"
        }
    }
}
