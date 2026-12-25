package com.jgsteam.parrotboost.ui.dashboard

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.media.AudioAttributes
import android.media.MediaPlayer
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.util.TypedValue
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.content.ContextCompat
import androidx.fragment.app.Fragment
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.FragmentDashboardBinding
import com.jgsteam.parrotboost.engine.ProcessKillerEngine
import com.jgsteam.parrotboost.gamemode.GameEnvironmentController
import com.jgsteam.parrotboost.gamemode.GameModeForegroundService
import com.jgsteam.parrotboost.hardware.HardwareSpecsProvider
import com.jgsteam.parrotboost.hardware.LiveTelemetryProvider
import com.jgsteam.parrotboost.hardware.LiveTelemetrySnapshot
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Locale

class DashboardFragment : Fragment() {

    private var _binding: FragmentDashboardBinding? = null
    private val binding get() = _binding!!

    private lateinit var prefs: PrefsManager
    private lateinit var killer: ProcessKillerEngine
    private lateinit var telemetry: LiveTelemetryProvider
    private var isBoostingNow = false

    private val prefListener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key == PrefsManager.KEY_BOOST_ACTIVE || key == PrefsManager.KEY_PERF_ENABLED) {
            _binding?.root?.post { renderBoostState() }
        }
    }

    private val notifPermLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) {
        if (prefs.perfModeEnabled) {
            GameModeForegroundService.start(requireContext())
        }
    }

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentDashboardBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)
        val ctx = requireContext()
        prefs = PrefsManager(ctx)
        killer = ProcessKillerEngine(ctx, prefs)
        telemetry = LiveTelemetryProvider(ctx, prefs)

        renderBoostState()
        loadDeviceSpecs()

        binding.btnBoostContainer.setOnClickListener {
            if (isBoostingNow) return@setOnClickListener
            if (prefs.isBoostActive) {
                (activity as? com.jgsteam.parrotboost.MainActivity)?.showBusyOverlay(R.string.busy_restoring)
                viewLifecycleOwner.lifecycleScope.launch {
                    try {
                        withContext(Dispatchers.IO) {
                            prefs.isBoostActive = false
                            prefs.perfModeEnabled = false
                            GameModeForegroundService.stop(requireContext())
                            GameEnvironmentController(requireContext().applicationContext, prefs).restoreAll()
                        }
                    } finally {
                        (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                        if (_binding != null) renderBoostState()
                    }
                }
            } else {
                triggerBoost()
            }
        }

        prefs.registerListener(prefListener)

        viewLifecycleOwner.lifecycleScope.launch {
            viewLifecycleOwner.repeatOnLifecycle(Lifecycle.State.STARTED) {
                while (isActive) {
                    val snap = withContext(Dispatchers.IO) { telemetry.readSnapshot() }
                    bindTelemetry(snap)
                    delay(2000L)
                }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        telemetry.invalidateCache()
        renderBoostState()
        viewLifecycleOwner.lifecycleScope.launch {
            val snap = withContext(Dispatchers.IO) { telemetry.readSnapshot() }
            bindTelemetry(snap)
        }
    }

    override fun onDestroyView() {
        prefs.unregisterListener(prefListener)
        super.onDestroyView()
        _binding = null
    }

    private fun renderBoostState() {
        if (_binding == null) return
        if (prefs.isBoostActive) {
            binding.btnBoostContainer.setBackgroundResource(R.drawable.bg_boost_circle_active)
            binding.tvBoostLabel.setText(R.string.btn_slow_down)
            binding.tvBoostLabel.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15.5f)
        } else {
            binding.btnBoostContainer.setBackgroundResource(R.drawable.bg_boost_circle_ready)
            binding.tvBoostLabel.setText(R.string.btn_boost)
            binding.tvBoostLabel.setTextSize(TypedValue.COMPLEX_UNIT_SP, 19f)
        }
    }

    private fun promptAccessibilityPermission() {
        if (!isAdded) return
        MaterialAlertDialogBuilder(requireContext())
            .setTitle(R.string.acc_perm_needed_title)
            .setMessage(R.string.acc_perm_needed_msg)
            .setNegativeButton(R.string.apps_btn_cancel, null)
            .setPositiveButton(R.string.apps_btn_confirm) { _, _ ->
                prefs.autoForceStopEnabled = true
                try {
                    startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                } catch (_: Throwable) {
                }
            }
            .show()
    }

    private fun playBoostSound(appCtx: Context) {
        try {
            val mp = MediaPlayer.create(appCtx, R.raw.parrot) ?: return
            mp.setAudioAttributes(
                AudioAttributes.Builder()
                    .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                    .setUsage(AudioAttributes.USAGE_ASSISTANCE_SONIFICATION)
                    .build()
            )
            mp.setOnCompletionListener { it.release() }
            mp.setOnErrorListener { player, _, _ ->
                player.release()
                true
            }
            mp.start()
        } catch (_: Throwable) {
        }
    }

    private fun triggerBoost() {
        isBoostingNow = true
        val appCtx = requireContext().applicationContext
        (activity as? com.jgsteam.parrotboost.MainActivity)?.showBusyOverlay(R.string.busy_boosting)
        binding.btnBoostContainer.animate().scaleX(0.94f).scaleY(0.94f).setDuration(110).withEndAction {
            if (_binding != null) {
                binding.btnBoostContainer.animate().scaleX(1f).scaleY(1f).setDuration(150).start()
            }
        }.start()

        viewLifecycleOwner.lifecycleScope.launch {
            var needsPerm = false
            try {
                val res = killer.executeBoost()
                needsPerm = res.needsAccessibilityPermission
                if (!needsPerm) {
                    prefs.perfModeEnabled = true
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
                        ContextCompat.checkSelfPermission(appCtx, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                    ) {
                        if (isAdded) {
                            notifPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                        } else {
                            GameModeForegroundService.start(appCtx)
                        }
                    } else {
                        GameModeForegroundService.start(appCtx)
                    }
                }
            } finally {
                isBoostingNow = false
                (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                telemetry.invalidateCache()
                if (_binding != null) {
                    renderBoostState()
                    val snap = withContext(Dispatchers.IO) { telemetry.readSnapshot() }
                    bindTelemetry(snap)
                }
                if (needsPerm) {
                    promptAccessibilityPermission()
                } else if (prefs.isBoostActive) {
                    playBoostSound(appCtx)
                }
            }
        }
    }

    private fun bindTelemetry(snap: LiveTelemetrySnapshot) {
        if (_binding == null) return
        binding.pbCpu.progress = snap.cpuPercent
        binding.tvCpuLive.text = "${snap.cpuPercent}%"

        binding.pbRam.progress = snap.ramUsedPercent
        binding.tvRamPct.text = "RAM ${snap.ramUsedPercent}%"
        val usedGb = snap.ramUsedMb / 1024f
        val totalGb = snap.ramTotalMb / 1024f
        binding.tvRamLive.text = String.format(Locale.US, "%.1f / %.1f GB", usedGb, totalGb)

        binding.pbDisk.progress = snap.diskUsedPercent
        binding.tvDiskPct.text = getString(R.string.perf_disk_pct, snap.diskUsedPercent)
        binding.tvDiskLive.text = String.format(Locale.US, "%.1f / %.1f GB", snap.diskUsedGb, snap.diskTotalGb)

        binding.tvActiveAppsLabel.text = "${getString(R.string.perf_active_apps_label)}:"
        binding.tvActiveAppsLive.text = snap.activeAppsCount.toString()
    }

    private fun loadDeviceSpecs() {
        viewLifecycleOwner.lifecycleScope.launch {
            val specs = withContext(Dispatchers.IO) {
                HardwareSpecsProvider.readDeviceSpecs(requireContext(), prefs)
            }
            if (_binding == null) return@launch

            binding.tvSpecCpu.text = "CPU: ${specs.cpuDescription}"
            binding.tvSpecGpu.text = "GPU: ${specs.gpuDescription}"
            binding.tvSpecRam.text = "RAM: ${HardwareSpecsProvider.formatBytesGb(specs.ramTotalBytes)}"

            val intVol = specs.internalStorage
            binding.tvSpecStorage.text = "Storage: ${HardwareSpecsProvider.formatBytesGb(intVol.totalBytes)} (${HardwareSpecsProvider.formatBytesGb(intVol.freeBytes)} free)"

            val sdVol = specs.sdCardStorage
            if (sdVol != null) {
                binding.layoutSdCard.visibility = View.VISIBLE
                binding.tvSpecSdCard.text = "${sdVol.label}: ${HardwareSpecsProvider.formatBytesGb(sdVol.totalBytes)} (${HardwareSpecsProvider.formatBytesGb(sdVol.freeBytes)} free)"
            } else {
                binding.layoutSdCard.visibility = View.GONE
            }

            binding.tvSpecDisplay.text = "Display: ${specs.displayDescription}"
            binding.tvSpecDevice.text = "System: ${specs.deviceDescription}"
        }
    }
}
