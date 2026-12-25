package com.jgsteam.parrotboost.data

import android.content.Context
import android.content.SharedPreferences
import androidx.appcompat.app.AppCompatDelegate

class PrefsManager(context: Context) {

    private val prefs: SharedPreferences =
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    var themeMode: Int
        get() = prefs.getInt(KEY_THEME_MODE, AppCompatDelegate.MODE_NIGHT_YES)
        set(value) = prefs.edit().putInt(KEY_THEME_MODE, value).apply()

    var languageTag: String
        get() = prefs.getString(KEY_LANGUAGE_TAG, "") ?: ""
        set(value) = prefs.edit().putString(KEY_LANGUAGE_TAG, value).apply()

    var isBoostActive: Boolean
        get() = prefs.getBoolean(KEY_BOOST_ACTIVE, false)
        set(value) = prefs.edit().putBoolean(KEY_BOOST_ACTIVE, value).apply()

    var autoForceStopEnabled: Boolean
        get() = prefs.getBoolean(KEY_AUTO_FORCE_STOP, true)
        set(value) = prefs.edit().putBoolean(KEY_AUTO_FORCE_STOP, value).apply()

    var perfModeEnabled: Boolean
        get() = prefs.getBoolean(KEY_PERF_ENABLED, false)
        set(value) = prefs.edit().putBoolean(KEY_PERF_ENABLED, value).apply()

    var perfProfile: Int
        get() = prefs.getInt(KEY_PERF_PROFILE, PROFILE_GAMING)
        set(value) = prefs.edit().putInt(KEY_PERF_PROFILE, value).apply()

    var perfAutoPurge: Boolean
        get() = prefs.getBoolean(KEY_PERF_AUTOPURGE, true)
        set(value) = prefs.edit().putBoolean(KEY_PERF_AUTOPURGE, value).apply()

    var perfRamGuard: Boolean
        get() = prefs.getBoolean(KEY_PERF_RAMGUARD, true)
        set(value) = prefs.edit().putBoolean(KEY_PERF_RAMGUARD, value).apply()

    var perfOemOptimizer: Boolean
        get() = prefs.getBoolean(KEY_PERF_OEM_OPT, true)
        set(value) = prefs.edit().putBoolean(KEY_PERF_OEM_OPT, value).apply()

    var perfPauseSync: Boolean
        get() = prefs.getBoolean(KEY_PERF_PAUSE_SYNC, true)
        set(value) = prefs.edit().putBoolean(KEY_PERF_PAUSE_SYNC, value).apply()

    var perfFastAnimations: Boolean
        get() = prefs.getBoolean(KEY_PERF_FAST_ANIM, false)
        set(value) = prefs.edit().putBoolean(KEY_PERF_FAST_ANIM, value).apply()

    var perfWifiLowLatency: Boolean
        get() = prefs.getBoolean(KEY_PERF_WIFI, true)
        set(value) = prefs.edit().putBoolean(KEY_PERF_WIFI, value).apply()

    var perfDnd: Boolean
        get() = prefs.getBoolean(KEY_PERF_DND, false)
        set(value) = prefs.edit().putBoolean(KEY_PERF_DND, value).apply()

    var perfLockBrightness: Boolean
        get() = prefs.getBoolean(KEY_PERF_BRIGHTNESS, false)
        set(value) = prefs.edit().putBoolean(KEY_PERF_BRIGHTNESS, value).apply()

    var cachedGpuInfo: String?
        get() = prefs.getString(KEY_CACHED_GPU, null)
        set(value) = prefs.edit().putString(KEY_CACHED_GPU, value).apply()

    var savedOrigDndFilter: Int?
        get() = if (prefs.contains(KEY_ORIG_DND)) prefs.getInt(KEY_ORIG_DND, 0) else null
        set(value) {
            if (value == null) prefs.edit().remove(KEY_ORIG_DND).apply()
            else prefs.edit().putInt(KEY_ORIG_DND, value).apply()
        }

    var savedOrigBrightnessMode: Int?
        get() = if (prefs.contains(KEY_ORIG_BRIGHTNESS_MODE)) prefs.getInt(KEY_ORIG_BRIGHTNESS_MODE, 0) else null
        set(value) {
            if (value == null) prefs.edit().remove(KEY_ORIG_BRIGHTNESS_MODE).apply()
            else prefs.edit().putInt(KEY_ORIG_BRIGHTNESS_MODE, value).apply()
        }

    var savedOrigMasterSync: Boolean?
        get() = if (prefs.contains(KEY_ORIG_MASTER_SYNC)) prefs.getBoolean(KEY_ORIG_MASTER_SYNC, true) else null
        set(value) {
            if (value == null) prefs.edit().remove(KEY_ORIG_MASTER_SYNC).apply()
            else prefs.edit().putBoolean(KEY_ORIG_MASTER_SYNC, value).apply()
        }

    var savedOrigAnimScales: Triple<Float, Float, Float>?
        get() {
            if (!prefs.contains(KEY_ORIG_ANIM_SCALES)) return null
            val parts = (prefs.getString(KEY_ORIG_ANIM_SCALES, "") ?: "").split(",")
            if (parts.size != 3) return null
            val w = parts[0].toFloatOrNull() ?: return null
            val t = parts[1].toFloatOrNull() ?: return null
            val a = parts[2].toFloatOrNull() ?: return null
            return Triple(w, t, a)
        }
        set(value) {
            if (value == null) prefs.edit().remove(KEY_ORIG_ANIM_SCALES).apply()
            else prefs.edit().putString(
                KEY_ORIG_ANIM_SCALES,
                "${value.first},${value.second},${value.third}"
            ).apply()
        }

    var systemBlockedStopPackages: Set<String>
        get() = prefs.getStringSet(KEY_SYS_BLOCKED_STOP, emptySet())?.toSet() ?: emptySet()
        set(value) = prefs.edit().putStringSet(KEY_SYS_BLOCKED_STOP, HashSet(value)).apply()

    fun addSystemBlockedStopPackages(packages: Collection<String>) {
        if (packages.isEmpty()) return
        val updated = HashSet(systemBlockedStopPackages)
        if (updated.addAll(packages)) {
            systemBlockedStopPackages = updated
        }
    }

    fun removeSystemBlockedStopPackage(packageName: String) {
        val current = systemBlockedStopPackages
        if (packageName in current) {
            val updated = HashSet(current)
            updated.remove(packageName)
            systemBlockedStopPackages = updated
        }
    }

    var pcSyncEnabled: Boolean
        get() = prefs.getBoolean(KEY_PC_SYNC_ENABLED, false)
        set(value) = prefs.edit().putBoolean(KEY_PC_SYNC_ENABLED, value).apply()

    var pendingPcRebootPrompt: Boolean
        get() = prefs.getBoolean(KEY_PENDING_PC_REBOOT, false)
        set(value) = prefs.edit().putBoolean(KEY_PENDING_PC_REBOOT, value).apply()

    var recentUserApps: List<String>
        get() {
            val raw = prefs.getString(KEY_RECENT_USER_APPS, "") ?: ""
            if (raw.isBlank()) return emptyList()
            return raw.split(",").filter { it.isNotBlank() }.take(MAX_RECENT_KEEP)
        }
        set(value) {
            prefs.edit().putString(KEY_RECENT_USER_APPS, value.take(MAX_RECENT_KEEP).joinToString(",")).apply()
        }

    fun recordUserOpenedApp(packageName: String) {
        if (packageName.isBlank()) return
        removeSystemBlockedStopPackage(packageName)
        val current = recentUserApps
        if (current.firstOrNull() == packageName) return
        val updated = buildList {
            add(packageName)
            for (pkg in current) {
                if (pkg != packageName && size < MAX_RECENT_KEEP) add(pkg)
            }
        }
        recentUserApps = updated
    }

    fun registerListener(listener: SharedPreferences.OnSharedPreferenceChangeListener) {
        prefs.registerOnSharedPreferenceChangeListener(listener)
    }

    fun unregisterListener(listener: SharedPreferences.OnSharedPreferenceChangeListener) {
        prefs.unregisterOnSharedPreferenceChangeListener(listener)
    }

    companion object {
        const val PROFILE_BALANCED = 0
        const val PROFILE_GAMING = 1
        const val PROFILE_ESPORTS = 2
        const val MAX_RECENT_KEEP = 3

        private const val PREFS_NAME = "parrotboost_prefs"
        private const val KEY_THEME_MODE = "theme_mode"
        private const val KEY_LANGUAGE_TAG = "app_language_tag"
        const val KEY_BOOST_ACTIVE = "boost_active"
        private const val KEY_AUTO_FORCE_STOP = "auto_force_stop_enabled"
        const val KEY_PERF_ENABLED = "perf_enabled"
        private const val KEY_PERF_PROFILE = "perf_profile"
        private const val KEY_PERF_AUTOPURGE = "perf_autopurge"
        private const val KEY_PERF_RAMGUARD = "perf_ramguard"
        private const val KEY_PERF_OEM_OPT = "perf_oem_optimizer"
        private const val KEY_PERF_PAUSE_SYNC = "perf_pause_sync"
        private const val KEY_PERF_FAST_ANIM = "perf_fast_animations"
        private const val KEY_PERF_WIFI = "perf_wifi"
        private const val KEY_PERF_DND = "perf_dnd"
        private const val KEY_PERF_BRIGHTNESS = "perf_brightness"
        private const val KEY_CACHED_GPU = "cached_gpu_info_v2"
        private const val KEY_RECENT_USER_APPS = "recent_user_apps"
        private const val KEY_SYS_BLOCKED_STOP = "sys_blocked_stop_pkgs_v2"
        private const val KEY_ORIG_DND = "orig_dnd_filter"
        private const val KEY_ORIG_BRIGHTNESS_MODE = "orig_brightness_mode"
        private const val KEY_ORIG_MASTER_SYNC = "orig_master_sync"
        private const val KEY_ORIG_ANIM_SCALES = "orig_anim_scales"
        private const val KEY_PC_SYNC_ENABLED = "pc_sync_enabled"
        private const val KEY_PENDING_PC_REBOOT = "pending_pc_reboot_prompt"

        val PROTECTED_BACKGROUND_MEDIA = setOf(
            "com.google.android.deskclock",
            "com.sec.android.app.clockpackage",
            "com.android.deskclock"
        )
    }
}
