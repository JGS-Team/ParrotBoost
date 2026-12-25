package com.jgsteam.parrotboost.gamemode

import android.app.NotificationManager
import android.content.ContentResolver
import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.provider.Settings
import com.jgsteam.parrotboost.data.PrefsManager

class GameEnvironmentController(
    private val context: Context,
    private val prefs: PrefsManager
) {
    private var wifiLock: WifiManager.WifiLock? = null

    fun syncEnvironment(screenOn: Boolean = true) {
        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
        if (prefs.perfDnd && nm != null && nm.isNotificationPolicyAccessGranted) {
            try {
                if (prefs.savedOrigDndFilter == null) {
                    prefs.savedOrigDndFilter = nm.currentInterruptionFilter
                }
                nm.setInterruptionFilter(NotificationManager.INTERRUPTION_FILTER_PRIORITY)
            } catch (_: Throwable) {
            }
        } else {
            restoreDnd(nm)
        }

        if (prefs.perfPauseSync) {
            try {
                val currentSync = ContentResolver.getMasterSyncAutomatically()
                if (prefs.savedOrigMasterSync == null) {
                    prefs.savedOrigMasterSync = currentSync
                }
                if (currentSync) {
                    ContentResolver.setMasterSyncAutomatically(false)
                }
            } catch (_: Throwable) {
            }
        } else {
            restoreMasterSync()
        }

        val canWriteSettings = Settings.System.canWrite(context)
        if (prefs.perfLockBrightness && canWriteSettings) {
            try {
                val curMode = Settings.System.getInt(
                    context.contentResolver,
                    Settings.System.SCREEN_BRIGHTNESS_MODE,
                    Settings.System.SCREEN_BRIGHTNESS_MODE_AUTOMATIC
                )
                if (prefs.savedOrigBrightnessMode == null) {
                    prefs.savedOrigBrightnessMode = curMode
                }
                if (curMode == Settings.System.SCREEN_BRIGHTNESS_MODE_AUTOMATIC) {
                    Settings.System.putInt(
                        context.contentResolver,
                        Settings.System.SCREEN_BRIGHTNESS_MODE,
                        Settings.System.SCREEN_BRIGHTNESS_MODE_MANUAL
                    )
                }
            } catch (_: Throwable) {
            }
        } else {
            restoreBrightness()
        }

        if (prefs.perfFastAnimations && canWriteSettings) {
            try {
                val cr = context.contentResolver
                if (prefs.savedOrigAnimScales == null) {
                    val w = Settings.System.getFloat(cr, Settings.Global.WINDOW_ANIMATION_SCALE, 1.0f)
                    val t = Settings.System.getFloat(cr, Settings.Global.TRANSITION_ANIMATION_SCALE, 1.0f)
                    val a = Settings.System.getFloat(cr, Settings.Global.ANIMATOR_DURATION_SCALE, 1.0f)
                    prefs.savedOrigAnimScales = Triple(w, t, a)
                }
                val targetScale = if (prefs.perfProfile == PrefsManager.PROFILE_ESPORTS) 0.0f else 0.5f
                Settings.System.putFloat(cr, Settings.Global.WINDOW_ANIMATION_SCALE, targetScale)
                Settings.System.putFloat(cr, Settings.Global.TRANSITION_ANIMATION_SCALE, targetScale)
                Settings.System.putFloat(cr, Settings.Global.ANIMATOR_DURATION_SCALE, targetScale)
            } catch (_: Throwable) {
            }
        } else {
            restoreAnimations()
        }

        if (prefs.perfWifiLowLatency && screenOn) {
            try {
                if (wifiLock?.isHeld != true) {
                    val wm = context.applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
                    if (wm != null) {
                        val lockMode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                            WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                        } else {
                            @Suppress("DEPRECATION")
                            WifiManager.WIFI_MODE_FULL_HIGH_PERF
                        }
                        val lock = wm.createWifiLock(lockMode, "ParrotBoost:PerfWifi")
                        lock.setReferenceCounted(false)
                        lock.acquire()
                        wifiLock = lock
                    }
                }
            } catch (_: Throwable) {
            }
        } else {
            releaseWifiLock()
        }
    }

    fun onScreenOff() {
        releaseWifiLock()
    }

    fun restoreAll() {
        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
        restoreDnd(nm)
        restoreMasterSync()
        restoreBrightness()
        restoreAnimations()
        releaseWifiLock()
    }

    private fun restoreDnd(nm: NotificationManager?) {
        prefs.savedOrigDndFilter?.let { prev ->
            try {
                if (nm != null && nm.isNotificationPolicyAccessGranted) {
                    nm.setInterruptionFilter(prev)
                }
            } catch (_: Throwable) {
            }
        }
        prefs.savedOrigDndFilter = null
    }

    private fun restoreMasterSync() {
        prefs.savedOrigMasterSync?.let { prev ->
            try {
                ContentResolver.setMasterSyncAutomatically(prev)
            } catch (_: Throwable) {
            }
        }
        prefs.savedOrigMasterSync = null
    }

    private fun restoreBrightness() {
        prefs.savedOrigBrightnessMode?.let { prev ->
            try {
                if (Settings.System.canWrite(context)) {
                    Settings.System.putInt(
                        context.contentResolver,
                        Settings.System.SCREEN_BRIGHTNESS_MODE,
                        prev
                    )
                }
            } catch (_: Throwable) {
            }
        }
        prefs.savedOrigBrightnessMode = null
    }

    private fun restoreAnimations() {
        prefs.savedOrigAnimScales?.let { (w, t, a) ->
            try {
                if (Settings.System.canWrite(context)) {
                    val cr = context.contentResolver
                    Settings.System.putFloat(cr, Settings.Global.WINDOW_ANIMATION_SCALE, w)
                    Settings.System.putFloat(cr, Settings.Global.TRANSITION_ANIMATION_SCALE, t)
                    Settings.System.putFloat(cr, Settings.Global.ANIMATOR_DURATION_SCALE, a)
                }
            } catch (_: Throwable) {
            }
        }
        prefs.savedOrigAnimScales = null
    }

    private fun releaseWifiLock() {
        try {
            wifiLock?.let { if (it.isHeld) it.release() }
        } catch (_: Throwable) {
        }
        wifiLock = null
    }
}
