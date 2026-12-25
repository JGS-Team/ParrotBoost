package com.jgsteam.parrotboost.ui.gamemode

import android.Manifest
import android.app.NotificationManager
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.content.ContextCompat
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.FragmentGamemodeBinding
import com.jgsteam.parrotboost.engine.ProcessKillerEngine
import com.jgsteam.parrotboost.gamemode.GameEnvironmentController
import com.jgsteam.parrotboost.gamemode.GameModeForegroundService
import kotlinx.coroutines.launch

class GameModeFragment : Fragment() {

    private var _binding: FragmentGamemodeBinding? = null
    private val binding get() = _binding!!

    private lateinit var prefs: PrefsManager
    private lateinit var killer: ProcessKillerEngine
    private var suppressSwitchCallbacks = false

    private val prefListener = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key == PrefsManager.KEY_PERF_ENABLED || key == PrefsManager.KEY_BOOST_ACTIVE) {
            _binding?.root?.post { syncUiFromPrefs() }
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
        _binding = FragmentGamemodeBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)
        val ctx = requireContext()
        prefs = PrefsManager(ctx)
        killer = ProcessKillerEngine(ctx, prefs)

        syncUiFromPrefs()
        setupListeners()
        prefs.registerListener(prefListener)
    }

    override fun onResume() {
        super.onResume()
        syncUiFromPrefs()
        if (prefs.perfModeEnabled) {
            GameModeForegroundService.refreshLiveNotification()
        }
    }

    override fun onDestroyView() {
        prefs.unregisterListener(prefListener)
        super.onDestroyView()
        _binding = null
    }

    private fun syncUiFromPrefs() {
        if (_binding == null) return
        suppressSwitchCallbacks = true
        try {
            binding.switchPerfMaster.isChecked = prefs.perfModeEnabled

            val profileBtnId = when (prefs.perfProfile) {
                PrefsManager.PROFILE_BALANCED -> R.id.btnProfileBalanced
                PrefsManager.PROFILE_ESPORTS -> R.id.btnProfileEsports
                else -> R.id.btnProfileGaming
            }
            binding.togglePerfProfile.check(profileBtnId)

            binding.switchAutoPurge.isChecked = prefs.perfAutoPurge
            binding.switchRamGuard.isChecked = prefs.perfRamGuard
            binding.switchOemOptimizer.isChecked = prefs.perfOemOptimizer
            binding.switchPauseSync.isChecked = prefs.perfPauseSync
            val nm = requireContext().getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
            binding.switchFastAnimations.isChecked =
                prefs.perfFastAnimations && Settings.System.canWrite(requireContext())
            binding.switchWifiLowLatency.isChecked = prefs.perfWifiLowLatency
            binding.switchDnd.isChecked =
                prefs.perfDnd && (nm?.isNotificationPolicyAccessGranted == true)
            binding.switchBrightness.isChecked =
                prefs.perfLockBrightness && Settings.System.canWrite(requireContext())

            updateStatusText()
        } finally {
            suppressSwitchCallbacks = false
        }
    }

    private fun updateStatusText() {
        val ctx = requireContext()
        if (prefs.perfModeEnabled) {
            val profileName = when (prefs.perfProfile) {
                PrefsManager.PROFILE_BALANCED -> getString(R.string.perf_profile_balanced)
                PrefsManager.PROFILE_ESPORTS -> getString(R.string.perf_profile_esports)
                else -> getString(R.string.perf_profile_gaming)
            }
            binding.tvPerfStatus.text = getString(R.string.perf_status_on, profileName)
            binding.tvPerfStatus.setTextColor(ContextCompat.getColor(ctx, R.color.pb_accent))
        } else {
            binding.tvPerfStatus.setText(R.string.perf_status_off)
            binding.tvPerfStatus.setTextColor(ContextCompat.getColor(ctx, R.color.pb_text_secondary))
        }
    }

    private fun ensureWriteSettingsOrPrompt(): Boolean {
        val ctx = requireContext()
        if (Settings.System.canWrite(ctx)) return true
        try {
            val intent = Intent(Settings.ACTION_MANAGE_WRITE_SETTINGS).apply {
                data = Uri.parse("package:${ctx.packageName}")
            }
            startActivity(intent)
        } catch (_: Throwable) {
        }
        return false
    }

    private fun setupListeners() {
        binding.switchPerfMaster.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfModeEnabled = checked
            if (checked) {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
                    ContextCompat.checkSelfPermission(requireContext(), Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                ) {
                    notifPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                } else {
                    GameModeForegroundService.start(requireContext())
                }
            } else {
                prefs.isBoostActive = false
                GameModeForegroundService.stop(requireContext())
                GameEnvironmentController(requireContext().applicationContext, prefs).restoreAll()
            }
            updateStatusText()
        }

        binding.btnCleanRam.setOnClickListener {
            binding.btnCleanRam.isEnabled = false
            (activity as? com.jgsteam.parrotboost.MainActivity)?.showBusyOverlay(R.string.busy_cleaning_ram)
            viewLifecycleOwner.lifecycleScope.launch {
                try {
                    val res = killer.executeInteractiveCleanRam()
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                    if (_binding != null) {
                        if (res.needsAccessibilityPermission) {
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
                        } else {
                            Toast.makeText(
                                requireContext(),
                                R.string.perf_ram_cleaned,
                                Toast.LENGTH_SHORT
                            ).show()
                        }
                    }
                } finally {
                    (activity as? com.jgsteam.parrotboost.MainActivity)?.hideBusyOverlay()
                    if (_binding != null) {
                        binding.btnCleanRam.isEnabled = true
                    }
                }
            }
        }

        binding.togglePerfProfile.addOnButtonCheckedListener { _, checkedId, isChecked ->
            if (!isChecked || suppressSwitchCallbacks) return@addOnButtonCheckedListener
            val targetProfile = when (checkedId) {
                R.id.btnProfileBalanced -> PrefsManager.PROFILE_BALANCED
                R.id.btnProfileEsports -> PrefsManager.PROFILE_ESPORTS
                else -> PrefsManager.PROFILE_GAMING
            }
            if (prefs.perfProfile != targetProfile) {
                prefs.perfProfile = targetProfile
                when (targetProfile) {
                    PrefsManager.PROFILE_BALANCED -> {
                        prefs.perfAutoPurge = false
                        prefs.perfRamGuard = true
                        prefs.perfOemOptimizer = true
                        prefs.perfPauseSync = false
                        prefs.perfWifiLowLatency = false
                    }
                    PrefsManager.PROFILE_GAMING -> {
                        prefs.perfAutoPurge = true
                        prefs.perfRamGuard = true
                        prefs.perfOemOptimizer = true
                        prefs.perfPauseSync = true
                        prefs.perfWifiLowLatency = true
                    }
                    PrefsManager.PROFILE_ESPORTS -> {
                        prefs.perfAutoPurge = true
                        prefs.perfRamGuard = true
                        prefs.perfOemOptimizer = true
                        prefs.perfPauseSync = true
                        prefs.perfWifiLowLatency = true
                    }
                }
                syncUiFromPrefs()
                GameModeForegroundService.refreshLiveNotification()
            }
        }

        binding.switchAutoPurge.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfAutoPurge = checked
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchRamGuard.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfRamGuard = checked
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchOemOptimizer.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfOemOptimizer = checked
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchPauseSync.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfPauseSync = checked
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchFastAnimations.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfFastAnimations = checked
            if (checked) {
                ensureWriteSettingsOrPrompt()
            }
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchWifiLowLatency.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfWifiLowLatency = checked
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchDnd.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfDnd = checked
            if (checked) {
                val nm = requireContext().getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
                if (nm != null && !nm.isNotificationPolicyAccessGranted) {
                    try {
                        startActivity(Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS))
                    } catch (_: Throwable) {
                    }
                }
            }
            GameModeForegroundService.refreshLiveNotification()
        }

        binding.switchBrightness.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitchCallbacks) return@setOnCheckedChangeListener
            prefs.perfLockBrightness = checked
            if (checked) {
                ensureWriteSettingsOrPrompt()
            }
            GameModeForegroundService.refreshLiveNotification()
        }
    }
}
