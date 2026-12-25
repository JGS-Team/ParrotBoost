package com.jgsteam.parrotboost.sync

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import androidx.core.app.NotificationCompat
import com.jgsteam.parrotboost.MainActivity
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.data.PrefsManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

class PcSyncCommandReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent?) {
        val action = intent?.action ?: return
        when (action) {
            ACTION_PC_CONNECTED -> {
                val wasConnected = PcSyncManager.isActivelyConnectedToPc()
                PrefsManager(context).pcSyncEnabled = true
                PcSyncManager.markPcConnected()
                if (!wasConnected) {
                    val openIntent = Intent(context, MainActivity::class.java).apply {
                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                        putExtra(EXTRA_OPEN_PC_SYNC, true)
                    }
                    try {
                        context.startActivity(openIntent)
                    } catch (_: Throwable) {
                    }
                }
            }
            ACTION_PC_DISCONNECTED -> {
                PcSyncManager.markPcDisconnected()
            }
            ACTION_EXPORT_PC_SYNC -> {
                PcSyncManager.markPcConnected()
                val pending = goAsync()
                CoroutineScope(Dispatchers.IO).launch {
                    try {
                        PcSyncManager.exportCatalogForPcSync(context.applicationContext)
                    } finally {
                        pending.finish()
                    }
                }
            }
            ACTION_REQUEST_REBOOT_PROMPT -> {
                PrefsManager(context).pendingPcRebootPrompt = true
                showRebootNotification(context)
                val openIntent = Intent(context, MainActivity::class.java).apply {
                    addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                    putExtra(EXTRA_REBOOT_PROMPT, true)
                }
                try {
                    context.startActivity(openIntent)
                } catch (_: Throwable) {
                }
            }
        }
    }

    private fun showRebootNotification(context: Context) {
        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val ch = NotificationChannel(
                CHANNEL_ID,
                context.getString(R.string.pc_sync_title),
                NotificationManager.IMPORTANCE_HIGH
            )
            nm.createNotificationChannel(ch)
        }
        val pi = PendingIntent.getActivity(
            context,
            4011,
            Intent(context, MainActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                putExtra(EXTRA_REBOOT_PROMPT, true)
            },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val notif = NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_topbar_logo)
            .setContentTitle(context.getString(R.string.pc_sync_reboot_title))
            .setContentText(context.getString(R.string.pc_sync_reboot_msg))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(pi)
            .build()
        try {
            nm.notify(4011, notif)
        } catch (_: SecurityException) {
        }
    }

    companion object {
        const val ACTION_PC_CONNECTED = "com.jgsteam.parrotboost.ACTION_PC_CONNECTED"
        const val ACTION_PC_DISCONNECTED = "com.jgsteam.parrotboost.ACTION_PC_DISCONNECTED"
        const val ACTION_EXPORT_PC_SYNC = "com.jgsteam.parrotboost.ACTION_EXPORT_PC_SYNC"
        const val ACTION_REQUEST_REBOOT_PROMPT = "com.jgsteam.parrotboost.ACTION_REQUEST_REBOOT_PROMPT"
        const val EXTRA_REBOOT_PROMPT = "extra_pc_reboot_prompt"
        const val EXTRA_OPEN_PC_SYNC = "extra_open_pc_sync"
        private const val CHANNEL_ID = "parrotboost_pc_sync"
    }
}
