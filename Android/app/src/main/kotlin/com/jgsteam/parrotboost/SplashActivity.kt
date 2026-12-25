package com.jgsteam.parrotboost

import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import com.jgsteam.parrotboost.data.PrefsManager
import com.jgsteam.parrotboost.databinding.ActivitySplashBinding
import com.jgsteam.parrotboost.hardware.HardwareSpecsProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class SplashActivity : AppCompatActivity() {

    private lateinit var binding: ActivitySplashBinding

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivitySplashBinding.inflate(layoutInflater)
        setContentView(binding.root)

        binding.splashContent.alpha = 0f
        binding.splashContent.animate().alpha(1f).setDuration(180L).start()

        lifecycleScope.launch {
            val specsWarmup = async(Dispatchers.IO) {
                try {
                    HardwareSpecsProvider.readDeviceSpecs(applicationContext, PrefsManager(applicationContext))
                } catch (_: Throwable) {
                }
            }
            delay(450L)
            specsWarmup.await()
            if (!isFinishing && !isDestroyed) {
                startActivity(Intent(this@SplashActivity, MainActivity::class.java))
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                    overrideActivityTransition(
                        OVERRIDE_TRANSITION_OPEN,
                        android.R.anim.fade_in,
                        android.R.anim.fade_out
                    )
                } else {
                    @Suppress("DEPRECATION")
                    overridePendingTransition(android.R.anim.fade_in, android.R.anim.fade_out)
                }
                finish()
            }
        }
    }
}
