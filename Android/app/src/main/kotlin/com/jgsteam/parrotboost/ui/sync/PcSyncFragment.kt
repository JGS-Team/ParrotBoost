package com.jgsteam.parrotboost.ui.sync

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.Settings
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.Toast
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.jgsteam.parrotboost.MainActivity
import com.jgsteam.parrotboost.R
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.FragmentPcSyncBinding
import com.jgsteam.parrotboost.sync.PcSyncManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class PcSyncFragment : Fragment() {

    private var _binding: FragmentPcSyncBinding? = null
    private val binding get() = _binding!!

    private lateinit var prefs: PrefsManager
    private var suppressSwitch = false
    private var exportingNow = false

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentPcSyncBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)
        prefs = PrefsManager(requireContext())

        binding.btnPcSyncBack.setOnClickListener {
            (activity as? MainActivity)?.navigateBackFromPcSync()
        }

        binding.btnOpenDevOptions.setOnClickListener {
            val ctx = requireContext()
            val enabled = PcSyncManager.tryEnableDeveloperOptions(ctx)
            if (enabled) {
                try {
                    startActivity(PcSyncManager.buildDeveloperSettingsIntent())
                    return@setOnClickListener
                } catch (_: Throwable) {
                }
            }
            Toast.makeText(ctx, R.string.pc_sync_dev_opts_toast, Toast.LENGTH_LONG).show()
            try {
                startActivity(Intent(Settings.ACTION_DEVICE_INFO_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            } catch (_: Throwable) {
                try {
                    startActivity(Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                } catch (_: Throwable) {
                }
            }
        }

        binding.btnSaveLocalBackup.setOnClickListener {
            binding.btnSaveLocalBackup.isEnabled = false
            val appCtx = requireContext().applicationContext
            viewLifecycleOwner.lifecycleScope.launch {
                val saved = withContext(Dispatchers.IO) {
                    PcSyncManager.saveBackupSnapshotToPhone(appCtx)
                }
                if (_binding != null) {
                    binding.btnSaveLocalBackup.isEnabled = true
                    val msg = if (saved != null) getString(R.string.pc_sync_backup_saved, saved) else "Backup error"
                    Toast.makeText(requireContext(), msg, Toast.LENGTH_LONG).show()
                }
            }
        }

        binding.switchPcSyncMaster.setOnCheckedChangeListener { _, checked ->
            if (suppressSwitch) return@setOnCheckedChangeListener
            if (!checked) {
                prefs.pcSyncEnabled = false
                PcSyncManager.markPcDisconnected()
                refreshState()
                return@setOnCheckedChangeListener
            }

            val support = PcSyncManager.evaluateDeviceSupport()
            if (!support.isSupported) {
                suppressSwitch = true
                binding.switchPcSyncMaster.isChecked = false
                suppressSwitch = false
                prefs.pcSyncEnabled = false
                showUnsupportedDialog(support.manufacturer, support.androidVersion)
                refreshState()
                return@setOnCheckedChangeListener
            }

            prefs.pcSyncEnabled = true
            startLiveSyncPreparation()
        }

        refreshState()
        if (prefs.pcSyncEnabled && !exportingNow) {
            startLiveSyncPreparation()
        }
    }

    override fun onResume() {
        super.onResume()
        refreshState()
    }

    override fun onDestroyView() {
        super.onDestroyView()
        _binding = null
    }

    private fun startLiveSyncPreparation() {
        if (exportingNow || _binding == null) return
        exportingNow = true
        val appCtx = requireContext().applicationContext
        binding.pbPcSyncExport.visibility = View.VISIBLE
        binding.pbPcSyncExport.progress = 5
        binding.tvPcSyncLiveState.text = getString(R.string.pc_sync_preparing_progress, 0, 100)

        viewLifecycleOwner.lifecycleScope.launch {
            withContext(Dispatchers.IO) {
                PcSyncManager.tryEnableUsbDebugging(appCtx)
                PcSyncManager.exportCatalogForPcSync(appCtx) { done, total ->
                    val pct = ((done * 100f) / total.coerceAtLeast(1)).toInt().coerceIn(5, 100)
                    binding.root.post {
                        val b = _binding ?: return@post
                        b.pbPcSyncExport.progress = pct
                        b.tvPcSyncLiveState.text = getString(R.string.pc_sync_preparing_progress, done, total)
                    }
                }
            }
            exportingNow = false
            if (_binding != null) {
                binding.pbPcSyncExport.visibility = View.GONE
                refreshState()
            }
        }
    }

    private fun refreshState() {
        val b = _binding ?: return
        val ctx = requireContext()
        val enabled = prefs.pcSyncEnabled
        suppressSwitch = true
        b.switchPcSyncMaster.isChecked = enabled
        suppressSwitch = false

        if (exportingNow) return
        b.tvPcSyncLiveState.setText(
            when {
                !enabled -> R.string.pc_sync_status_off
                PcSyncManager.isUsbDebuggingEnabled(ctx) -> R.string.pc_sync_status_ready
                else -> R.string.pc_sync_status_waiting_adb
            }
        )
    }

    private fun showUnsupportedDialog(brand: String, androidVer: String) {
        if (!isAdded) return
        MaterialAlertDialogBuilder(requireContext())
            .setTitle(R.string.pc_sync_unsupported_title)
            .setMessage(getString(R.string.pc_sync_unsupported_msg, brand, androidVer))
            .setNegativeButton(R.string.apps_btn_cancel, null)
            .setPositiveButton(R.string.pc_sync_request_support) { _, _ ->
                try {
                    startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(PcSyncManager.SUPPORT_ISSUES_URL)))
                } catch (_: Throwable) {
                }
            }
            .show()
    }
}
