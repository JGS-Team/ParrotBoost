package com.jgsteam.parrotboost.gamemode

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.jgsteam.parrotboost.data.PrefsManager

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        val action = intent?.action ?: return
        if (action != Intent.ACTION_BOOT_COMPLETED && action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        val prefs = PrefsManager(context)
        if (prefs.perfModeEnabled) {
            try {
                GameModeForegroundService.start(context)
            } catch (_: Throwable) {
            }
        }
    }
}
