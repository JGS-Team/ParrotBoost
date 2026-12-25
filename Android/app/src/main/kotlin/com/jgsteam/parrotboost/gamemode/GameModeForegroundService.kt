package com.jgsteam.parrotboost.gamemode

import android.app.ActivityManager
import android.app.AlarmManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.os.SystemClock
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.jgsteam.parrotboost.MainActivity
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.data.LocaleHelper
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.engine.ProcessKillerEngine
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

class GameModeForegroundService : Service() {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private lateinit var prefs: PrefsManager
    private lateinit var killer: ProcessKillerEngine
    private lateinit var envController: GameEnvironmentController

    private var boostLoopJob: Job? = null
    private var isScreenOn = true

    private val screenReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            when (intent?.action) {
                Intent.ACTION_SCREEN_OFF -> {
                    isScreenOn = false
                    stopBoostLoop()
                    envController.onScreenOff()
                }
                Intent.ACTION_SCREEN_ON -> {
                    isScreenOn = true
                    envController.syncEnvironment(screenOn = true)
                    startBoostLoop()
                }
            }
        }
    }

    override fun onCreate() {
        super.onCreate()
        prefs = PrefsManager(this)
        killer = ProcessKillerEngine(this, prefs)
        envController = GameEnvironmentController(this, prefs)
        runningInstance = this

        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_SCREEN_OFF)
            addAction(Intent.ACTION_SCREEN_ON)
        }
        ContextCompat.registerReceiver(this, screenReceiver, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            prefs.perfModeEnabled = false
            prefs.isBoostActive = false
            envController.restoreAll()
            stopBoostLoop()
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return START_NOT_STICKY
        }

        ensureLocalizedChannel()
        val notif = buildLocalizedNotification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIF_ID, notif, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIF_ID, notif)
        }

        envController.syncEnvironment()
        startBoostLoop()
        return START_STICKY
    }

    override fun onTaskRemoved(rootIntent: Intent?) {
        super.onTaskRemoved(rootIntent)
        if (!prefs.perfModeEnabled) return
        try {
            val restartIntent = Intent(applicationContext, GameModeForegroundService::class.java)
            val pi = PendingIntent.getForegroundService(
                applicationContext,
                RESTART_REQ_CODE,
                restartIntent,
                PendingIntent.FLAG_ONE_SHOT or PendingIntent.FLAG_IMMUTABLE
            )
            val am = getSystemService(Context.ALARM_SERVICE) as? AlarmManager
            am?.set(AlarmManager.ELAPSED_REALTIME, SystemClock.elapsedRealtime() + 600L, pi)
        } catch (_: Throwable) {
        }
    }

    override fun onDestroy() {
        if (runningInstance === this) runningInstance = null
        stopBoostLoop()
        envController.restoreAll()
        try {
            unregisterReceiver(screenReceiver)
        } catch (_: Throwable) {
        }
        scope.cancel()
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    fun refreshConfigAndNotification() {
        if (!prefs.perfModeEnabled) return
        envController.syncEnvironment()
        ensureLocalizedChannel()
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
        nm?.notify(NOTIF_ID, buildLocalizedNotification())
        stopBoostLoop()
        startBoostLoop()
    }

    private fun startBoostLoop() {
        if (!isScreenOn || boostLoopJob?.isActive == true) return

        val intervalMs = when (prefs.perfProfile) {
            PrefsManager.PROFILE_ESPORTS -> 20_000L
            PrefsManager.PROFILE_GAMING -> 35_000L
            else -> 60_000L
        }
        val ramThresholdPct = when (prefs.perfProfile) {
            PrefsManager.PROFILE_ESPORTS -> 55
            PrefsManager.PROFILE_GAMING -> 65
            else -> 75
        }

        boostLoopJob = scope.launch {
            while (isActive && isScreenOn) {
                val memLow = isRamAboveThresholdOrLow(ramThresholdPct)
                val shouldSweep = prefs.perfAutoPurge || prefs.perfOemOptimizer || (prefs.perfRamGuard && memLow)
                if (shouldSweep) {
                    killer.cleanRamBackgroundSweep()
                }
                delay(intervalMs)
            }
        }
    }

    private fun stopBoostLoop() {
        boostLoopJob?.cancel()
        boostLoopJob = null
    }

    private fun isRamAboveThresholdOrLow(thresholdPct: Int): Boolean {
        val am = getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager ?: return false
        val info = ActivityManager.MemoryInfo()
        am.getMemoryInfo(info)
        if (info.lowMemory) return true
        if (info.totalMem <= 0L) return false
        val usedPct = (((info.totalMem - info.availMem) * 100L) / info.totalMem).toInt().coerceIn(0, 100)
        return usedPct >= thresholdPct
    }

    private fun ensureLocalizedChannel() {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager ?: return
        val locCtx = LocaleHelper.wrapContext(this)
        val ch = NotificationChannel(
            CHANNEL_ID,
            locCtx.getString(R.string.perf_notif_title),
            NotificationManager.IMPORTANCE_LOW
        ).apply {
            setShowBadge(false)
            enableVibration(false)
            setSound(null, null)
        }
        nm.createNotificationChannel(ch)
    }

    private fun buildLocalizedNotification(): Notification {
        val locCtx = LocaleHelper.wrapContext(this)
        val profileName = when (prefs.perfProfile) {
            PrefsManager.PROFILE_ESPORTS -> locCtx.getString(R.string.perf_profile_esports)
            PrefsManager.PROFILE_GAMING -> locCtx.getString(R.string.perf_profile_gaming)
            else -> locCtx.getString(R.string.perf_profile_balanced)
        }

        val openIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        val stopIntent = PendingIntent.getService(
            this,
            1,
            Intent(this, GameModeForegroundService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_nav_gamemode)
            .setContentTitle(locCtx.getString(R.string.perf_notif_title))
            .setContentText(locCtx.getString(R.string.perf_notif_body, profileName))
            .setOngoing(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setContentIntent(openIntent)
            .addAction(0, locCtx.getString(R.string.perf_notif_stop), stopIntent)
            .build()
    }

    companion object {
        private const val CHANNEL_ID = "parrotboost_performance"
        private const val NOTIF_ID = 1092
        private const val RESTART_REQ_CODE = 1093
        const val ACTION_STOP = "com.jgsteam.parrotboost.ACTION_STOP_PERF"

        @Volatile
        var runningInstance: GameModeForegroundService? = null
            private set

        fun start(context: Context) {
            ContextCompat.startForegroundService(
                context,
                Intent(context, GameModeForegroundService::class.java)
            )
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, GameModeForegroundService::class.java))
        }

        fun refreshLiveNotification() {
            runningInstance?.refreshConfigAndNotification()
        }
    }
}
