package com.jgsteam.parrotboost

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.fragment.app.Fragment
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.ActivityMainBinding
import com.jgsteam.parrotboost.engine.RootShellHelper
import com.jgsteam.parrotboost.sync.PcSyncCommandReceiver
import com.jgsteam.parrotboost.sync.PcSyncManager
import com.jgsteam.parrotboost.ui.apps.AppManagerFragment
import com.jgsteam.parrotboost.ui.dashboard.DashboardFragment
import com.jgsteam.parrotboost.ui.gamemode.GameModeFragment
import com.jgsteam.parrotboost.ui.settings.SettingsFragment
import com.jgsteam.parrotboost.ui.sync.PcSyncFragment
import java.lang.ref.WeakReference

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private var currentTabId: Int = R.id.nav_dashboard
    private var isInPcSyncScreen: Boolean = false

    private val uiHandler = Handler(Looper.getMainLooper())
    private val heartbeatWatchRunnable = object : Runnable {
        override fun run() {
            PcSyncManager.checkHeartbeatTimeout()
            updatePcLockOverlay(PcSyncManager.isActivelyConnectedToPc())
            uiHandler.postDelayed(this, 2000L)
        }
    }

    private val pcConnectionListener: (Boolean) -> Unit = { connected ->
        uiHandler.post {
            updatePcLockOverlay(connected)
            if (!connected && PrefsManager(this).pcSyncEnabled) {
                openPcSyncScreen()
            }
        }
    }

    private val usbDisconnectReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            val action = intent?.action ?: return
            if (action == Intent.ACTION_POWER_DISCONNECTED) {
                PcSyncManager.markPcDisconnected()
            } else if (action == "android.hardware.usb.action.USB_STATE") {
                val connected = intent.getBooleanExtra("connected", true)
                if (!connected) {
                    PcSyncManager.markPcDisconnected()
                }
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        activeRef = WeakReference(this)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        PcSyncManager.registerConnectionListener(pcConnectionListener)

        val usbFilter = IntentFilter().apply {
            addAction(Intent.ACTION_POWER_DISCONNECTED)
            addAction("android.hardware.usb.action.USB_STATE")
        }
        ContextCompat.registerReceiver(this, usbDisconnectReceiver, usbFilter, ContextCompat.RECEIVER_NOT_EXPORTED)

        currentTabId = savedInstanceState?.getInt(STATE_TAB_ID) ?: R.id.nav_dashboard
        isInPcSyncScreen = savedInstanceState?.getBoolean(STATE_PC_SYNC) ?: false

        binding.bottomNav.setOnItemSelectedListener { item ->
            isInPcSyncScreen = false
            switchToTab(item.itemId, force = true)
            true
        }

        if (intent?.getBooleanExtra(PcSyncCommandReceiver.EXTRA_OPEN_PC_SYNC, false) == true) {
            openPcSyncScreen()
        } else if (savedInstanceState == null) {
            binding.bottomNav.selectedItemId = currentTabId
            switchToTab(currentTabId, force = true)
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        if (intent.getBooleanExtra(PcSyncCommandReceiver.EXTRA_OPEN_PC_SYNC, false)) {
            openPcSyncScreen()
        }
        if (intent.getBooleanExtra(PcSyncCommandReceiver.EXTRA_REBOOT_PROMPT, false)) {
            PrefsManager(this).pendingPcRebootPrompt = true
            checkPendingRebootPrompt()
        }
        updatePcLockOverlay(PcSyncManager.isActivelyConnectedToPc())
    }

    override fun onResume() {
        super.onResume()
        activeRef = WeakReference(this)
        uiHandler.removeCallbacks(heartbeatWatchRunnable)
        uiHandler.post(heartbeatWatchRunnable)
        updatePcLockOverlay(PcSyncManager.isActivelyConnectedToPc())
        checkPendingRebootPrompt()
    }

    override fun onPause() {
        uiHandler.removeCallbacks(heartbeatWatchRunnable)
        super.onPause()
    }

    override fun onDestroy() {
        uiHandler.removeCallbacks(heartbeatWatchRunnable)
        PcSyncManager.unregisterConnectionListener(pcConnectionListener)
        try {
            unregisterReceiver(usbDisconnectReceiver)
        } catch (_: Throwable) {
        }
        if (activeRef?.get() === this) {
            activeRef = null
        }
        super.onDestroy()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putInt(STATE_TAB_ID, currentTabId)
        outState.putBoolean(STATE_PC_SYNC, isInPcSyncScreen)
    }

    fun openPcSyncScreen() {
        isInPcSyncScreen = true
        currentTabId = R.id.nav_settings
        supportFragmentManager.beginTransaction()
            .replace(R.id.fragmentContainer, PcSyncFragment())
            .commitAllowingStateLoss()
    }

    fun navigateBackFromPcSync() {
        isInPcSyncScreen = false
        currentTabId = R.id.nav_settings
        binding.bottomNav.selectedItemId = R.id.nav_settings
        switchToTab(R.id.nav_settings, force = true)
    }

    private fun updatePcLockOverlay(connected: Boolean) {
        binding.layoutPcConnectedLock.visibility = if (connected) View.VISIBLE else View.GONE
    }

    fun showBusyOverlay(messageResId: Int) {
        uiHandler.post {
            if (!isFinishing && !isDestroyed) {
                binding.tvBusyTitle.setText(R.string.busy_title)
                binding.tvBusyMessage.setText(messageResId)
                binding.layoutBusyOverlay.visibility = View.VISIBLE
            }
        }
    }

    fun hideBusyOverlay() {
        uiHandler.post {
            if (!isFinishing && !isDestroyed) {
                binding.layoutBusyOverlay.visibility = View.GONE
            }
        }
    }

    private fun checkPendingRebootPrompt() {
        val prefs = PrefsManager(this)
        if (!prefs.pendingPcRebootPrompt) return
        prefs.pendingPcRebootPrompt = false
        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.pc_sync_reboot_title)
            .setMessage(R.string.pc_sync_reboot_msg)
            .setNegativeButton(R.string.apps_btn_cancel, null)
            .setPositiveButton(R.string.pc_sync_reboot_now) { _, _ ->
                if (!RootShellHelper.tryRootShellCommand("svc power reboot || reboot")) {
                    try {
                        startActivity(Intent(android.provider.Settings.ACTION_DEVICE_INFO_SETTINGS))
                    } catch (_: Throwable) {
                    }
                }
            }
            .show()
    }

    private fun switchToTab(tabId: Int, force: Boolean = false) {
        if (!force && !isInPcSyncScreen && tabId == currentTabId && supportFragmentManager.findFragmentById(R.id.fragmentContainer) != null) {
            return
        }
        currentTabId = tabId
        val fragment: Fragment = when (tabId) {
            R.id.nav_gamemode -> GameModeFragment()
            R.id.nav_apps -> AppManagerFragment()
            R.id.nav_settings -> SettingsFragment()
            else -> DashboardFragment()
        }
        supportFragmentManager.beginTransaction()
            .replace(R.id.fragmentContainer, fragment)
            .commitAllowingStateLoss()
    }

    companion object {
        private const val STATE_TAB_ID = "selected_tab_id"
        private const val STATE_PC_SYNC = "in_pc_sync_screen"

        @Volatile
        private var activeRef: WeakReference<MainActivity>? = null

        fun captureFrozenScreen(): Bitmap? {
            val act = activeRef?.get() ?: return null
            if (act.isFinishing || act.isDestroyed) return null
            val decor = act.window?.decorView ?: return null
            val w = decor.width
            val h = decor.height
            if (w <= 0 || h <= 0) return null
            return try {
                val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
                val canvas = Canvas(bmp)
                decor.draw(canvas)
                bmp
            } catch (_: Throwable) {
                null
            }
        }
    }
}
