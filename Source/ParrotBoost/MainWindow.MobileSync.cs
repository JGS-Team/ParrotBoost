using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace ParrotBoost;

public partial class MainWindow
{
	private sealed class MobileAppEntry
	{
		public string PackageName { get; init; } = string.Empty;
		public string Label { get; init; } = string.Empty;
		public string Category { get; init; } = "USER"; // CORE_PROTECTED, SAFE_DEBLOAT, CAUTION, USER
		public string Description { get; init; } = string.Empty;
		public bool IsSystem { get; init; }
		public bool Enabled { get; init; } = true;
		public string ApkPath { get; init; } = string.Empty;
		public string? LocalIconPath { get; set; }
		public bool IsSelected { get; set; }
	}

	private sealed class MobileDeviceProfile
	{
		public string Serial { get; init; } = string.Empty;
		public string Manufacturer { get; init; } = string.Empty;
		public string Brand { get; init; } = string.Empty;
		public string Model { get; init; } = string.Empty;
		public string AndroidVersion { get; init; } = string.Empty;
		public int SdkInt { get; init; }
		public bool IsSupportedBrand { get; init; }
		public bool IsSupportedAndroid { get; init; }
		public bool IsSupported => IsSupportedBrand && IsSupportedAndroid;
		public bool HasParrotBoostMobile { get; init; }
		public string MobilePackageName { get; init; } = "com.jgsteam.parrotboost";
	}

	private static readonly Regex SafePackageRegex = new(@"^[a-zA-Z0-9_.]+$", RegexOptions.Compiled);

	internal static readonly string[] SupportedAndroidBrands =
	{
		"samsung", "google", "lenovo", "poco", "xiaomi", "redmi",
		"oppo", "honor", "vivo", "realme", "huawei", "nothing",
		"oneplus", "motorola", "sony", "lge", "lg", "asus",
		"zte", "nokia", "hmd", "tecno", "infinix", "meizu"
	};

	private static readonly HashSet<string> CoreProtectedPackagesDesktop = new(StringComparer.OrdinalIgnoreCase)
	{
		"android", "com.android.systemui", "com.android.settings", "com.android.shell",
		"com.android.packageinstaller", "com.google.android.packageinstaller",
		"com.samsung.android.packageinstaller", "com.miui.packageinstaller",
		"com.android.permissioncontroller", "com.google.android.permissioncontroller",
		"com.samsung.android.permissioncontroller", "com.android.providers.settings",
		"com.android.providers.media", "com.android.providers.contacts", "com.android.providers.telephony",
		"com.android.phone", "com.android.server.telecom", "com.android.dialer",
		"com.google.android.dialer", "com.samsung.android.dialer", "com.samsung.android.incallui",
		"com.android.vending", "com.google.android.gms", "com.google.android.gsf",
		"com.google.android.webview", "com.android.webview", "com.sec.android.app.launcher",
		"com.miui.home", "com.oppo.launcher", "com.huawei.android.launcher",
		"com.google.android.apps.nexuslauncher", "com.google.android.inputmethod.latin",
		"com.samsung.android.honeyboard", "com.jgsteam.parrotboost", "com.jgsteam.parrotboost.debug"
	};

	private static readonly string[] KnownBloatPackageTokens =
	{
		"facebook", "bixby", "game.gos", "gametools", "gamehome", "analytics",
		"telemetry", "netflix", "tiktok", "booking", "arzone", "aremoji",
		"msa", "joyose", "mipicks", "himovie", "heytap", "nearme",
		"rubin", "spage", "aura.oobe", "partnerbookmarks"
	};

	// Exact 4 options requested by user: Remove Bloat | Apps | Tweaks | Backups
	private static readonly (string Tag, string Label)[] MobileChipDefinitions =
	{
		("REMOVE_BLOAT", "Remove Bloat"),
		("APPS", "Apps"),
		("TWEAKS", "Tweaks"),
		("BACKUPS", "Backups")
	};

	private bool _pcSyncEnabledOnDesktop;
	private string _selectedMobileChip = "REMOVE_BLOAT";
	private MobileDeviceProfile? _connectedMobileDevice;
	private List<MobileAppEntry> _mobileApps = new();
	private string? _resolvedAdbPath;
	private DispatcherTimer? _mobileUsbWatchTimer;
	private int _mobileUsbPollInFlight;

	private static string MobileBackupsRootFolder =>
		Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MobileBackups");

	private static string MobileLocalCacheFolder =>
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParrotBoost", "MobileSyncCache");

	private static string LocalPlatformToolsAdb =>
		Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "platform-tools", "adb.exe");

	internal static bool IsAndroidDeviceSupported(string manufacturer, string brand, int sdkInt)
	{
		if (sdkInt < 24) return false;
		string combined = $"{manufacturer} {brand}".ToLowerInvariant();
		return SupportedAndroidBrands.Any(b => combined.Contains(b));
	}

	private void InitializeMobileSyncView()
	{
		BuildMobileChips();
		RefreshMobileSyncToggleVisual();
		EnsureMobileUsbWatchTimer();
		if (_pcSyncEnabledOnDesktop && _connectedMobileDevice == null)
		{
			_ = ScanMobileDeviceAsync(isAutoPoll: false);
		}
	}

	private void EnsureMobileUsbWatchTimer()
	{
		if (_mobileUsbWatchTimer != null) return;
		_mobileUsbWatchTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(2.5)
		};
		_mobileUsbWatchTimer.Tick += async (_, _) =>
		{
			if (!_pcSyncEnabledOnDesktop) return;
			await PollUsbConnectionStateAsync();
		};
		_mobileUsbWatchTimer.Start();
	}

	private async Task PollUsbConnectionStateAsync()
	{
		if (Interlocked.Exchange(ref _mobileUsbPollInFlight, 1) != 0) return;
		try
		{
			string? adb = ResolveAdbExecutable();
			if (adb == null) return;

			var devOut = await RunAdbCommandAsync(adb, "devices", 4000);
			string? authorizedSerial = null;
			bool hasUnauthorized = false;

			foreach (string raw in devOut.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				string line = raw.Trim();
				if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
				var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length >= 2)
				{
					if (parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
					{
						authorizedSerial = parts[0];
						break;
					}
					if (parts[1].Equals("unauthorized", StringComparison.OrdinalIgnoreCase))
					{
						hasUnauthorized = true;
					}
				}
			}

			if (authorizedSerial == null)
			{
				if (_connectedMobileDevice != null)
				{
					// Phone was unplugged -> return immediately to setup guide page!
					ResetToMobileGuideState(hasUnauthorized
						? "Phone detected - tap Allow USB Debugging on your phone screen."
						: "USB disconnected. Follow the steps below to reconnect.");
				}
				else if (_pcSyncEnabledOnDesktop)
				{
					UpdateGuideLiveStep(hasUnauthorized
						? "Phone detected (locked) - tap Allow USB Debugging on your phone."
						: "Listening for USB connection... Plug in your phone with USB Debugging ON.");
				}
			}
			else if (_connectedMobileDevice == null || !string.Equals(_connectedMobileDevice.Serial, authorizedSerial, StringComparison.Ordinal))
			{
				await ScanMobileDeviceAsync(isAutoPoll: true);
			}
			else if (_connectedMobileDevice.HasParrotBoostMobile)
			{
				// Keep phone lock screen / connected indicator alive while tethered
				_ = SendPcBroadcastAsync(adb, _connectedMobileDevice, "com.jgsteam.parrotboost.ACTION_PC_CONNECTED");
			}
		}
		catch
		{
		}
		finally
		{
			Interlocked.Exchange(ref _mobileUsbPollInFlight, 0);
		}
	}

	private void ResetToMobileGuideState(string statusMessage)
	{
		_connectedMobileDevice = null;
		_mobileApps.Clear();
		if (MobileUnsupportedBanner != null) MobileUnsupportedBanner.Visibility = Visibility.Collapsed;
		if (MobileRebootBanner != null) MobileRebootBanner.Visibility = Visibility.Collapsed;
		if (MobileWorkspaceGrid != null) MobileWorkspaceGrid.Visibility = Visibility.Collapsed;
		if (MobileSetupCard != null) MobileSetupCard.Visibility = Visibility.Visible;
		if (MobileStatusText != null) MobileStatusText.Text = statusMessage;
		UpdateGuideLiveStep(_pcSyncEnabledOnDesktop
			? L("Views.MobileListeningUsb", "Waiting for USB connection... Plug in your phone.")
			: L("Views.MobileLiveGuideStart", "Turn on ParrotBoost Link in the top-right corner to begin."));
	}

	private void UpdateGuideLiveStep(string text)
	{
		if (MobileLiveSyncStepText != null)
		{
			MobileLiveSyncStepText.Text = text;
		}
	}

	internal void RefreshMobileViewLocalization()
	{
		RefreshMobileSyncToggleVisual();
		BuildMobileChips();
	}

	private void RefreshMobileSyncToggleVisual()
	{
		if (MobileSyncToggleText != null)
		{
			MobileSyncToggleText.Text = _pcSyncEnabledOnDesktop
				? L("Views.MobileLinkOn", "ParrotBoost Link: ON")
				: L("Views.MobileLinkOff", "ParrotBoost Link: OFF");
			if (_pcSyncEnabledOnDesktop)
			{
				MobileSyncToggleText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF7F3"));
			}
			else
			{
				MobileSyncToggleText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
			}
		}
		if (MobileSyncToggleBtn != null)
		{
			if (_pcSyncEnabledOnDesktop)
			{
				MobileSyncToggleBtn.SetResourceReference(Control.BackgroundProperty, "ColorPrimaryBrush");
				MobileSyncToggleBtn.SetResourceReference(Control.BorderBrushProperty, "ColorPrimaryBrush");
			}
			else
			{
				MobileSyncToggleBtn.SetResourceReference(Control.BackgroundProperty, "CardBackground");
				MobileSyncToggleBtn.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
			}
		}
		if (!_pcSyncEnabledOnDesktop)
		{
			if (MobileProgressBar != null)
			{
				MobileProgressBar.IsIndeterminate = false;
				MobileProgressBar.Visibility = Visibility.Collapsed;
			}
			ResetToMobileGuideState(L("Views.MobileOff", "ParrotBoost Link is off."));
		}
	}

	private void BuildMobileChips()
	{
		if (MobileChipsPanel == null) return;
		MobileChipsPanel.Children.Clear();

		foreach (var (tag, defaultLabel) in MobileChipDefinitions)
		{
			string label = tag switch
			{
				"BLOAT" => L("Views.MobileChipBloat", defaultLabel),
				"APPS" => L("Views.MobileChipApps", defaultLabel),
				"TWEAKS" => L("Views.MobileChipTweaks", defaultLabel),
				"BACKUPS" => L("Views.MobileChipBackups", defaultLabel),
				_ => defaultLabel
			};
			bool active = string.Equals(_selectedMobileChip, tag, StringComparison.OrdinalIgnoreCase);
			var btn = new System.Windows.Controls.Button
			{
				Content = label,
				Tag = tag,
				Margin = new Thickness(0, 0, 6, 0),
				Padding = new Thickness(13, 6, 13, 6),
				FontSize = 11.5,
				FontWeight = FontWeights.SemiBold,
				Style = (Style)FindResource("ModernRoundedBtn")
			};
			if (active)
			{
				btn.SetResourceReference(Control.BackgroundProperty, "ColorPrimarySoft");
				btn.SetResourceReference(Control.BorderBrushProperty, "ColorPrimaryBrush");
				btn.SetResourceReference(Control.ForegroundProperty, "ColorPrimaryBrush");
			}
			btn.Click += (_, _) => SelectMobileChip(tag);
			MobileChipsPanel.Children.Add(btn);
		}
	}

	private void SelectMobileChip(string tag)
	{
		_selectedMobileChip = tag;
		BuildMobileChips();

		bool isTweaks = tag == "TWEAKS";
		bool isBackups = tag == "BACKUPS";
		bool isApps = !isTweaks && !isBackups;

		if (MobileSearchActionRow != null)
			MobileSearchActionRow.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
		if (MobileAppsActionBar != null)
			MobileAppsActionBar.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
		if (MobileSelectBloatBtn != null)
			MobileSelectBloatBtn.Visibility = tag == "REMOVE_BLOAT" ? Visibility.Visible : Visibility.Collapsed;
		if (MobileBackupsActionBar != null)
			MobileBackupsActionBar.Visibility = isBackups ? Visibility.Visible : Visibility.Collapsed;

		if (MobileAppsListPanel != null)
			MobileAppsListPanel.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
		if (MobileTweaksListPanel != null)
			MobileTweaksListPanel.Visibility = isTweaks ? Visibility.Visible : Visibility.Collapsed;
		if (MobileBackupsListPanel != null)
			MobileBackupsListPanel.Visibility = isBackups ? Visibility.Visible : Visibility.Collapsed;

		if (isTweaks) RenderMobileTweaksList();
		else if (isBackups) RenderMobileBackupsList();
		else RenderMobileAppsList();
	}

	private async void MobileSyncToggle_Click(object sender, RoutedEventArgs e)
	{
		_pcSyncEnabledOnDesktop = !_pcSyncEnabledOnDesktop;
		EnsureMobileUsbWatchTimer();

		if (!_pcSyncEnabledOnDesktop)
		{
			if (_connectedMobileDevice?.HasParrotBoostMobile == true)
			{
				string? adb = ResolveAdbExecutable();
				if (adb != null)
				{
					_ = SendPcBroadcastAsync(adb, _connectedMobileDevice, "com.jgsteam.parrotboost.ACTION_PC_DISCONNECTED");
				}
			}
			RefreshMobileSyncToggleVisual();
			return;
		}

		RefreshMobileSyncToggleVisual();
		await ScanMobileDeviceAsync(isAutoPoll: false);
	}

	private void MobileOpenBackupFolder_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			Directory.CreateDirectory(MobileBackupsRootFolder);
			Process.Start(new ProcessStartInfo(MobileBackupsRootFolder) { UseShellExecute = true });
		}
		catch
		{
		}
	}

	private void MobileRequestSupport_Click(object sender, RoutedEventArgs e)
	{
		OpenUrlSafe("https://github.com/JGS-Team/ParrotBoost/issues");
	}

	private async void MobileInstallAdbBtn_Click(object sender, RoutedEventArgs e)
	{
		await DownloadOfficialAdbToolsAsync();
	}

	private void MobileSearchBox_TextChanged(object sender, TextChangedEventArgs e)
	{
		if (MobileSearchHint != null)
		{
			MobileSearchHint.Visibility = string.IsNullOrEmpty(MobileSearchBox?.Text)
				? Visibility.Visible
				: Visibility.Collapsed;
		}
		RenderMobileAppsList();
	}

	private void MobileSelectRecommendedBloat_Click(object sender, RoutedEventArgs e)
	{
		foreach (var app in _mobileApps)
		{
			if (app.Category == "SAFE_DEBLOAT")
			{
				app.IsSelected = true;
			}
		}
		RenderMobileAppsList();
	}

	private async void MobileCreateBackup_Click(object sender, RoutedEventArgs e)
	{
		if (_connectedMobileDevice == null) return;
		var targets = _mobileApps
			.Where(a => !IsMobileCoreProtected(a.PackageName, a.Category) && (a.IsSelected || a.Category == "SAFE_DEBLOAT" || a.Category == "USER"))
			.ToList();
		await CreateMobileBackupAsync(targets, includeApks: true);
	}

	private async void MobileDebloatSelected_Click(object sender, RoutedEventArgs e)
	{
		if (_connectedMobileDevice == null) return;
		if (!_connectedMobileDevice.IsSupported)
		{
			ShowInAppToast("Unsupported device or Android below 7.0. Click Request Support.", "ParrotBoost Mobile", "warning");
			return;
		}

		var selected = _mobileApps
			.Where(a => a.IsSelected && !IsMobileCoreProtected(a.PackageName, a.Category))
			.ToList();
		if (selected.Count == 0)
		{
			ShowInAppToast("Select at least one app to remove.", "ParrotBoost Mobile", "info");
			return;
		}

		var confirm = MessageBox.Show(
			$"Remove {selected.Count} selected app(s)?\nAutomatic backup will be saved on PC (MobileBackups) and Phone (Downloads).",
			"ParrotBoost Mobile",
			MessageBoxButton.YesNo,
			MessageBoxImage.Question);
		if (confirm != MessageBoxResult.Yes) return;

		await ExecuteMobileDebloatAsync(selected);
	}

	private async void MobileRebootNow_Click(object sender, RoutedEventArgs e)
	{
		string? adb = ResolveAdbExecutable();
		if (adb == null || _connectedMobileDevice == null) return;
		var res = MessageBox.Show($"Restart {_connectedMobileDevice.Manufacturer} {_connectedMobileDevice.Model} now?", "ParrotBoost Mobile", MessageBoxButton.YesNo, MessageBoxImage.Question);
		if (res != MessageBoxResult.Yes) return;
		await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} reboot");
		ResetToMobileGuideState("Restarting phone...");
	}

	private string? ResolveAdbExecutable()
	{
		if (!string.IsNullOrWhiteSpace(_resolvedAdbPath) && File.Exists(_resolvedAdbPath))
			return _resolvedAdbPath;

		string[] candidates =
		{
			Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "adb.exe"),
			Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "platform-tools", "adb.exe"),
			LocalPlatformToolsAdb,
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe"),
			@"C:\platform-tools\adb.exe"
		};

		foreach (string c in candidates)
		{
			if (File.Exists(c))
			{
				_resolvedAdbPath = c;
				return c;
			}
		}

		string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
		foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			try
			{
				string p = Path.Combine(dir.Trim(), "adb.exe");
				if (File.Exists(p))
				{
					_resolvedAdbPath = p;
					return p;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	private async Task DownloadOfficialAdbToolsAsync()
	{
		if (MobileInstallAdbBtn != null) MobileInstallAdbBtn.IsEnabled = false;
		if (MobileProgressBar != null)
		{
			MobileProgressBar.Visibility = Visibility.Visible;
			MobileProgressBar.IsIndeterminate = true;
		}
		if (MobileStatusText != null) MobileStatusText.Text = "Downloading ADB Platform Tools...";

		try
		{
			string toolsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
			Directory.CreateDirectory(toolsDir);
			string zipPath = Path.Combine(toolsDir, "platform-tools-latest-windows.zip");

			using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
			byte[] data = await http.GetByteArrayAsync("https://dl.google.com/android/repository/platform-tools-latest-windows.zip");
			await File.WriteAllBytesAsync(zipPath, data);

			string extractDest = Path.Combine(toolsDir, "platform-tools");
			if (Directory.Exists(extractDest)) Directory.Delete(extractDest, true);
			ZipFile.ExtractToDirectory(zipPath, toolsDir, true);
			File.Delete(zipPath);

			if (File.Exists(LocalPlatformToolsAdb))
			{
				_resolvedAdbPath = LocalPlatformToolsAdb;
				if (MobileInstallAdbBtn != null) MobileInstallAdbBtn.Visibility = Visibility.Collapsed;
				await ScanMobileDeviceAsync(isAutoPoll: false);
			}
		}
		catch (Exception ex)
		{
			if (MobileStatusText != null) MobileStatusText.Text = "ADB download failed: " + ex.Message;
		}
		finally
		{
			if (MobileInstallAdbBtn != null) MobileInstallAdbBtn.IsEnabled = true;
			if (MobileProgressBar != null)
			{
				MobileProgressBar.IsIndeterminate = false;
				MobileProgressBar.Visibility = Visibility.Collapsed;
			}
		}
	}

	private async Task ScanMobileDeviceAsync(bool isAutoPoll)
	{
		if (!_pcSyncEnabledOnDesktop) return;
		if (MobileProgressBar != null)
		{
			MobileProgressBar.Visibility = Visibility.Visible;
			MobileProgressBar.IsIndeterminate = true;
		}
		if (MobileUnsupportedBanner != null) MobileUnsupportedBanner.Visibility = Visibility.Collapsed;

		try
		{
			string? adb = ResolveAdbExecutable();
			if (adb == null)
			{
				if (MobileStatusText != null) MobileStatusText.Text = "ADB missing. Click Install ADB below.";
				UpdateGuideLiveStep("ADB tools required - click Install ADB.");
				if (MobileInstallAdbBtn != null) MobileInstallAdbBtn.Visibility = Visibility.Visible;
				if (MobileSetupCard != null) MobileSetupCard.Visibility = Visibility.Visible;
				if (MobileWorkspaceGrid != null) MobileWorkspaceGrid.Visibility = Visibility.Collapsed;
				return;
			}
			if (MobileInstallAdbBtn != null) MobileInstallAdbBtn.Visibility = Visibility.Collapsed;

			if (!isAutoPoll)
			{
				UpdateGuideLiveStep("Checking USB ports for Android device...");
			}

			var devOut = await RunAdbCommandAsync(adb, "devices");
			var lines = devOut.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
				.Select(l => l.Trim())
				.Where(l => !l.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
				.ToList();

			string? authorizedSerial = null;
			bool hasUnauthorized = false;
			foreach (var line in lines)
			{
				var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length >= 2)
				{
					if (parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
					{
						authorizedSerial = parts[0];
						break;
					}
					if (parts[1].Equals("unauthorized", StringComparison.OrdinalIgnoreCase))
					{
						hasUnauthorized = true;
					}
				}
			}

			if (authorizedSerial == null)
			{
				_connectedMobileDevice = null;
				if (MobileSetupCard != null) MobileSetupCard.Visibility = Visibility.Visible;
				if (MobileWorkspaceGrid != null) MobileWorkspaceGrid.Visibility = Visibility.Collapsed;
				string waitMsg = hasUnauthorized
					? "Phone detected - tap Allow USB Debugging on your phone screen."
					: "Waiting for USB phone... Plug in USB with USB Debugging enabled.";
				if (MobileStatusText != null) MobileStatusText.Text = waitMsg;
				UpdateGuideLiveStep(waitMsg);
				return;
			}

			if (MobileStatusText != null) MobileStatusText.Text = "Handshaking with phone & syncing icons...";
			UpdateGuideLiveStep("Phone connected! Syncing ParrotBoost Mobile catalog & app icons...");

			string mfg = (await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell getprop ro.product.manufacturer")).Stdout.Trim();
			string brand = (await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell getprop ro.product.brand")).Stdout.Trim();
			string model = (await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell getprop ro.product.model")).Stdout.Trim();
			string androidVer = (await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell getprop ro.build.version.release")).Stdout.Trim();
			string sdkStr = (await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell getprop ro.build.version.sdk")).Stdout.Trim();
			int.TryParse(sdkStr, out int sdkInt);

			string combinedBrand = $"{mfg} {brand}".ToLowerInvariant();
			bool brandOk = SupportedAndroidBrands.Any(b => combinedBrand.Contains(b));
			bool androidOk = sdkInt >= 24;

			string pbCheck = (await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell pm list packages com.jgsteam.parrotboost")).Stdout;
			string pbPkg = pbCheck.Contains("com.jgsteam.parrotboost.debug")
				? "com.jgsteam.parrotboost.debug"
				: "com.jgsteam.parrotboost";
			bool hasPbMobile = pbCheck.Contains("com.jgsteam.parrotboost");

			var profile = new MobileDeviceProfile
			{
				Serial = authorizedSerial,
				Manufacturer = string.IsNullOrWhiteSpace(mfg) ? "Unknown" : mfg,
				Brand = string.IsNullOrWhiteSpace(brand) ? "Unknown" : brand,
				Model = string.IsNullOrWhiteSpace(model) ? authorizedSerial : model,
				AndroidVersion = string.IsNullOrWhiteSpace(androidVer) ? "?" : androidVer,
				SdkInt = sdkInt,
				IsSupportedBrand = brandOk,
				IsSupportedAndroid = androidOk,
				HasParrotBoostMobile = hasPbMobile,
				MobilePackageName = pbPkg
			};
			_connectedMobileDevice = profile;

			if (!profile.IsSupported)
			{
				if (MobileUnsupportedBanner != null) MobileUnsupportedBanner.Visibility = Visibility.Visible;
				if (MobileUnsupportedTitle != null)
					MobileUnsupportedTitle.Text = $"Unsupported: {profile.Manufacturer} {profile.Model} (Android {profile.AndroidVersion})";
				if (MobileUnsupportedDesc != null)
					MobileUnsupportedDesc.Text = !profile.IsSupportedAndroid
						? "Requires Android 7.0 or newer."
						: $"Brand '{profile.Manufacturer}' is not supported yet.";
			}

			if (hasPbMobile)
			{
				await RunAdbCommandAsync(adb, $"-s {authorizedSerial} shell pm grant {pbPkg} android.permission.WRITE_SECURE_SETTINGS");
				// Notify ParrotBoost Mobile to display "Connected to PC - do not operate phone" screen AND export icon bundle!
				await SendPcBroadcastAsync(adb, profile, "com.jgsteam.parrotboost.ACTION_PC_CONNECTED");
				await SendPcBroadcastAsync(adb, profile, "com.jgsteam.parrotboost.ACTION_EXPORT_PC_SYNC");
				await Task.Delay(950);
			}

			var pulled = await PullMobileSyncManifestAndIconsAsync(adb, profile);
			var allScanned = pulled.Count > 0 ? pulled : await FallbackScanPackagesViaAdbAsync(adb, profile);

			// NEVER display protected core apps that must not be uninstalled!
			_mobileApps = allScanned
				.Where(a => !IsMobileCoreProtected(a.PackageName, a.Category))
				.ToList();

			if (MobileSetupCard != null) MobileSetupCard.Visibility = Visibility.Collapsed;
			if (MobileWorkspaceGrid != null) MobileWorkspaceGrid.Visibility = Visibility.Visible;

			if (MobileStatusText != null)
			{
				int bloatCount = _mobileApps.Count(a => a.Category == "SAFE_DEBLOAT");
				MobileStatusText.Text = $"{profile.Manufacturer} {profile.Model} · Android {profile.AndroidVersion} · {bloatCount} bloatware found";
			}

			SelectMobileChip(_selectedMobileChip);
		}
		catch (Exception ex)
		{
			if (MobileStatusText != null) MobileStatusText.Text = "USB error: " + ex.Message;
		}
		finally
		{
			if (MobileProgressBar != null && _connectedMobileDevice != null)
			{
				MobileProgressBar.IsIndeterminate = false;
				MobileProgressBar.Visibility = Visibility.Collapsed;
			}
		}
	}

	private async Task<List<MobileAppEntry>> PullMobileSyncManifestAndIconsAsync(string adb, MobileDeviceProfile device)
	{
		var results = new List<MobileAppEntry>();
		if (!device.HasParrotBoostMobile) return results;

		string cacheDir = Path.Combine(MobileLocalCacheFolder, SanitizeFileName(device.Serial));
		string iconsDir = Path.Combine(cacheDir, "icons");
		Directory.CreateDirectory(iconsDir);

		string bundleLocalPath = Path.Combine(cacheDir, "pc_sync_bundle.json");
		if (File.Exists(bundleLocalPath))
		{
			try { File.Delete(bundleLocalPath); } catch { }
		}

		// Primary path: public Downloads bundle (works on Android 7 through Android 15 without Scoped Storage adb pull blocks!)
		await RunAdbCommandAsync(adb, $"-s {device.Serial} pull \"/sdcard/Download/ParrotBoost_Sync/pc_sync_bundle.json\" \"{bundleLocalPath}\"");

		string? manifestPath = File.Exists(bundleLocalPath) ? bundleLocalPath : null;
		if (manifestPath == null)
		{
			// Fallback: external files dir
			string remoteSyncDir = $"/sdcard/Android/data/{device.MobilePackageName}/files/pc_sync";
			await RunAdbCommandAsync(adb, $"-s {device.Serial} pull \"{remoteSyncDir}\" \"{cacheDir}\"");
			string candidate1 = Path.Combine(cacheDir, "pc_sync", "manifest.json");
			string candidate2 = Path.Combine(cacheDir, "manifest.json");
			if (File.Exists(candidate1)) manifestPath = candidate1;
			else if (File.Exists(candidate2)) manifestPath = candidate2;
		}

		if (manifestPath == null || !File.Exists(manifestPath)) return results;

		string fallbackPulledIconsDir = Path.Combine(Path.GetDirectoryName(manifestPath)!, "icons");
		string json = await File.ReadAllTextAsync(manifestPath, Encoding.UTF8);
		using var doc = JsonDocument.Parse(json);
		if (!doc.RootElement.TryGetProperty("apps", out var appsProp) || appsProp.ValueKind != JsonValueKind.Array)
			return results;

		foreach (var el in appsProp.EnumerateArray())
		{
			string pkg = el.TryGetProperty("packageName", out var p) ? p.GetString() ?? "" : "";
			if (string.IsNullOrWhiteSpace(pkg) || !SafePackageRegex.IsMatch(pkg)) continue;

			string label = el.TryGetProperty("label", out var l) ? l.GetString() ?? pkg : pkg;
			string category = el.TryGetProperty("category", out var c) ? c.GetString() ?? "USER" : "USER";
			string desc = el.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
			bool isSys = el.TryGetProperty("isSystem", out var s) && s.GetBoolean();
			bool enabled = !el.TryGetProperty("enabled", out var en) || en.GetBoolean();
			string apkPath = el.TryGetProperty("apkPath", out var ap) ? ap.GetString() ?? "" : "";

			if (IsMobileCoreProtected(pkg, category))
			{
				continue;
			}

			string iconFile = Path.Combine(iconsDir, pkg + ".png");
			if (el.TryGetProperty("iconBase64", out var b64Prop))
			{
				string? b64 = b64Prop.GetString();
				if (!string.IsNullOrWhiteSpace(b64))
				{
					try
					{
						byte[] pngBytes = Convert.FromBase64String(b64);
						if (pngBytes.Length > 32)
						{
							await File.WriteAllBytesAsync(iconFile, pngBytes);
						}
					}
					catch
					{
					}
				}
			}

			if (!File.Exists(iconFile))
			{
				string altIcon = Path.Combine(fallbackPulledIconsDir, pkg + ".png");
				if (File.Exists(altIcon)) iconFile = altIcon;
			}

			results.Add(new MobileAppEntry
			{
				PackageName = pkg,
				Label = label,
				Category = category,
				Description = ShortenAppDescription(desc, category, isSys),
				IsSystem = isSys,
				Enabled = enabled,
				ApkPath = apkPath,
				LocalIconPath = File.Exists(iconFile) ? iconFile : null
			});
		}
		return results.OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase).ToList();
	}

	private static string ShortenAppDescription(string desc, string category, bool isSystem)
	{
		if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 44) return desc;
		return category switch
		{
			"SAFE_DEBLOAT" => "Preinstalled bloatware · Safe to remove",
			"CAUTION" => "OEM system app · Removable",
			_ => isSystem ? "System app" : "Installed app"
		};
	}

	private async Task<List<MobileAppEntry>> FallbackScanPackagesViaAdbAsync(string adb, MobileDeviceProfile device)
	{
		var results = new List<MobileAppEntry>();
		var sysOut = await RunAdbCommandAsync(adb, $"-s {device.Serial} shell pm list packages -s -f");
		var usrOut = await RunAdbCommandAsync(adb, $"-s {device.Serial} shell pm list packages -3 -f");

		void ParseLines(string text, bool isSystem)
		{
			foreach (string raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				string line = raw.Trim();
				if (!line.StartsWith("package:", StringComparison.Ordinal)) continue;
				string body = line.Substring("package:".Length);
				int eq = body.LastIndexOf('=');
				string apkPath = eq > 0 ? body.Substring(0, eq) : "";
				string pkg = eq > 0 ? body.Substring(eq + 1).Trim() : body.Trim();
				if (string.IsNullOrWhiteSpace(pkg) || !SafePackageRegex.IsMatch(pkg)) continue;

				if (IsMobileCoreProtected(pkg, isSystem ? "CAUTION" : "USER"))
				{
					continue;
				}

				bool isBloat = KnownBloatPackageTokens.Any(t => pkg.Contains(t, StringComparison.OrdinalIgnoreCase));
				// In pure-ADB mode without ParrotBoost Mobile, hide unknown low-level system packages and only show safe bloat + user apps
				if (isSystem && !isBloat)
				{
					continue;
				}
				string cat = isBloat ? "SAFE_DEBLOAT" : "USER";

				results.Add(new MobileAppEntry
				{
					PackageName = pkg,
					Label = FormatReadableFallbackAppName(pkg),
					Category = cat,
					Description = ShortenAppDescription("", cat, isSystem),
					IsSystem = isSystem,
					ApkPath = apkPath
				});
			}
		}

		ParseLines(sysOut.Stdout, true);
		ParseLines(usrOut.Stdout, false);
		return results.OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase).ToList();
	}

	private static string FormatReadableFallbackAppName(string pkg)
	{
		string last = pkg.Split('.').LastOrDefault() ?? pkg;
		if (last.Length <= 1) return pkg;
		return char.ToUpperInvariant(last[0]) + last[1..];
	}

	internal static bool IsMobileCoreProtected(string pkg, string category)
	{
		if (string.Equals(category, "CORE_PROTECTED", StringComparison.OrdinalIgnoreCase)) return true;
		if (CoreProtectedPackagesDesktop.Contains(pkg)) return true;
		return pkg.StartsWith("com.android.internal.", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.android.server.", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.android.providers.", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.android.networkstack", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.google.android.networkstack", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.android.wifi", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.google.android.wifi", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.samsung.android.knox", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.samsung.android.biometrics", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.qualcomm.", StringComparison.OrdinalIgnoreCase) ||
			   pkg.StartsWith("com.mediatek.", StringComparison.OrdinalIgnoreCase) ||
			   pkg.EndsWith(".overlay", StringComparison.OrdinalIgnoreCase) ||
			   pkg.Contains(".auto_generated_rro", StringComparison.OrdinalIgnoreCase);
	}

	private void RenderMobileAppsList()
	{
		if (MobileAppsListPanel == null) return;
		MobileAppsListPanel.Children.Clear();

		if (_connectedMobileDevice == null)
		{
			return;
		}

		string search = (MobileSearchBox?.Text ?? string.Empty).Trim().ToLowerInvariant();
		bool bloatTab = _selectedMobileChip == "REMOVE_BLOAT";

		var filtered = _mobileApps.Where(a =>
		{
			if (IsMobileCoreProtected(a.PackageName, a.Category)) return false;
			if (bloatTab && !string.Equals(a.Category, "SAFE_DEBLOAT", StringComparison.OrdinalIgnoreCase))
				return false;
			if (!bloatTab && string.Equals(a.Category, "SAFE_DEBLOAT", StringComparison.OrdinalIgnoreCase))
				return false;
			if (!string.IsNullOrEmpty(search))
			{
				return a.Label.ToLowerInvariant().Contains(search) || a.PackageName.ToLowerInvariant().Contains(search);
			}
			return true;
		}).ToList();

		if (filtered.Count == 0)
		{
			var emptyTb = new TextBlock
			{
				Text = bloatTab ? "No bloatware detected on this device." : "No removable apps match your search.",
				FontSize = 12,
				Margin = new Thickness(4, 10, 4, 4)
			};
			emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			MobileAppsListPanel.Children.Add(emptyTb);
			return;
		}

		var grid = new UniformGrid { Columns = 2 };
		for (int i = 0; i < filtered.Count; i++)
		{
			var tile = BuildMobileAppTile(filtered[i]);
			tile.Margin = (i % 2 == 0) ? new Thickness(0, 0, 5, 8) : new Thickness(5, 0, 0, 8);
			grid.Children.Add(tile);
		}
		MobileAppsListPanel.Children.Add(grid);
	}

	private static Border BuildAndroidRobotFallbackIcon()
	{
		var canvas = new Canvas { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

		// Clean Android robot head + antennas + eyes vector
		var headPath = new System.Windows.Shapes.Path
		{
			Data = Geometry.Parse("M 6,4 L 4.3,1.8 M 14,4 L 15.7,1.8 M 4,11.5 A 6,5.8 0 0 1 16,11.5 Z M 4.5,13 H 15.5 V 16.5 A 1.5,1.5 0 0 1 14,18 H 6 A 1.5,1.5 0 0 1 4.5,16.5 Z"),
			StrokeThickness = 1.45,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			StrokeLineJoin = PenLineJoin.Round
		};
		headPath.SetResourceReference(Shape.StrokeProperty, "ColorPrimaryBrush");
		canvas.Children.Add(headPath);

		var leftEye = new Ellipse { Width = 1.7, Height = 1.7 };
		leftEye.SetResourceReference(Shape.FillProperty, "ColorPrimaryBrush");
		Canvas.SetLeft(leftEye, 7.0);
		Canvas.SetTop(leftEye, 7.8);
		canvas.Children.Add(leftEye);

		var rightEye = new Ellipse { Width = 1.7, Height = 1.7 };
		rightEye.SetResourceReference(Shape.FillProperty, "ColorPrimaryBrush");
		Canvas.SetLeft(rightEye, 11.3);
		Canvas.SetTop(rightEye, 7.8);
		canvas.Children.Add(rightEye);

		var holder = new Border
		{
			Width = 34,
			Height = 34,
			CornerRadius = new CornerRadius(8),
			Margin = new Thickness(0, 0, 10, 0),
			VerticalAlignment = VerticalAlignment.Center,
			Child = canvas
		};
		holder.SetResourceReference(Border.BackgroundProperty, "ColorPrimarySoft");
		return holder;
	}

	private Border BuildMobileAppTile(MobileAppEntry app)
	{
		bool isBloat = app.Category == "SAFE_DEBLOAT";

		var card = CreateThemedCard(new Thickness(12, 9, 12, 9));

		var grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		var cb = new CheckBox
		{
			IsChecked = app.IsSelected,
			IsEnabled = _connectedMobileDevice?.IsSupported ?? false,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(0, 0, 9, 0)
		};
		cb.Checked += (_, _) => app.IsSelected = true;
		cb.Unchecked += (_, _) => app.IsSelected = false;
		Grid.SetColumn(cb, 0);
		grid.Children.Add(cb);

		FrameworkElement iconElement = BuildAndroidRobotFallbackIcon();
		if (!string.IsNullOrEmpty(app.LocalIconPath) && File.Exists(app.LocalIconPath))
		{
			try
			{
				var bmp = new BitmapImage();
				bmp.BeginInit();
				bmp.CacheOption = BitmapCacheOption.OnLoad;
				bmp.UriSource = new Uri(app.LocalIconPath, UriKind.Absolute);
				bmp.DecodePixelWidth = 36;
				bmp.EndInit();
				bmp.Freeze();

				iconElement = new Border
				{
					Width = 34,
					Height = 34,
					CornerRadius = new CornerRadius(8),
					ClipToBounds = true,
					Margin = new Thickness(0, 0, 10, 0),
					VerticalAlignment = VerticalAlignment.Center,
					Child = new Image { Source = bmp, Width = 34, Height = 34, Stretch = Stretch.UniformToFill }
				};
			}
			catch
			{
			}
		}
		Grid.SetColumn(iconElement, 1);
		grid.Children.Add(iconElement);

		var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
		var nameTb = CreateThemedText(app.Label, 12.3, "TextPrimary", FontWeights.SemiBold, TextTrimming.CharacterEllipsis);
		nameTb.ToolTip = app.PackageName;

		var subTb = CreateThemedText(app.Description, 10.6, "TextSecondary", trimming: TextTrimming.CharacterEllipsis);
		subTb.ToolTip = $"{app.PackageName} · {app.Description}";

		info.Children.Add(nameTb);
		info.Children.Add(subTb);
		Grid.SetColumn(info, 2);
		grid.Children.Add(info);

		var badgeTb = new TextBlock
		{
			Text = isBloat ? "Bloat" : "App",
			FontSize = 10,
			FontWeight = FontWeights.Bold
		};
		badgeTb.SetResourceReference(TextBlock.ForegroundProperty, isBloat ? "ColorPrimaryBrush" : "TextSecondary");

		var badge = new Border
		{
			CornerRadius = new CornerRadius(6),
			Padding = new Thickness(8, 3, 8, 3),
			VerticalAlignment = VerticalAlignment.Center,
			BorderThickness = new Thickness(1),
			Child = badgeTb
		};
		badge.SetResourceReference(Border.BackgroundProperty, isBloat ? "ColorPrimarySoft" : "SubtleCardBackground");
		badge.SetResourceReference(Border.BorderBrushProperty, isBloat ? "ColorPrimaryBrush" : "BorderBrush");

		Grid.SetColumn(badge, 3);
		grid.Children.Add(badge);

		card.Child = grid;
		return card;
	}

	private async Task<string?> CreateMobileBackupAsync(List<MobileAppEntry> appsToBackup, bool includeApks)
	{
		if (_connectedMobileDevice == null) return null;
		string? adb = ResolveAdbExecutable();
		if (adb == null) return null;

		if (MobileProgressBar != null)
		{
			MobileProgressBar.Visibility = Visibility.Visible;
			MobileProgressBar.IsIndeterminate = true;
		}
		if (MobileStatusText != null) MobileStatusText.Text = "Saving backup on PC and Phone...";

		try
		{
			string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
			string devName = SanitizeFileName($"{_connectedMobileDevice.Manufacturer}_{_connectedMobileDevice.Model}_{stamp}");
			string backupDir = Path.Combine(MobileBackupsRootFolder, devName);
			string apksDir = Path.Combine(backupDir, "apks");
			Directory.CreateDirectory(backupDir);
			if (includeApks) Directory.CreateDirectory(apksDir);

			var backupRecords = new List<object>();
			foreach (var app in appsToBackup)
			{
				string? localApk = null;
				if (includeApks && !string.IsNullOrWhiteSpace(app.ApkPath) && !app.ApkPath.Contains(".."))
				{
					string targetApk = Path.Combine(apksDir, app.PackageName + ".apk");
					var pullRes = await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} pull \"{app.ApkPath}\" \"{targetApk}\"");
					if (pullRes.ExitCode == 0 && File.Exists(targetApk))
					{
						localApk = Path.GetFileName(targetApk);
					}
				}
				backupRecords.Add(new
				{
					app.PackageName,
					app.Label,
					app.Category,
					app.IsSystem,
					LocalApk = localApk
				});
			}

			var manifestObj = new
			{
				CreatedAtLocal = DateTime.Now.ToString("o"),
				Device = _connectedMobileDevice,
				Apps = backupRecords
			};
			string json = JsonSerializer.Serialize(manifestObj, new JsonSerializerOptions { WriteIndented = true });
			string manifestPath = Path.Combine(backupDir, "backup_manifest.json");
			await File.WriteAllTextAsync(manifestPath, json, Encoding.UTF8);

			await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} shell mkdir -p /sdcard/Download/ParrotBoost_Backups");
			await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} push \"{manifestPath}\" \"/sdcard/Download/ParrotBoost_Backups/pc_backup_{stamp}.json\"");

			if (MobileStatusText != null) MobileStatusText.Text = $"Backup saved: MobileBackups\\{devName} & Phone Downloads.";
			if (_selectedMobileChip == "BACKUPS") RenderMobileBackupsList();
			return backupDir;
		}
		catch (Exception ex)
		{
			if (MobileStatusText != null) MobileStatusText.Text = "Backup error: " + ex.Message;
			return null;
		}
		finally
		{
			if (MobileProgressBar != null)
			{
				MobileProgressBar.IsIndeterminate = false;
				MobileProgressBar.Visibility = Visibility.Collapsed;
			}
		}
	}

	private async Task ExecuteMobileDebloatAsync(List<MobileAppEntry> selected)
	{
		if (_connectedMobileDevice == null) return;
		string? adb = ResolveAdbExecutable();
		if (adb == null) return;

		await CreateMobileBackupAsync(selected, includeApks: true);

		if (MobileProgressBar != null)
		{
			MobileProgressBar.Visibility = Visibility.Visible;
			MobileProgressBar.IsIndeterminate = false;
			MobileProgressBar.Minimum = 0;
			MobileProgressBar.Maximum = selected.Count;
			MobileProgressBar.Value = 0;
		}

		int removed = 0;
		int failed = 0;
		foreach (var app in selected)
		{
			if (!SafePackageRegex.IsMatch(app.PackageName) || IsMobileCoreProtected(app.PackageName, app.Category))
			{
				failed++;
				continue;
			}

			var res = await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} shell pm uninstall -k --user 0 {app.PackageName}");
			if (res.ExitCode == 0 && res.Stdout.Contains("Success", StringComparison.OrdinalIgnoreCase))
			{
				removed++;
				_mobileApps.Remove(app);
			}
			else
			{
				var dis = await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} shell pm disable-user --user 0 {app.PackageName}");
				if (dis.ExitCode == 0)
				{
					removed++;
					_mobileApps.Remove(app);
				}
				else
				{
					failed++;
				}
			}
			if (MobileProgressBar != null) MobileProgressBar.Value = removed + failed;
		}

		if (MobileProgressBar != null) MobileProgressBar.Visibility = Visibility.Collapsed;
		RenderMobileAppsList();
		if (MobileStatusText != null) MobileStatusText.Text = $"Removed {removed} app(s) ({failed} skipped).";

		await NotifyPhoneToRebootAsync(adb, _connectedMobileDevice);
	}

	private static Task SendPcBroadcastAsync(string adb, MobileDeviceProfile device, string action, int timeoutMs = 4000)
	{
		return RunAdbCommandAsync(
			adb,
			$"-s {device.Serial} shell am broadcast -a {action} -n {device.MobilePackageName}/com.jgsteam.parrotboost.sync.PcSyncCommandReceiver",
			timeoutMs);
	}

	private async Task<string> ApplyMobileAnimationScaleAsync(string scale, bool notifyReboot)
	{
		string adb = ResolveAdbExecutable()!;
		string s = _connectedMobileDevice!.Serial;
		await RunAdbCommandAsync(adb, $"-s {s} shell settings put global window_animation_scale {scale}");
		await RunAdbCommandAsync(adb, $"-s {s} shell settings put global transition_animation_scale {scale}");
		await RunAdbCommandAsync(adb, $"-s {s} shell settings put global animator_duration_scale {scale}");
		if (notifyReboot)
		{
			await NotifyPhoneToRebootAsync(adb, _connectedMobileDevice);
		}
		return $"Animations set to {scale}x.";
	}

	private async Task NotifyPhoneToRebootAsync(string adb, MobileDeviceProfile device)
	{
		if (MobileRebootBanner != null) MobileRebootBanner.Visibility = Visibility.Visible;
		if (device.HasParrotBoostMobile)
		{
			await SendPcBroadcastAsync(adb, device, "com.jgsteam.parrotboost.ACTION_REQUEST_REBOOT_PROMPT");
		}
	}

	private void RenderMobileTweaksList()
	{
		if (MobileTweaksListPanel == null) return;
		MobileTweaksListPanel.Children.Clear();

		bool ready = _connectedMobileDevice != null && _connectedMobileDevice.IsSupported;
		var grid = new UniformGrid { Columns = 2 };

		var tweaks = new (string Title, string Desc, string Btn, Func<Task<string>> Run)[]
		{
			("Auto-ADB Permission", "Lets ParrotBoost Mobile toggle USB Debugging without root.", "Grant", async () =>
			{
				string adb = ResolveAdbExecutable()!;
				await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice!.Serial} shell pm grant {_connectedMobileDevice.MobilePackageName} android.permission.WRITE_SECURE_SETTINGS");
				return "Secure permission granted.";
			}),
			("Fast Animations (0.5x)", "Cuts window & transition animation time in half.", "Apply", () => ApplyMobileAnimationScaleAsync("0.5", notifyReboot: true)),
			("Disable Telemetry", "Turns off Android diagnostic & error log uploads.", "Apply", async () =>
			{
				string adb = ResolveAdbExecutable()!;
				string s = _connectedMobileDevice!.Serial;
				await RunAdbCommandAsync(adb, $"-s {s} shell settings put global send_action_app_error 0");
				await RunAdbCommandAsync(adb, $"-s {s} shell settings put secure upload_log_pref 0");
				await NotifyPhoneToRebootAsync(adb, _connectedMobileDevice);
				return "Telemetry disabled.";
			}),
			("ART Speed & Cache Trim", "Trims 512 MB caches and compiles speed-profile ART.", "Optimize", async () =>
			{
				string adb = ResolveAdbExecutable()!;
				string s = _connectedMobileDevice!.Serial;
				await RunAdbCommandAsync(adb, $"-s {s} shell pm trim-caches 512M");
				await RunAdbCommandAsync(adb, $"-s {s} shell cmd package compile -m speed-profile -a");
				await NotifyPhoneToRebootAsync(adb, _connectedMobileDevice);
				return "Caches trimmed & ART compiled.";
			}),
			("Freeze Background Bloat", "Blocks background execution on detected bloat apps.", "Apply", async () =>
			{
				string adb = ResolveAdbExecutable()!;
				string s = _connectedMobileDevice!.Serial;
				int cnt = 0;
				foreach (var app in _mobileApps.Where(a => a.Category == "SAFE_DEBLOAT").Take(40))
				{
					if (!SafePackageRegex.IsMatch(app.PackageName)) continue;
					await RunAdbCommandAsync(adb, $"-s {s} shell cmd appops set {app.PackageName} RUN_IN_BACKGROUND ignore");
					cnt++;
				}
				await NotifyPhoneToRebootAsync(adb, _connectedMobileDevice);
				return $"Restricted {cnt} bloat packages.";
			}),
			("Default Animations (1.0x)", "Restores stock Android animation speed.", "Reset", () => ApplyMobileAnimationScaleAsync("1.0", notifyReboot: false))
		};

		for (int i = 0; i < tweaks.Length; i++)
		{
			var card = BuildMobileTweakTile(tweaks[i].Title, tweaks[i].Desc, tweaks[i].Btn, ready, tweaks[i].Run);
			card.Margin = (i % 2 == 0) ? new Thickness(0, 0, 5, 8) : new Thickness(5, 0, 0, 8);
			grid.Children.Add(card);
		}
		MobileTweaksListPanel.Children.Add(grid);
	}

	private Border BuildMobileTweakTile(string title, string desc, string btnText, bool enabled, Func<Task<string>> action)
	{
		var card = CreateThemedCard(new Thickness(14, 11, 14, 11));

		var grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
		sp.Children.Add(CreateThemedText(title, 12.5, "TextPrimary", FontWeights.SemiBold));
		var t2 = CreateThemedText(desc, 11, "TextSecondary");
		t2.TextWrapping = TextWrapping.Wrap;
		t2.Margin = new Thickness(0, 2, 0, 0);
		sp.Children.Add(t2);
		Grid.SetColumn(sp, 0);
		grid.Children.Add(sp);

		var btn = new Button
		{
			Content = btnText,
			Padding = new Thickness(12, 6, 12, 6),
			IsEnabled = enabled,
			VerticalAlignment = VerticalAlignment.Center,
			Style = (Style)FindResource("ModernRoundedBtn")
		};
		btn.Click += async (_, _) =>
		{
			btn.IsEnabled = false;
			try
			{
				string msg = await action();
				if (MobileStatusText != null) MobileStatusText.Text = msg;
			}
			catch (Exception ex)
			{
				if (MobileStatusText != null) MobileStatusText.Text = "Tweak error: " + ex.Message;
			}
			finally
			{
				btn.IsEnabled = true;
			}
		};
		Grid.SetColumn(btn, 1);
		grid.Children.Add(btn);

		card.Child = grid;
		return card;
	}

	private void RenderMobileBackupsList()
	{
		if (MobileBackupsListPanel == null) return;
		MobileBackupsListPanel.Children.Clear();

		if (!Directory.Exists(MobileBackupsRootFolder))
		{
			var emptyTb = new TextBlock
			{
				Text = "No local backups saved yet.",
				FontSize = 12,
				Margin = new Thickness(4, 10, 4, 4)
			};
			emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			MobileBackupsListPanel.Children.Add(emptyTb);
			return;
		}

		var dirs = Directory.GetDirectories(MobileBackupsRootFolder)
			.OrderByDescending(d => d)
			.Take(15)
			.ToList();

		if (dirs.Count == 0)
		{
			var emptyTb = new TextBlock
			{
				Text = "No local backups saved yet.",
				FontSize = 12,
				Margin = new Thickness(4, 10, 4, 4)
			};
			emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			MobileBackupsListPanel.Children.Add(emptyTb);
			return;
		}

		foreach (var dir in dirs)
		{
			string manifestPath = Path.Combine(dir, "backup_manifest.json");
			if (!File.Exists(manifestPath)) continue;

			try
			{
				using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
				string dirName = Path.GetFileName(dir);
				var appsArr = doc.RootElement.TryGetProperty("Apps", out var a) ? a : default;
				int count = appsArr.ValueKind == JsonValueKind.Array ? appsArr.GetArrayLength() : 0;

				var card = new Border
				{
					CornerRadius = new CornerRadius(10),
					BorderThickness = new Thickness(1),
					Padding = new Thickness(14, 10, 14, 10),
					Margin = new Thickness(0, 0, 0, 8)
				};
				card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
				card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

				var grid = new Grid();
				grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

				var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
				var t1 = new TextBlock { Text = dirName, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
				t1.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
				var t2 = new TextBlock { Text = $"{count} app(s) · MobileBackups", FontSize = 11 };
				t2.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
				info.Children.Add(t1);
				info.Children.Add(t2);
				Grid.SetColumn(info, 0);
				grid.Children.Add(info);

				var restoreBtn = new Button
				{
					Content = "Restore",
					Padding = new Thickness(12, 6, 12, 6),
					IsEnabled = _connectedMobileDevice != null,
					Style = (Style)FindResource("ModernRoundedBtn")
				};
				restoreBtn.Click += async (_, _) => await RestoreBackupDirectoryAsync(dir, manifestPath);
				Grid.SetColumn(restoreBtn, 1);
				grid.Children.Add(restoreBtn);

				card.Child = grid;
				MobileBackupsListPanel.Children.Add(card);
			}
			catch
			{
			}
		}
	}

	private async Task RestoreBackupDirectoryAsync(string backupDir, string manifestPath)
	{
		if (_connectedMobileDevice == null) return;
		string? adb = ResolveAdbExecutable();
		if (adb == null) return;

		if (MobileStatusText != null) MobileStatusText.Text = "Restoring apps to phone...";
		using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, Encoding.UTF8));
		if (!doc.RootElement.TryGetProperty("Apps", out var appsProp)) return;

		int restored = 0;
		foreach (var el in appsProp.EnumerateArray())
		{
			string pkg = el.TryGetProperty("PackageName", out var p) ? p.GetString() ?? "" : "";
			string? apkName = el.TryGetProperty("LocalApk", out var l) ? l.GetString() : null;
			if (!SafePackageRegex.IsMatch(pkg)) continue;

			var res = await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} shell cmd package install-existing {pkg}");
			if (res.ExitCode == 0 && (res.Stdout.Contains("installed", StringComparison.OrdinalIgnoreCase) || res.Stdout.Contains("Success", StringComparison.OrdinalIgnoreCase)))
			{
				restored++;
			}
			else if (!string.IsNullOrEmpty(apkName))
			{
				string apkFile = Path.Combine(backupDir, "apks", apkName);
				if (File.Exists(apkFile))
				{
					var inst = await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} install -r \"{apkFile}\"");
					if (inst.ExitCode == 0) restored++;
				}
			}
			await RunAdbCommandAsync(adb, $"-s {_connectedMobileDevice.Serial} shell pm enable {pkg}");
		}

		if (MobileStatusText != null) MobileStatusText.Text = $"Restored {restored} app(s).";
		await ScanMobileDeviceAsync(isAutoPoll: true);
	}

	private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAdbCommandAsync(string adbPath, string arguments, int timeoutMs = 20000)
	{
		try
		{
			using var proc = new Process
			{
				StartInfo = new ProcessStartInfo
				{
					FileName = adbPath,
					Arguments = arguments,
					CreateNoWindow = true,
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					StandardOutputEncoding = Encoding.UTF8
				}
			};
			proc.Start();
			var stdoutTask = proc.StandardOutput.ReadToEndAsync();
			var stderrTask = proc.StandardError.ReadToEndAsync();
			bool exited = await Task.Run(() => proc.WaitForExit(timeoutMs));
			if (!exited)
			{
				try { proc.Kill(true); } catch { }
				return (-1, "", "ADB command timed out.");
			}
			return (proc.ExitCode, await stdoutTask, await stderrTask);
		}
		catch (Exception ex)
		{
			return (-1, "", ex.Message);
		}
	}

	private static string SanitizeFileName(string name)
	{
		foreach (char c in Path.GetInvalidFileNameChars())
		{
			name = name.Replace(c, '_');
		}
		return name.Replace(' ', '_');
	}
}
