using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using ParrotTweak.Benchmark;
using ParrotTweak.Catalog;
using ParrotTweak.Models;
using ParrotTweak.Optimization;

namespace ParrotBoost;

public partial class MainWindow
{
	private BackupManager? _tweakBackup;
	private ServiceOptimizer? _tweakServices;
	private PowerPlanOptimizer? _tweakPower;
	private HardwareOptimizer? _tweakHardware;
	private TweakEngine? _tweakEngine;
	private BenchmarkSuite? _benchmarkSuite;
	private bool _tweakHubInitialized;
	private bool _benchmarkRunning;
	private string _activeNavSection = "Dashboard";
	private string _selectedTweakChip = "ALL";
	private bool _hasNvidiaGpu;
	private bool _hasAmdGpu;

	private static readonly HashSet<string> ImportantTweakIds = new(StringComparer.OrdinalIgnoreCase)
	{
		"cm_unpark", "ss_pow", "gd_hws", "p_dvr", "ws_mouse", "no_thr", "p_tel",
		"nat_islc_ram", "nat_gamemode"
	};

	private static readonly (string Id, string Category)[] CuratedTweaks =
	[
		("cm_unpark", "CPU & Power"),
		("ss_pow", "CPU & Power"),
		("cm_prio", "CPU & Power"),
		("cm_mmcss", "CPU & Power"),
		("nra_mem_profile", "CPU & Power"),
		("cm_gtick", "CPU & Power"),
		("ss_3", "CPU & Power"),
		("nra_4", "CPU & Power"),
		("ss_tim", "CPU & Power"),
		("gd_hws", "GPU & Input"),
		("gd_fso", "GPU & Input"),
		("gd_mpo", "GPU & Input"),
		("p_dvr", "GPU & Input"),
		("ws_mouse", "GPU & Input"),
		("di_iq", "GPU & Input"),
		("di_xhci", "GPU & Input"),
		("no_thr", "Network"),
		("no_nag", "Network"),
		("p_dodl", "Network"),
		("is_6", "Network"),
		("p_tel", "Privacy & AI"),
		("is_1", "Privacy & AI"),
		("p_adid", "Privacy & AI"),
		("p_act", "Privacy & AI"),
		("p_loc", "Privacy & AI"),
		("p_feedback", "Privacy & AI"),
		("p_cop", "Privacy & AI"),
		("p_recall", "Privacy & AI"),
		("p_clicktodo", "Privacy & AI"),
		("p_bingweb", "Privacy & AI"),
		("p_paintai", "Privacy & AI"),
		("p_notepadai", "Privacy & AI"),
		("p_edgeai", "Privacy & AI"),
		("p_bg", "Privacy & AI"),
		("ws_vis", "Privacy & AI")
	];

	private static readonly Dictionary<string, (int Order, string Category)> CuratedLookup =
		CuratedTweaks.Select((item, idx) => (item.Id, idx, item.Category))
			.ToDictionary(x => x.Id, x => (x.idx, x.Category), StringComparer.OrdinalIgnoreCase);

	private static readonly string[] ChipCategories =
	[
		"ALL",
		"CPU & Power",
		"GPU & Input",
		"Network",
		"Privacy & AI"
	];

	private sealed class SystemRepairProfile
	{
		public bool HasBluetooth { get; init; }
		public bool HasCamera { get; init; }
		public bool HasScanner { get; init; }
		public bool HasWifi { get; init; }
		public bool HasEthernet { get; init; }
		public bool HasVirtualNic { get; init; }
		public bool HasPrinter { get; init; }
		public bool HasTouchDigitizer { get; init; }
		public bool HasMicrophone { get; init; }
		public bool HasAudioOutput { get; init; }
		public bool UsesOrModifiedIpv6 { get; init; }
		public HashSet<string> DisabledOrProblemDeviceClasses { get; } = new(StringComparer.OrdinalIgnoreCase);
		public HashSet<string> BrokenServices { get; } = new(StringComparer.OrdinalIgnoreCase);
		public HashSet<string> ModifiedSystemPolicies { get; } = new(StringComparer.OrdinalIgnoreCase);
	}

	internal static string L(string key, string fallback = "")
	{
		try
		{
			string val = LocalizationManager.Instance.GetString(key);
			if (!string.IsNullOrEmpty(val) && !string.Equals(val, key, StringComparison.Ordinal))
			{
				return val;
			}
		}
		catch
		{
		}
		return string.IsNullOrEmpty(fallback) ? key : fallback;
	}

	internal void RefreshAllLocalizedViews()
	{
		try
		{
			RefreshTweakHubStatus();
			BuildCategoryChips();
			RenderTweaksList();
			LoadSavedBenchmarkHistory();
			if (_tweakHubInitialized)
			{
				_ = RefreshSmartRepairViewAsync();
			}
			RefreshMobileViewLocalization();
		}
		catch
		{
		}
	}

	private void InitializeTweakHub()
	{
		if (_tweakHubInitialized)
		{
			return;
		}
		_tweakHubInitialized = true;

		try
		{
			string appDataDir = Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
				"ParrotBoost");
			Directory.CreateDirectory(appDataDir);

			_tweakBackup = new BackupManager(appDataDir);
			_tweakServices = new ServiceOptimizer(_tweakBackup);
			_tweakPower = new PowerPlanOptimizer(_tweakBackup);
			_tweakHardware = new HardwareOptimizer(_tweakBackup);
			_tweakEngine = new TweakEngine(_tweakBackup, _tweakServices, _tweakPower, _tweakHardware);
			_benchmarkSuite = new BenchmarkSuite(appDataDir);

			RefreshTweakHubStatus();
			BuildCategoryChips();
			LoadSavedBenchmarkHistory();
			_ = RefreshSmartRepairViewAsync();
		}
		catch (Exception ex)
		{
			Logger.Warn(ex, "Failed to initialize ParrotTweak core hub.");
		}
	}

	private void RefreshTweakHubStatus()
	{
		if (!_tweakHubInitialized || _tweakPower == null)
		{
			return;
		}

		_ = Task.Run(() =>
		{
			try
			{
				var activePlan = _tweakPower.ListInstalledPlans().FirstOrDefault(p => p.IsActive);
				var hw = BenchmarkSuite.DetectHardwareSummary();
				bool foundNvidia = false;
				bool foundAmd = false;
				void CheckGpuVendorString(string? s)
				{
					if (string.IsNullOrWhiteSpace(s)) return;
					string u = s.ToUpperInvariant();
					if (u.Contains("NVIDIA") || u.Contains("GEFORCE") || u.Contains("RTX") || u.Contains("GTX") || u.Contains("QUADRO") || u.Contains("GT "))
						foundNvidia = true;
					if (u.Contains("AMD") || u.Contains("RADEON") || u.Contains("ATI "))
						foundAmd = true;
				}
				CheckGpuVendorString(hw.Gpu);
				foreach (string dg in _detectedDedicatedGpus) CheckGpuVendorString(dg);
				foreach (string ig in _detectedIntegratedGpus) CheckGpuVendorString(ig);
				try
				{
					using var gpuSearcher = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility FROM Win32_VideoController");
					using var gpuResults = gpuSearcher.Get();
					foreach (ManagementBaseObject mo in gpuResults)
					{
						using (mo)
						{
							CheckGpuVendorString(mo["Name"]?.ToString());
							CheckGpuVendorString(mo["AdapterCompatibility"]?.ToString());
						}
					}
				}
				catch
				{
				}
				bool vendorChanged = (_hasNvidiaGpu != foundNvidia) || (_hasAmdGpu != foundAmd);
				_hasNvidiaGpu = foundNvidia;
				_hasAmdGpu = foundAmd;

				Dispatcher.BeginInvoke(() =>
				{
					if (DashActivePlanText != null)
					{
						string planName = string.IsNullOrWhiteSpace(activePlan.Name) ? "Windows Balanced" : activePlan.Name;
						DashActivePlanText.Text = $"{L("Views.PowerPlanPrefix", "Power Plan:")} {planName}";
					}
					if (BenchHardwareSummaryText != null)
					{
						BenchHardwareSummaryText.Text = $"{hw.Cpu} ({hw.LogicalProcessors}T) · {hw.Gpu} · {hw.RamGb:F0} GB RAM";
					}
					if (vendorChanged && _activeNavSection == "Tweaks")
					{
						RenderTweaksList();
					}
				});
			}
			catch
			{
			}
		});
	}

	private void NavSwitch_Click(object sender, RoutedEventArgs e)
	{
		if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string target)
		{
			return;
		}

		if (SettingsOverlay != null && SettingsOverlay.Visibility == Visibility.Visible)
		{
			SettingsOverlay.Visibility = Visibility.Collapsed;
			SettingsOverlay.IsHitTestVisible = false;
		}

		_activeNavSection = target;

		if (MainDashboard != null) MainDashboard.Visibility = target == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
		if (BenchmarksView != null) BenchmarksView.Visibility = target == "Benchmarks" ? Visibility.Visible : Visibility.Collapsed;
		if (TweaksView != null) TweaksView.Visibility = target == "Tweaks" ? Visibility.Visible : Visibility.Collapsed;
		if (CleanupView != null) CleanupView.Visibility = target == "Cleanup" ? Visibility.Visible : Visibility.Collapsed;
		if (RepairView != null) RepairView.Visibility = target == "Repair" ? Visibility.Visible : Visibility.Collapsed;
		if (UpdatesView != null) UpdatesView.Visibility = target == "Updates" ? Visibility.Visible : Visibility.Collapsed;
		if (MobileSyncView != null) MobileSyncView.Visibility = target == "Mobile" ? Visibility.Visible : Visibility.Collapsed;

		UpdateNavButtonHighlight(NavDashboardBtn, target == "Dashboard");
		UpdateNavButtonHighlight(NavBenchmarksBtn, target == "Benchmarks");
		UpdateNavButtonHighlight(NavTweaksBtn, target == "Tweaks");
		UpdateNavButtonHighlight(NavCleanupBtn, target == "Cleanup");
		UpdateNavButtonHighlight(NavRepairBtn, target == "Repair");
		UpdateNavButtonHighlight(NavUpdatesBtn, target == "Updates");
		UpdateNavButtonHighlight(NavMobileBtn, target == "Mobile");

		if (target == "Tweaks" && TweaksListPanel != null && TweaksListPanel.Children.Count == 0)
		{
			RenderTweaksList();
		}
		if (target == "Benchmarks")
		{
			LoadSavedBenchmarkHistory();
		}
		if (target == "Updates" && UpdatesListPanel != null && UpdatesListPanel.Children.Count == 0)
		{
			_ = RunUpdatesAndDriversScanAsync();
		}
		if (target == "Mobile")
		{
			InitializeMobileSyncView();
		}
	}

	private void UpdateNavButtonHighlight(System.Windows.Controls.Button? btn, bool active)
	{
		if (btn == null) return;
		if (active)
		{
			btn.SetResourceReference(Control.BackgroundProperty, "ColorPrimarySoft");
			btn.SetResourceReference(Control.ForegroundProperty, "ColorPrimaryBrush");
		}
		else
		{
			btn.Background = System.Windows.Media.Brushes.Transparent;
			btn.SetResourceReference(Control.ForegroundProperty, "TextSecondary");
		}
	}

	private static string FormatSimpleActionToast(TweakExecutionResult res)
	{
		if (!res.Success)
		{
			return L("Views.ToastError", "Something went wrong.");
		}
		string raw = (res.Message ?? string.Empty).Trim();
		if (raw.Contains("0 repaired", StringComparison.OrdinalIgnoreCase)
			|| raw.Contains("Re-enabled 0 of", StringComparison.OrdinalIgnoreCase)
			|| raw.Contains("no changes", StringComparison.OrdinalIgnoreCase)
			|| raw.Contains("already healthy", StringComparison.OrdinalIgnoreCase))
		{
			return L("Views.ToastNoChanges", "No changes needed.");
		}
		return L("Views.ToastSuccess", "Done.");
	}

	private async void QuickAction_Click(object sender, RoutedEventArgs e)
	{
		if (_tweakEngine == null || sender is not System.Windows.Controls.Button btn || btn.Tag is not string actionId)
		{
			return;
		}

		btn.IsEnabled = false;
		string busyTitle = actionId switch
		{
			"cm_ram" => L("Views.BusyCleaningRam", "Freeing unused memory (RAM)..."),
			"cm_dns" => L("Views.BusyFlushingDns", "Refreshing network DNS cache..."),
			"cm_shader" => L("Views.BusyClearingShaders", "Clearing graphics shader cache..."),
			"nb_privacy_safe" => L("Views.BusyApplyingPrivacy", "Applying recommended privacy settings..."),
			_ => L("Views.BusyWorking", "Working...")
		};
		ShowBusyOverlay(busyTitle);
		try
		{
			TweakExecutionResult res = await Task.Run(() => _tweakEngine.RunAction(actionId));
			HideBusyOverlay();
			ShowInAppToast(FormatSimpleActionToast(res), "ParrotBoost", res.Success ? "info" : "warning");
			RefreshTweakHubStatus();
			if (_activeNavSection == "Tweaks")
			{
				RenderTweaksList();
			}
			else if (_activeNavSection == "Repair")
			{
				await RefreshSmartRepairViewAsync();
			}
		}
		catch (Exception ex)
		{
			HideBusyOverlay();
			ShowInAppToast(ex.Message, "ParrotBoost", "warning");
		}
		finally
		{
			HideBusyOverlay();
			btn.IsEnabled = true;
		}
	}

	private async void QuickRestorePoint_Click(object sender, RoutedEventArgs e)
	{
		if (sender is System.Windows.Controls.Button btn)
		{
			btn.IsEnabled = false;
		}
		try
		{
			var result = await Task.Run(() => BackupManager.CreateSystemRestorePoint("ParrotBoost Snapshot"));
			ShowInAppToast(result.Message, result.Success ? "Restore Point Created" : "Restore Point", result.Success ? "info" : "warning");
		}
		finally
		{
			if (sender is System.Windows.Controls.Button b)
			{
				b.IsEnabled = true;
			}
		}
	}

	// =========================================================================
	// BENCHMARKS VIEW (Unified Cards + Local History + Clear Results)
	// =========================================================================
	private void LoadSavedBenchmarkHistory()
	{
		if (_benchmarkSuite == null || BenchResultsPanel == null || _benchmarkRunning)
		{
			return;
		}

		try
		{
			var history = _benchmarkSuite.LoadHistory();
			if (history.Count == 0)
			{
				BenchResultsPanel.Children.Clear();
				if (BenchOverallScoreText != null)
				{
					BenchOverallScoreText.Text = string.Empty;
					BenchOverallScoreText.Visibility = Visibility.Collapsed;
				}
				if (BenchOverallRatingPill != null) BenchOverallRatingPill.Visibility = Visibility.Collapsed;
				if (BenchOverallDeltaText != null) BenchOverallDeltaText.Text = L("Views.NoBenchSaved", "No benchmark runs saved yet");
				if (BenchProgressText != null) BenchProgressText.Text = L("Views.Ready", "Ready");
				if (BenchHistoryHeader != null) BenchHistoryHeader.Visibility = Visibility.Collapsed;
				if (BenchHistoryPanel != null) BenchHistoryPanel.Children.Clear();

				var previewGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
				var previewItems = new (string Id, string Title, string Desc)[]
				{
					("smoothness", L("Views.BenchModeSmoothness", "Smoothness (240 Hz)"), L("Views.BenchModSmoothnessDesc", "Screen smoothness & frame stability")),
					("cpu", L("Views.BenchModeCpu", "CPU Compute"), L("Views.BenchModCpuDesc", "Processor speed")),
					("gpu", L("Views.BenchModeGpu", "GPU (D3D11)"), L("Views.BenchModGpuDesc", "3D graphics & gaming speed")),
					("memory", L("Views.BenchModeMemory", "Memory Latency"), L("Views.BenchModMemoryDesc", "RAM speed & response time")),
					("storage", L("Views.BenchModeStorage", "Storage 4K/Seq"), L("Views.BenchModStorageDesc", "Drive read & write speed"))
				};
				string readyText = L("Views.Ready", "Ready");
				foreach (var item in previewItems)
				{
					var card = CreateThemedCard(new Thickness(15, 13, 15, 13), new Thickness(4));
					var row = new Grid();
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

					var icon = BuildVectorIcon(GetBenchmarkIconData(item.Id), 16, "ColorPrimaryBrush", new Thickness(0, 0, 12, 0));
					var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
					info.Children.Add(CreateThemedText(item.Title, 12.5, "TextPrimary", FontWeights.Bold, TextTrimming.CharacterEllipsis));
					info.Children.Add(CreateThemedText(item.Desc, 11, "TextSecondary", FontWeights.Normal, TextTrimming.CharacterEllipsis));

					var statusBadge = new Border
					{
						CornerRadius = new CornerRadius(6),
						BorderThickness = new Thickness(1),
						Padding = new Thickness(8, 3, 8, 3),
						VerticalAlignment = VerticalAlignment.Center
					};
					statusBadge.SetResourceReference(Border.BackgroundProperty, "SubtleCardBackground");
					statusBadge.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
					statusBadge.Child = CreateThemedText(readyText, 10.5, "TextSecondary", FontWeights.SemiBold);

					Grid.SetColumn(icon, 0);
					Grid.SetColumn(info, 1);
					Grid.SetColumn(statusBadge, 2);
					row.Children.Add(icon);
					row.Children.Add(info);
					row.Children.Add(statusBadge);
					card.Child = row;
					previewGrid.Children.Add(card);
				}
				BenchResultsPanel.Children.Add(previewGrid);
				return;
			}

			var latest = history[^1];
			RenderBenchmarkResult(latest, isSavedHistory: true);
			RenderBenchmarkHistoryStrip(history);
		}
		catch
		{
		}
	}

	private void ClearBenchHistoryBtn_Click(object sender, RoutedEventArgs e)
	{
		if (_benchmarkSuite == null || _benchmarkRunning)
		{
			return;
		}
		_benchmarkSuite.ClearHistory();
		LoadSavedBenchmarkHistory();
		ShowInAppToast(L("Views.NoBenchSaved", "Saved benchmark results have been cleared."), L("Nav.Benchmarks", "Benchmarks"), "info");
	}

	private void ExportBenchReportBtn_Click(object sender, RoutedEventArgs e)
	{
		if (_benchmarkSuite == null || _benchmarkRunning)
		{
			return;
		}

		var history = _benchmarkSuite.LoadHistory();
		if (history.Count == 0)
		{
			ShowInAppToast(L("Views.RunBenchFirstToast", "Run a benchmark first before downloading a report."), L("Nav.Benchmarks", "Benchmarks"), "warning");
			return;
		}

		BenchmarkRunResult latest = history[^1];
		float? liveCpuTemp = _hardwareTelemetry?.TryGetCpuTemperature();
		if ((!liveCpuTemp.HasValue || liveCpuTemp.Value <= 0f) && _lastCpuTemp > 0f)
		{
			liveCpuTemp = _lastCpuTemp;
		}
		float? liveGpuTemp = _hardwareTelemetry?.TryGetGpuTemperature();
		if ((!liveGpuTemp.HasValue || liveGpuTemp.Value <= 0f) && _lastGpuTemp > 0f)
		{
			liveGpuTemp = _lastGpuTemp;
		}

		var (memPct, availBytes, totalBytes) = GetPhysicalMemoryStatus();
		double totalGb = totalBytes > 0 ? totalBytes / 1073741824.0 : latest.Hardware.RamGb;
		double usedGb = totalBytes > availBytes ? (totalBytes - availBytes) / 1073741824.0 : 0.0;
		string planLabel = DashActivePlanText?.Text?.Replace("Power Plan:", "").Trim() ?? "Balanced";
		if (string.IsNullOrWhiteSpace(planLabel) || planLabel.Contains("Detecting", StringComparison.OrdinalIgnoreCase))
		{
			planLabel = IsBoostActive ? "Turbo Parrot" : "Windows Balanced";
		}

		var dlg = new Microsoft.Win32.SaveFileDialog
		{
			Title = L("Views.SaveReportDlgTitle", "Save ParrotBoost JGS Benchmark Report"),
			FileName = $"ParrotBoost_Benchmark_Report_{DateTime.Now:yyyy-MM-dd_HHmm}.html",
			DefaultExt = ".html",
			Filter = "HTML Report (*.html)|*.html|Text Summary (*.txt)|*.txt",
			InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
		};

		if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FileName))
		{
			return;
		}

		try
		{
			bool asText = dlg.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
			string content = asText
				? BuildBenchmarkReportText(latest, history, liveCpuTemp, liveGpuTemp, _lastCpuLoad, _lastGpuLoad, memPct, usedGb, totalGb, IsBoostActive, planLabel)
				: BuildBenchmarkReportHtml(latest, history, liveCpuTemp, liveGpuTemp, _lastCpuLoad, _lastGpuLoad, memPct, usedGb, totalGb, IsBoostActive, planLabel);

			File.WriteAllText(dlg.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			ShowInAppToast(string.Format(L("Views.ReportSavedToast", "Benchmark report saved: {0}"), Path.GetFileName(dlg.FileName)), L("Views.ReportDownloadedTitle", "Report Downloaded"), "info");

			try
			{
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
			}
			catch
			{
			}
		}
		catch (Exception ex)
		{
			ShowInAppToast(ex.Message, L("Views.ReportErrorTitle", "Report Error"), "warning");
		}
	}

	internal static string LoadEmbeddedJgsLogoBase64()
	{
		try
		{
			Assembly asm = typeof(MainWindow).Assembly;
			using Stream? s = asm.GetManifestResourceStream("ParrotBoost.jgs_logo.png");
			if (s != null)
			{
				using var ms = new MemoryStream();
				s.CopyTo(ms);
				return Convert.ToBase64String(ms.ToArray());
			}
		}
		catch
		{
		}
		return string.Empty;
	}

	internal static string BuildBenchmarkReportHtml(
		BenchmarkRunResult latest,
		IReadOnlyList<BenchmarkRunResult> history,
		float? cpuTempC,
		float? gpuTempC,
		float cpuLoadPct,
		float gpuLoadPct,
		uint ramLoadPct,
		double ramUsedGb,
		double ramTotalGb,
		bool boostActive,
		string powerPlanName)
	{
		static string Esc(string? s) => WebUtility.HtmlEncode((s ?? string.Empty).Replace("\u2014", "-"));

		string logoB64 = LoadEmbeddedJgsLogoBase64();
		string logoImgTag = !string.IsNullOrEmpty(logoB64)
			? $"<img src=\"data:image/png;base64,{logoB64}\" alt=\"JGS-Team\" class=\"jgs-parrot\" />"
			: "";

		string sensorNa = L("Views.RepSensorNa", "Sensor N/A");
		string cpuTempStr = cpuTempC.HasValue && cpuTempC.Value > 0f ? $"{cpuTempC.Value:F1} &deg;C" : Esc(sensorNa);
		string gpuTempStr = gpuTempC.HasValue && gpuTempC.Value > 0f ? $"{gpuTempC.Value:F1} &deg;C" : Esc(sensorNa);
		string boostBadge = boostActive ? L("Views.RepActive", "ACTIVE (Optimized)") : L("Views.RepStandby", "Standby (Default)");
		string deltaSummary = latest.PreviousOverallScore > 0
			? string.Format(L("Views.VsPrevious", "{0}{1}% vs previous ({2} pts)"), latest.OverallDeltaPercent >= 0 ? "+" : "", $"{latest.OverallDeltaPercent:F1}", $"{latest.PreviousOverallScore:N0}")
			: L("Views.RepBaseline", "Baseline run recorded locally");
		string loadWord = Esc(L("Views.RepLoadSuffix", "load"));

		var sb = new StringBuilder(16384);
		sb.AppendLine("<!DOCTYPE html>");
		sb.AppendLine("<html lang=\"en\"><head><meta charset=\"UTF-8\" />");
		sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />");
		sb.AppendLine($"<title>{Esc(L("Views.RepTitle", "ParrotBoost Benchmark Report - JGS-Team"))}</title>");
		sb.AppendLine("<style>");
		sb.AppendLine("*{box-sizing:border-box;margin:0;padding:0;-webkit-print-color-adjust:exact;print-color-adjust:exact}");
		sb.AppendLine("body{background:#121312;color:#eff7f3;font-family:'Segoe UI',Inter,system-ui,sans-serif;padding:34px 20px;line-height:1.5}");
		sb.AppendLine(".wrap{max-width:980px;margin:0 auto;background:#1e1f1c;border:1px solid #2c2e2a;border-radius:16px;padding:30px;box-shadow:0 24px 64px rgba(0,0,0,0.45)}");
		sb.AppendLine(".top{display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:16px;padding-bottom:22px;border-bottom:1px solid #2c2e2a}");
		sb.AppendLine(".brand{display:flex;align-items:center;gap:14px}");
		sb.AppendLine(".jgs-parrot{width:52px;height:52px;image-rendering:pixelated;background:#161715;border:1px solid #2c2e2a;border-radius:12px;padding:6px}");
		sb.AppendLine(".jgs-word{font-size:24px;font-weight:900;letter-spacing:-0.02em;font-style:italic}");
		sb.AppendLine(".jgs-word .pb-parrot{color:#eff7f3}.jgs-word .pb-boost{background:linear-gradient(90deg,#2ecc71 0%,#84cc16 42%,#eab308 72%,#f97316 100%);-webkit-background-clip:text;background-clip:text;color:transparent;-webkit-text-fill-color:transparent}.jgs-word .pb-by{font-size:13px;font-weight:700;font-style:normal;color:#98a09b;margin-left:8px}");
		sb.AppendLine(".sub{font-size:12.5px;color:#98a09b;font-weight:600}");
		sb.AppendLine(".print-btn,.gh-btn{background:#2ecc71;color:#121312;border:none;border-radius:8px;padding:9px 16px;font-weight:800;font-size:12.5px;cursor:pointer;text-decoration:none;display:inline-block}");
		sb.AppendLine(".rating-pill{display:inline-block;background:rgba(46,204,113,0.14);border:1px solid #2ecc71;color:#2ecc71;border-radius:99px;padding:3px 10px;font-size:11.5px;font-weight:800;margin-bottom:6px}");
		sb.AppendLine(".hero{display:grid;grid-template-columns:1.1fr 1.9fr;gap:16px;margin-top:22px}");
		sb.AppendLine(".box{background:#161715;border:1px solid #2c2e2a;border-radius:12px;padding:18px}");
		sb.AppendLine(".kicker{font-size:11px;font-weight:800;letter-spacing:0.1em;text-transform:uppercase;color:#98a09b}");
		sb.AppendLine(".big-score{font-size:40px;font-weight:900;color:#2ecc71;margin:4px 0}");
		sb.AppendLine(".delta{font-size:12.5px;color:#98a09b;font-weight:600}");
		sb.AppendLine(".thermals{display:grid;grid-template-columns:repeat(2,1fr);gap:10px;margin-top:10px}");
		sb.AppendLine(".t-cell{background:#1e1f1c;border:1px solid #2c2e2a;border-radius:9px;padding:10px 12px}");
		sb.AppendLine(".t-lbl{font-size:11px;color:#98a09b;font-weight:700;text-transform:uppercase}");
		sb.AppendLine(".t-val{font-size:17px;font-weight:800;color:#eff7f3;margin-top:2px}.t-val span{color:#2ecc71;font-size:13px;margin-left:6px}");
		sb.AppendLine(".specs{margin-top:16px;display:grid;grid-template-columns:repeat(2,1fr);gap:8px 18px;font-size:12.8px;color:#eff7f3}");
		sb.AppendLine(".specs strong{color:#98a09b;font-weight:700}");
		sb.AppendLine(".mods{display:grid;grid-template-columns:repeat(2,1fr);gap:14px;margin-top:20px}");
		sb.AppendLine(".mod-head{display:flex;justify-content:space-between;align-items:center;margin-bottom:8px}");
		sb.AppendLine(".mod-title{font-weight:800;font-size:13.5px;letter-spacing:0.04em;text-transform:uppercase}");
		sb.AppendLine(".mod-pts{font-weight:800;font-size:14.5px;color:#2ecc71}");
		sb.AppendLine(".bar{height:6px;background:#2c2e2a;border-radius:99px;overflow:hidden;margin-bottom:10px}");
		sb.AppendLine(".fill{height:100%;background:#2ecc71;border-radius:99px}");
		sb.AppendLine(".m-row{display:flex;justify-content:space-between;font-size:12.2px;padding:3px 0;border-bottom:1px solid rgba(255,255,255,0.06)}");
		sb.AppendLine(".m-row:last-child{border-bottom:none}.m-lbl{color:#98a09b}.m-val{font-weight:700;color:#eff7f3}");
		sb.AppendLine(".hist{margin-top:22px}.hist table{width:100%;border-collapse:collapse;font-size:12.5px;margin-top:8px}");
		sb.AppendLine(".hist th,.hist td{text-align:left;padding:8px 10px;border-bottom:1px solid #2c2e2a}.hist th{color:#98a09b;font-size:11px;text-transform:uppercase}");
		sb.AppendLine(".foot{margin-top:22px;padding-top:14px;border-top:1px solid #2c2e2a;display:flex;justify-content:flex-end;font-size:11.5px;color:#98a09b}");
		sb.AppendLine("@page{margin:12mm}");
		sb.AppendLine("@media print{body{background:#fff;color:#1e1f1c;padding:0}.wrap{box-shadow:none;border:1px solid #d2e0d8;background:#fff;color:#1e1f1c}.print-btn,.foot{display:none}.box,.t-cell,.jgs-parrot{background:#eff7f3;border-color:#d2e0d8}.t-val,.m-val,.mod-title,.specs,.jgs-word .pb-parrot{color:#1e1f1c}.jgs-word .pb-boost{background:linear-gradient(90deg,#2ecc71 0%,#84cc16 42%,#eab308 72%,#f97316 100%);-webkit-background-clip:text;background-clip:text;color:transparent;-webkit-text-fill-color:transparent}.sub,.kicker,.delta,.t-lbl,.specs strong,.m-lbl,.hist th,.jgs-word .pb-by{color:#446050}.m-row{border-bottom-color:#d2e0d8}}");
		sb.AppendLine("@media(max-width:720px){.hero,.mods,.specs{grid-template-columns:1fr}}");
		sb.AppendLine("</style></head><body><div class=\"wrap\">");

		string ratingLabel = latest.OverallScore >= 1400
			? L("Views.BenchRateGreat", "Great performance")
			: (latest.OverallScore >= 900 ? L("Views.BenchRateGood", "Good performance") : L("Views.BenchRateBasic", "Basic - Boost recommended"));

		sb.AppendLine("<div class=\"top\"><div class=\"brand\">");
		sb.AppendLine(logoImgTag);
		sb.AppendLine("<div><div class=\"jgs-word\"><span class=\"pb-parrot\">Parrot</span><span class=\"pb-boost\">Boost</span><span class=\"pb-by\">JGS-Team</span></div>");
		sb.AppendLine($"<div class=\"sub\">{Esc(L("Views.RepSubtitle", "System Benchmark & Thermal Diagnostic Report"))} &middot; {Esc(latest.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"))}</div></div></div>");
		sb.AppendLine($"<button class=\"print-btn\" onclick=\"window.print()\">{Esc(L("Views.RepPrintPdf", "Print / Save PDF"))}</button></div>");

		sb.AppendLine("<div class=\"hero\">");
		sb.AppendLine($"<div class=\"box\"><div class=\"kicker\">{Esc(L("Views.RepOverall", "Overall Performance Score"))}</div>");
		sb.AppendLine($"<div class=\"big-score\">{latest.OverallScore:N0} pts</div>");
		sb.AppendLine($"<div class=\"rating-pill\">{Esc(ratingLabel)}</div>");
		sb.AppendLine($"<div class=\"delta\">{Esc(L("Views.RepMode", "Mode:"))} {Esc(latest.Mode.ToUpperInvariant())} &middot; {Esc(deltaSummary)}</div></div>");

		sb.AppendLine($"<div class=\"box\"><div class=\"kicker\">{Esc(L("Views.RepLiveSnapshot", "Live Temperatures & System Load Snapshot"))}</div><div class=\"thermals\">");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">{Esc(L("Views.RepCpuTempLoad", "CPU Temp & Load"))}</div><div class=\"t-val\">{cpuTempStr}<span>({cpuLoadPct:F0}% {loadWord})</span></div></div>");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">{Esc(L("Views.RepGpuTempLoad", "GPU Temp & Load"))}</div><div class=\"t-val\">{gpuTempStr}<span>({gpuLoadPct:F0}% {loadWord})</span></div></div>");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">{Esc(L("Views.RepMemUsage", "Memory Usage"))}</div><div class=\"t-val\">{ramUsedGb:F1} / {ramTotalGb:F0} GB<span>({ramLoadPct}%)</span></div></div>");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">{Esc(L("Views.RepBoostPlan", "Boost & Power Plan"))}</div><div class=\"t-val\" style=\"font-size:13.5px\">{Esc(boostBadge)}<span>{Esc(powerPlanName)}</span></div></div>");
		sb.AppendLine("</div></div></div>");

		sb.AppendLine("<div class=\"box specs\">");
		sb.AppendLine($"<div><strong>{Esc(L("Views.RepCpu", "Processor:"))}</strong> {Esc(latest.Hardware.Cpu)} ({latest.Hardware.LogicalProcessors} {Esc(L("Views.RepThreads", "Threads"))})</div>");
		sb.AppendLine($"<div><strong>{Esc(L("Views.RepGpu", "Graphics:"))}</strong> {Esc(latest.Hardware.Gpu)}</div>");
		sb.AppendLine($"<div><strong>{Esc(L("Views.RepRam", "Installed RAM:"))}</strong> {latest.Hardware.RamGb:F1} GB</div>");
		sb.AppendLine($"<div><strong>{Esc(L("Views.RepDrive", "System Drive:"))}</strong> {Esc(latest.Hardware.SystemDrive)} ({Esc(Environment.OSVersion.VersionString)})</div>");
		sb.AppendLine("</div>");

		sb.AppendLine("<div class=\"mods\">");
		foreach (BenchmarkModuleResult mod in latest.Modules)
		{
			double barPct = Math.Clamp(mod.Score / 20.0, 5.0, 100.0);
			string modDelta = mod.PreviousScore > 0
				? $" ({(mod.DeltaPercent >= 0 ? "+" : "")}{mod.DeltaPercent:F1}%)"
				: "";
			sb.AppendLine("<div class=\"box\">");
			sb.AppendLine($"<div class=\"mod-head\"><span class=\"mod-title\">{Esc(mod.Label)}</span><span class=\"mod-pts\">{mod.Score:N0} pts{Esc(modDelta)}</span></div>");
			sb.AppendLine($"<div class=\"bar\"><div class=\"fill\" style=\"width:{barPct:F1}%\"></div></div>");
			foreach (var kv in mod.Metrics)
			{
				if (!BenchmarkSuite.MetricCatalog.TryGetValue(kv.Key, out var info)) continue;
				string valTxt = $"{kv.Value.ToString($"F{info.Decimals}")} {info.Unit}";
				sb.AppendLine($"<div class=\"m-row\"><span class=\"m-lbl\">{Esc(info.Label)}</span><span class=\"m-val\">{Esc(valTxt)}</span></div>");
			}
			sb.AppendLine("</div>");
		}
		sb.AppendLine("</div>");

		if (history.Count > 1)
		{
			sb.AppendLine($"<div class=\"box hist\"><div class=\"kicker\">{Esc(L("Views.RepHistory", "Recent Local Benchmark History"))}</div><table><thead><tr><th>{Esc(L("Views.RepDate", "Date"))}</th><th>{Esc(L("Views.RepMode", "Mode:").TrimEnd(':'))}</th><th>{Esc(L("Views.RepHardware", "Hardware"))}</th><th>{Esc(L("Views.RepScore", "Score"))}</th></tr></thead><tbody>");
			foreach (var run in history.Reverse().Take(6))
			{
				sb.AppendLine($"<tr><td>{Esc(run.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm"))}</td><td>{Esc(run.Mode.ToUpperInvariant())}</td><td>{Esc(run.Hardware.Cpu)}</td><td style=\"color:#2ecc71;font-weight:700\">{run.OverallScore:N0} pts</td></tr>");
			}
			sb.AppendLine("</tbody></table></div>");
		}

		sb.AppendLine("<div class=\"foot\"><a href=\"https://github.com/JGS-Team/ParrotBoost\" target=\"_blank\" class=\"gh-btn\">ParrotBoost</a></div>");
		sb.AppendLine("</div></body></html>");

		return sb.ToString().Replace("\u2014", "-");
	}

	internal static string BuildBenchmarkReportText(
		BenchmarkRunResult latest,
		IReadOnlyList<BenchmarkRunResult> history,
		float? cpuTempC,
		float? gpuTempC,
		float cpuLoadPct,
		float gpuLoadPct,
		uint ramLoadPct,
		double ramUsedGb,
		double ramTotalGb,
		bool boostActive,
		string powerPlanName)
	{
		var sb = new StringBuilder();
		sb.AppendLine("============================================================");
		sb.AppendLine(" JGS-TEAM PARROTBOOST - BENCHMARK & THERMAL REPORT");
		sb.AppendLine("============================================================");
		sb.AppendLine($"Date:         {latest.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
		sb.AppendLine($"Mode:         {latest.Mode.ToUpperInvariant()}");
		sb.AppendLine($"Overall:      {latest.OverallScore:N0} pts");
		sb.AppendLine($"Boost State:  {(boostActive ? "ACTIVE" : "Standby")} (Plan: {powerPlanName})");
		sb.AppendLine($"CPU Thermal:  {(cpuTempC.HasValue && cpuTempC.Value > 0f ? $"{cpuTempC.Value:F1} C" : "N/A")} ({cpuLoadPct:F0}% load)");
		sb.AppendLine($"GPU Thermal:  {(gpuTempC.HasValue && gpuTempC.Value > 0f ? $"{gpuTempC.Value:F1} C" : "N/A")} ({gpuLoadPct:F0}% load)");
		sb.AppendLine($"Memory:       {ramUsedGb:F1} / {ramTotalGb:F0} GB ({ramLoadPct}%)");
		sb.AppendLine($"Processor:    {latest.Hardware.Cpu} ({latest.Hardware.LogicalProcessors} Threads)");
		sb.AppendLine($"Graphics:     {latest.Hardware.Gpu}");
		sb.AppendLine($"System Drive: {latest.Hardware.SystemDrive}");
		sb.AppendLine("------------------------------------------------------------");
		foreach (var mod in latest.Modules)
		{
			sb.AppendLine($"[{mod.Label.ToUpperInvariant()}] {mod.Score:N0} pts");
			foreach (var kv in mod.Metrics)
			{
				if (!BenchmarkSuite.MetricCatalog.TryGetValue(kv.Key, out var info)) continue;
				sb.AppendLine($"  - {info.Label}: {kv.Value.ToString($"F{info.Decimals}")} {info.Unit}");
			}
		}
		sb.AppendLine("============================================================");
		return sb.ToString().Replace("\u2014", "-");
	}

	private async void RunBenchmarkBtn_Click(object sender, RoutedEventArgs e)
	{
		if (_benchmarkSuite == null || _benchmarkRunning)
		{
			return;
		}

		_benchmarkRunning = true;
		RunBenchmarkBtn.IsEnabled = false;
		if (ClearBenchHistoryBtn != null) ClearBenchHistoryBtn.IsEnabled = false;
		if (ExportBenchReportBtn != null) ExportBenchReportBtn.IsEnabled = false;
		BenchResultsPanel.Children.Clear();

		BenchmarkMode mode = BenchmarkMode.Full;
		if (BenchModeSelector.SelectedItem is ComboBoxItem item && item.Tag is string tagStr && Enum.TryParse<BenchmarkMode>(tagStr, true, out var parsed))
		{
			mode = parsed;
		}

		BenchProgressText.Text = string.Format(L("Views.BenchRunningFmt", "Testing {0}..."), mode);
		if (BenchOverallScoreText != null)
		{
			BenchOverallScoreText.Text = string.Empty;
			BenchOverallScoreText.Visibility = Visibility.Collapsed;
		}
		BenchOverallDeltaText.Text = L("Views.BenchMeasuringDesc", "Please wait while we test your PC speed...");
		if (BenchOverallRatingPill != null) BenchOverallRatingPill.Visibility = Visibility.Collapsed;
		if (BenchActiveProgressBar != null) BenchActiveProgressBar.Visibility = Visibility.Visible;
		ShowBusyOverlay(L("Views.BusyBenchmark", "Testing PC performance..."), string.Format(L("Views.BenchRunningFmt", "Testing {0}..."), mode));

		try
		{
			var result = await Task.Run(() => _benchmarkSuite.Run(mode, 2, msg =>
			{
				Dispatcher.BeginInvoke(() =>
				{
					if (BenchProgressText != null)
					{
						BenchProgressText.Text = msg;
					}
					ShowBusyOverlay(L("Views.BusyBenchmark", "Testing PC performance..."), msg);
				});
			}));

			HideBusyOverlay();
			RenderBenchmarkResult(result, isSavedHistory: false);
			RenderBenchmarkHistoryStrip(_benchmarkSuite.LoadHistory());
		}
		catch (Exception ex)
		{
			HideBusyOverlay();
			BenchProgressText.Text = ex.Message;
		}
		finally
		{
			HideBusyOverlay();
			_benchmarkRunning = false;
			RunBenchmarkBtn.IsEnabled = true;
			if (ClearBenchHistoryBtn != null) ClearBenchHistoryBtn.IsEnabled = true;
			if (ExportBenchReportBtn != null) ExportBenchReportBtn.IsEnabled = true;
			if (BenchActiveProgressBar != null) BenchActiveProgressBar.Visibility = Visibility.Collapsed;
		}
	}

	private void RenderBenchmarkResult(BenchmarkRunResult result, bool isSavedHistory)
	{
		BenchResultsPanel.Children.Clear();

		if (BenchOverallScoreText != null)
		{
			BenchOverallScoreText.Text = $"{result.OverallScore:N0} pts";
			BenchOverallScoreText.Visibility = Visibility.Visible;
		}
		if (BenchOverallRatingPill != null && BenchOverallRatingText != null)
		{
			BenchOverallRatingText.Text = result.OverallScore >= 1400
				? L("Views.BenchRateGreat", "Great performance")
				: (result.OverallScore >= 900 ? L("Views.BenchRateGood", "Good performance") : L("Views.BenchRateBasic", "Basic - Boost recommended"));
			BenchOverallRatingPill.Visibility = Visibility.Visible;
		}
		if (result.PreviousOverallScore > 0)
		{
			string sign = result.OverallDeltaPercent >= 0 ? "+" : "";
			BenchOverallDeltaText.Text = string.Format(L("Views.VsPrevious", "{0}{1}% vs previous ({2} pts)"), sign, $"{result.OverallDeltaPercent:F1}", $"{result.PreviousOverallScore:N0}");
		}
		else
		{
			BenchOverallDeltaText.Text = L("Views.BaselineSaved", "Baseline score saved locally");
		}

		BenchProgressText.Text = isSavedHistory
			? string.Format(L("Views.LastRunFmt", "Last run: {0} ({1})"), result.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), result.Mode)
			: string.Format(L("Views.FinishedSavedFmt", "Finished {0} - Saved"), result.Timestamp.LocalDateTime.ToString("HH:mm:ss"));

		var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
		foreach (var mod in result.Modules)
		{
			grid.Children.Add(BuildBenchmarkModuleCard(mod));
		}
		BenchResultsPanel.Children.Add(grid);
	}

	private void RenderBenchmarkHistoryStrip(IReadOnlyList<BenchmarkRunResult> history)
	{
		if (BenchHistoryPanel == null || BenchHistoryHeader == null) return;
		BenchHistoryPanel.Children.Clear();

		var recent = history.Reverse().Take(6).ToList();
		if (recent.Count == 0)
		{
			BenchHistoryHeader.Visibility = Visibility.Collapsed;
			return;
		}

		BenchHistoryHeader.Visibility = Visibility.Visible;
		foreach (var run in recent)
		{
			var row = new Border
			{
				CornerRadius = new CornerRadius(8),
				BorderThickness = new Thickness(1),
				Padding = new Thickness(14, 9, 14, 9),
				Margin = new Thickness(4, 0, 4, 6)
			};
			row.SetResourceReference(Border.BackgroundProperty, "CardBackground");
			row.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

			var g = new Grid();
			var left = new TextBlock
			{
				Text = $"{run.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm}   ·   {run.Mode.ToUpperInvariant()}   ·   {run.Hardware.Cpu}",
				FontSize = 11.5,
				VerticalAlignment = VerticalAlignment.Center,
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			left.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

			string delta = run.PreviousOverallScore > 0
				? $"  ({(run.OverallDeltaPercent >= 0 ? "+" : "")}{run.OverallDeltaPercent:F1}%)"
				: "";
			var right = new TextBlock
			{
				Text = $"{run.OverallScore:N0} pts{delta}",
				FontSize = 12,
				FontWeight = FontWeights.Bold,
				HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
				VerticalAlignment = VerticalAlignment.Center
			};
			right.SetResourceReference(TextBlock.ForegroundProperty, "ColorPrimaryBrush");

			g.Children.Add(left);
			g.Children.Add(right);
			row.Child = g;
			BenchHistoryPanel.Children.Add(row);
		}
	}

	private Border BuildBenchmarkModuleCard(BenchmarkModuleResult mod)
	{
		var card = new Border
		{
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(1),
			Padding = new Thickness(15, 13, 15, 13),
			Margin = new Thickness(4)
		};
		card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
		card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

		var root = new StackPanel();
		var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
		headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		var titlePanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
		titlePanel.Children.Add(BuildVectorIcon(GetBenchmarkIconData(mod.Id), 15, "ColorPrimaryBrush", new Thickness(0, 0, 8, 0)));

		var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
		var title = new TextBlock
		{
			Text = mod.Label.ToUpperInvariant(),
			FontSize = 12,
			FontWeight = FontWeights.Bold,
			VerticalAlignment = VerticalAlignment.Center
		};
		title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
		string modDesc = (mod.Id ?? "").ToLowerInvariant() switch
		{
			"smoothness" => L("Views.BenchModSmoothnessDesc", "Screen smoothness & frame stability"),
			"cpu" => L("Views.BenchModCpuDesc", "Processor speed"),
			"gpu" => L("Views.BenchModGpuDesc", "3D graphics & gaming speed"),
			"memory" => L("Views.BenchModMemoryDesc", "RAM speed & response time"),
			"storage" => L("Views.BenchModStorageDesc", "Drive read & write speed"),
			_ => string.Empty
		};
		titleStack.Children.Add(title);
		if (!string.IsNullOrEmpty(modDesc))
		{
			var descTxt = new TextBlock
			{
				Text = modDesc,
				FontSize = 10.5,
				Margin = new Thickness(0, 1, 0, 0),
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			descTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			titleStack.Children.Add(descTxt);
		}
		titlePanel.Children.Add(titleStack);

		string deltaTxt = mod.PreviousScore > 0
			? $" ({(mod.DeltaPercent >= 0 ? "+" : "")}{mod.DeltaPercent:F1}%)"
			: "";
		var score = new TextBlock
		{
			Text = $"{mod.Score:N0} pts{deltaTxt}",
			FontSize = 13,
			FontWeight = FontWeights.Bold,
			HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center
		};
		score.SetResourceReference(TextBlock.ForegroundProperty, "ColorPrimaryBrush");

		Grid.SetColumn(titlePanel, 0);
		Grid.SetColumn(score, 1);
		headerGrid.Children.Add(titlePanel);
		headerGrid.Children.Add(score);
		root.Children.Add(headerGrid);

		// Unified visual score bar
		var barBar = new ProgressBar
		{
			Height = 5,
			Minimum = 0,
			Maximum = 2000,
			Value = Math.Clamp(mod.Score, 80, 2000),
			BorderThickness = new Thickness(0),
			Margin = new Thickness(0, 0, 0, 10)
		};
		barBar.SetResourceReference(Control.BackgroundProperty, "SurfaceTrackBrush");
		barBar.SetResourceReference(Control.ForegroundProperty, "ColorPrimaryBrush");
		root.Children.Add(barBar);

		foreach (var kv in mod.Metrics)
		{
			if (!BenchmarkSuite.MetricCatalog.TryGetValue(kv.Key, out var info))
			{
				continue;
			}
			var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			var lbl = new TextBlock { Text = info.Label, FontSize = 11.2, Margin = new Thickness(0, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
			lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			var val = new TextBlock
			{
				Text = $"{kv.Value.ToString($"F{info.Decimals}")} {info.Unit}",
				FontSize = 11.2,
				FontWeight = FontWeights.SemiBold,
				HorizontalAlignment = System.Windows.HorizontalAlignment.Right
			};
			val.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
			Grid.SetColumn(lbl, 0);
			Grid.SetColumn(val, 1);
			row.Children.Add(lbl);
			row.Children.Add(val);
			root.Children.Add(row);
		}

		card.Child = root;
		return card;
	}

	// =========================================================================
	// CURATED TWEAKS & FILTER CHIPS
	// =========================================================================
	private static string GetLocalizedCategoryLabel(string cat)
	{
		return cat switch
		{
			"ALL" => L("Views.ChipAll", "All Curated"),
			"CPU & Power" => L("Views.ChipCpuPower", "CPU & Power"),
			"GPU & Input" => L("Views.ChipGpuInput", "GPU & Input"),
			"Network" => L("Views.ChipNetwork", "Network"),
			"Privacy & AI" => L("Views.ChipPrivacyAi", "Privacy & AI"),
			"Gaming" => L("Views.ChipGaming", "Gaming"),
			"Privacy" => L("Views.ChipPrivacy", "Privacy"),
			"System" => L("Views.ChipSystem", "System"),
			"Power" => L("Views.ChipPower", "Power"),
			_ => cat
		};
	}

	private void BuildCategoryChips()
	{
		if (TweaksCategoryChipsPanel == null) return;
		TweaksCategoryChipsPanel.Children.Clear();

		foreach (string cat in ChipCategories)
		{
			string label = GetLocalizedCategoryLabel(cat);
			var chipBtn = new System.Windows.Controls.Button
			{
				Content = label,
				Tag = cat,
				Margin = new Thickness(0, 0, 6, 4),
				Padding = new Thickness(12, 5, 12, 5),
				FontSize = 11.5,
				FontWeight = FontWeights.SemiBold,
				Style = (Style)FindResource("ModernRoundedBtn")
			};
			ApplyChipHighlight(chipBtn, string.Equals(cat, _selectedTweakChip, StringComparison.OrdinalIgnoreCase));
			chipBtn.Click += (_, _) =>
			{
				_selectedTweakChip = cat;
				foreach (var child in TweaksCategoryChipsPanel.Children.OfType<System.Windows.Controls.Button>())
				{
					ApplyChipHighlight(child, string.Equals(child.Tag as string, _selectedTweakChip, StringComparison.OrdinalIgnoreCase));
				}
				RenderTweaksList();
			};
			TweaksCategoryChipsPanel.Children.Add(chipBtn);
		}
	}

	private static void ApplyChipHighlight(System.Windows.Controls.Button chip, bool active)
	{
		if (active)
		{
			chip.SetResourceReference(Control.BackgroundProperty, "ColorPrimarySoft");
			chip.SetResourceReference(Control.BorderBrushProperty, "ColorPrimaryBrush");
			chip.SetResourceReference(Control.ForegroundProperty, "ColorPrimaryBrush");
		}
		else
		{
			chip.SetResourceReference(Control.BackgroundProperty, "CardBackground");
			chip.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
			chip.SetResourceReference(Control.ForegroundProperty, "TextSecondary");
		}
	}

	private void TweaksActiveOnly_Click(object sender, RoutedEventArgs e)
	{
		RenderTweaksList();
	}

	private bool IsGpuVendorTweakRelevant(string id)
	{
		if (id.StartsWith("gd_nv_", StringComparison.OrdinalIgnoreCase))
		{
			return _hasNvidiaGpu || (!_hasNvidiaGpu && !_hasAmdGpu);
		}
		if (id.StartsWith("gd_amd_", StringComparison.OrdinalIgnoreCase))
		{
			return _hasAmdGpu;
		}
		return true;
	}

	private void RenderTweaksList()
	{
		if (_tweakEngine == null || TweaksListPanel == null) return;

		bool activeOnly = TweaksActiveOnlyCheck?.IsChecked == true;

		TweaksListPanel.Children.Clear();

		var filtered = TweakCatalogData.All
			.Where(t => CuratedLookup.ContainsKey(t.Id))
			.Where(t => IsGpuVendorTweakRelevant(t.Id))
			.Select(t => (Def: t, Meta: CuratedLookup[t.Id]))
			.Where(x => _selectedTweakChip == "ALL" || string.Equals(x.Meta.Category, _selectedTweakChip, StringComparison.OrdinalIgnoreCase))
			.Where(x => !activeOnly || (x.Def.Kind == TweakKind.Switch && _tweakEngine.GetTweakState(x.Def.Id)))
			.OrderBy(x => x.Meta.Order)
			.ToList();

		if (filtered.Count == 0)
		{
			var emptyTxt = new TextBlock
			{
				Text = activeOnly ? L("Views.NoActiveTweaks", "No curated switches are currently active.") : L("Views.NoSearchTweaks", "No tweaks match your search."),
				FontSize = 12.5,
				Margin = new Thickness(6, 18, 6, 6)
			};
			emptyTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			TweaksListPanel.Children.Add(emptyTxt);
			return;
		}

		foreach (var group in filtered.GroupBy(x => x.Meta.Category))
		{
			var headerRow = new StackPanel
			{
				Orientation = System.Windows.Controls.Orientation.Horizontal,
				Margin = new Thickness(0, 10, 0, 6)
			};
			headerRow.Children.Add(BuildVectorIcon(GetCategoryIconData(group.Key), 15, "ColorPrimaryBrush", new Thickness(0, 0, 8, 0)));
			var headerTxt = new TextBlock
			{
				Text = GetLocalizedCategoryLabel(group.Key).ToUpperInvariant(),
				FontSize = 11,
				FontWeight = FontWeights.Bold,
				VerticalAlignment = VerticalAlignment.Center
			};
			headerTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			headerRow.Children.Add(headerTxt);
			TweaksListPanel.Children.Add(headerRow);

			var tileGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
			foreach (var item in group)
			{
				tileGrid.Children.Add(BuildTweakTileCard(item.Def, item.Meta.Category));
			}
			foreach (var engineCard in BuildNativeEngineTweakCards(group.Key, activeOnly))
			{
				tileGrid.Children.Add(engineCard);
			}
			TweaksListPanel.Children.Add(tileGrid);
		}
	}

	// =========================================================================
	// SHARED MINIMALIST UI HELPERS
	// =========================================================================
	internal Border CreateThemedCard(Thickness? padding = null, Thickness? margin = null, double cornerRadius = 10)
	{
		var card = new Border
		{
			CornerRadius = new CornerRadius(cornerRadius),
			BorderThickness = new Thickness(1),
			Padding = padding ?? new Thickness(14, 11, 14, 11),
			Margin = margin ?? new Thickness(0)
		};
		card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
		card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
		return card;
	}

	internal TextBlock CreateThemedText(
		string text,
		double fontSize,
		string resourceKey,
		FontWeight? weight = null,
		TextTrimming trimming = TextTrimming.None)
	{
		var tb = new TextBlock
		{
			Text = text,
			FontSize = fontSize,
			FontWeight = weight ?? FontWeights.Normal,
			TextTrimming = trimming
		};
		tb.SetResourceReference(TextBlock.ForegroundProperty, resourceKey);
		return tb;
	}

	internal void StylePillToggleButton(System.Windows.Controls.Button btn, bool active)
	{
		if (active)
		{
			btn.SetResourceReference(Control.BackgroundProperty, "ColorPrimaryBrush");
			btn.Foreground = System.Windows.Media.Brushes.White;
			btn.SetResourceReference(Control.BorderBrushProperty, "ColorPrimaryBrush");
		}
		else
		{
			btn.SetResourceReference(Control.BackgroundProperty, "SubtleCardBackground");
			btn.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
			btn.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
		}
	}

	private IEnumerable<Border> BuildNativeEngineTweakCards(string category, bool activeOnly)
	{
		var items = new (string Id, string Category, string Title, string Desc, System.Windows.Controls.CheckBox? Check)[]
		{
			("nat_services", "CPU & Power", "Pause Extra Background Services", "Frees resources during Boost", OptServicesCheck),
			("nat_islc_ram", "CPU & Power", "Auto-Clean Cached RAM", "Prevents stutters when RAM fills up", OptIslcStandbyCheck),
			("nat_islc_timer", "CPU & Power", "0.5 ms Precision Game Timer", "Keeps frame times smooth and steady", OptIslcTimerCheck),
			("nat_lasso", "CPU & Power", "Smart Background CPU Control", "Keeps background apps off game cores", OptLassoProBalanceCheck),
			("nat_gamemode", "GPU & Input", "Windows Game Mode", "Focuses PC power on your active game", GameModeCheck),
			("nat_usb", "GPU & Input", "Never Sleep USB Devices", "Prevents mouse or controller wake lag", OptUsbCheck)
		};

		foreach (var item in items)
		{
			if (!string.Equals(item.Category, category, StringComparison.OrdinalIgnoreCase) || item.Check == null)
				continue;
			bool state = item.Check.IsChecked == true;
			if (activeOnly && !state)
				continue;
			string locTitle = L($"TweaksCatalog.{item.Id}_Title", item.Title);
			string locDesc = L($"TweaksCatalog.{item.Id}_Desc", item.Desc);

			bool isImportant = ImportantTweakIds.Contains(item.Id);
			var card = CreateThemedCard(new Thickness(14, 11, 14, 11), new Thickness(4));
			if (isImportant)
			{
				card.BorderThickness = new Thickness(1.2);
				card.SetResourceReference(Border.BorderBrushProperty, "ColorPrimaryBrush");
			}

			var root = new Grid();
			root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			var titleTb = CreateThemedText(locTitle, 12.5, "TextPrimary", FontWeights.SemiBold, TextTrimming.CharacterEllipsis);
			titleTb.VerticalAlignment = VerticalAlignment.Center;
			titleTb.Margin = new Thickness(0, 0, 10, 3);
			Grid.SetRow(titleTb, 0);
			Grid.SetColumn(titleTb, 0);
			root.Children.Add(titleTb);

			var descTb = CreateThemedText(locDesc, 11, "TextSecondary", trimming: TextTrimming.CharacterEllipsis);
			descTb.Margin = new Thickness(0, 0, 10, 0);
			Grid.SetRow(descTb, 1);
			Grid.SetColumn(descTb, 0);
			root.Children.Add(descTb);

			var actionBtn = new System.Windows.Controls.Button
			{
				Content = state ? "ON" : "OFF",
				MinWidth = 58,
				Padding = new Thickness(10, 5, 10, 5),
				FontSize = 11,
				FontWeight = FontWeights.Bold,
				VerticalAlignment = VerticalAlignment.Center,
				Style = (Style)FindResource("ModernRoundedBtn")
			};
			StylePillToggleButton(actionBtn, state);

			var targetCheck = item.Check;
			actionBtn.Click += (_, _) =>
			{
				targetCheck.IsChecked = !(targetCheck.IsChecked == true);
				PerformanceCheckBox_Click(targetCheck, new RoutedEventArgs());
				RenderTweaksList();
			};
			Grid.SetRow(actionBtn, 0);
			Grid.SetRowSpan(actionBtn, 2);
			Grid.SetColumn(actionBtn, 1);
			root.Children.Add(actionBtn);

			card.Child = root;
			yield return card;
		}
	}

	private static readonly Dictionary<string, string> ShortTweakDescriptions = new(StringComparer.OrdinalIgnoreCase)
	{
		["cm_unpark"] = "Keeps all CPU cores active for steady frame pacing.",
		["ss_pow"] = "Switches Windows to a low-latency power profile.",
		["cm_prio"] = "Gives the active foreground app higher CPU priority.",
		["cm_mmcss"] = "Optimizes MMCSS scheduler priority for games.",
		["nra_mem_profile"] = "Tunes service host memory splitting for your RAM size.",
		["ss_3"] = "Stops background Windows maintenance & telemetry tasks.",
		["sc_fth"] = "Prevents slower compatibility heap after app crashes.",
		["ss_tim"] = "Measures and refines Windows timer resolution.",
		["gd_hws"] = "Enables Hardware-Accelerated GPU Scheduling.",
		["gd_fso"] = "Disables fullscreen optimizations for lower latency.",
		["gd_mpo"] = "Disables Multi-Plane Overlay to reduce stutter.",
		["p_dvr"] = "Turns off background Game DVR & Xbox overlay.",
		["gd_dwm"] = "Reduces Desktop Window Manager frame buffering.",
		["ws_mouse"] = "Disables pointer acceleration for 1:1 mouse aim.",
		["di_iq"] = "Optimizes GPU & controller interrupt handling.",
		["di_xhci"] = "Reduces USB controller polling & power-saving delay.",
		["ux_sticky"] = "Disables Sticky Keys and Shift-key popups.",
		["gd_nv_tel"] = "Disables NVIDIA background telemetry services.",
		["gd_nv_hdcp"] = "Disables NVIDIA HDCP handshake overhead.",
		["gd_amd_tel"] = "Disables AMD telemetry & crash-reporting tasks.",
		["gd_amd_crash"] = "Stops AMD background crash reporter service.",
		["no_thr"] = "Removes Windows multimedia network throttling cap.",
		["no_nag"] = "Sends small TCP packets immediately (TCPNoDelay).",
		["p_dodl"] = "Blocks peer-to-peer Windows Update bandwidth sharing.",
		["no_ter"] = "Disables unused Teredo IPv6 tunneling overhead.",
		["cm_dns"] = "Flushes the local Windows DNS resolver cache.",
		["p_tel"] = "Sets Windows telemetry to the lowest allowed level.",
		["is_1"] = "Stops the DiagTrack background telemetry service.",
		["p_adid"] = "Disables the Windows Advertising ID across apps.",
		["p_act"] = "Stops Windows Activity History tracking and timeline upload.",
		["p_loc"] = "Disables Windows and app location tracking.",
		["p_feedback"] = "Stops Windows feedback surveys and popups.",
		["p_cop"] = "Turns off Windows Copilot AI background integration.",
		["p_recall"] = "Disables Windows Recall AI screen snapshots.",
		["p_clicktodo"] = "Disables Click To Do AI screen scanning.",
		["p_wid"] = "Turns off taskbar widgets and news feeds.",
		["p_bg"] = "Stops Store apps from running silently in background.",
		["p_bingweb"] = "Keeps Windows Search local without Bing web queries.",
		["p_paintai"] = "Disables AI Cocreator and Generative Fill in Paint.",
		["p_notepadai"] = "Disables AI text rewriting features in Notepad.",
		["p_edgeai"] = "Disables Edge inline Compose AI features.",
		["ws_vis"] = "Trims heavy window animations for snappier UI.",
		["ws_clas"] = "Restores the classic Windows right-click menu."
	};

	private static string GetConciseTweakDescription(TweakDefinition def)
	{
		if (ShortTweakDescriptions.TryGetValue(def.Id, out string? concise))
		{
			return concise;
		}
		string raw = (def.Description ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
		int dot = raw.IndexOf('.');
		if (dot > 12 && dot < 72)
		{
			return raw[..(dot + 1)];
		}
		return raw.Length <= 68 ? raw : raw[..65].TrimEnd() + "...";
	}

	private Border BuildTweakTileCard(TweakDefinition def, string category)
	{
		bool isImportant = ImportantTweakIds.Contains(def.Id);
		var card = new Border
		{
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(isImportant ? 1.2 : 1),
			Padding = new Thickness(14, 11, 14, 11),
			Margin = new Thickness(4)
		};
		card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
		card.SetResourceReference(Border.BorderBrushProperty, isImportant ? "ColorPrimaryBrush" : "BorderBrush");

		var root = new Grid();
		root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

		string locTitle = L($"TweaksCatalog.{def.Id}_Title", def.Title);
		var title = new TextBlock
		{
			Text = locTitle,
			FontSize = 12.5,
			FontWeight = FontWeights.SemiBold,
			TextTrimming = TextTrimming.CharacterEllipsis,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(0, 0, 10, 3)
		};
		title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
		Grid.SetRow(title, 0);
		Grid.SetColumn(title, 0);
		root.Children.Add(title);

		bool isSwitch = def.Kind == TweakKind.Switch;
		bool currentState = isSwitch && (_tweakEngine?.GetTweakState(def.Id) ?? false);

		var actionBtn = new System.Windows.Controls.Button
		{
			Content = isSwitch ? (currentState ? "ON" : "OFF") : L("Views.BtnApply", "Apply"),
			MinWidth = 58,
			Padding = new Thickness(10, 5, 10, 5),
			FontSize = 11,
			FontWeight = FontWeights.Bold,
			VerticalAlignment = VerticalAlignment.Center,
			Style = (Style)FindResource("ModernRoundedBtn")
		};

		if (isSwitch && currentState)
		{
			actionBtn.SetResourceReference(Control.BackgroundProperty, "ColorPrimaryBrush");
			actionBtn.Foreground = System.Windows.Media.Brushes.White;
			actionBtn.SetResourceReference(Control.BorderBrushProperty, "ColorPrimaryBrush");
		}
		else
		{
			actionBtn.SetResourceReference(Control.BackgroundProperty, "SubtleCardBackground");
			actionBtn.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
			actionBtn.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
		}

		actionBtn.Click += async (_, _) =>
		{
			if (_tweakEngine == null) return;
			actionBtn.IsEnabled = false;
			try
			{
				TweakExecutionResult res = isSwitch
					? await Task.Run(() => _tweakEngine.SetSwitchTweak(def.Id, !currentState))
					: await Task.Run(() => _tweakEngine.RunAction(def.Id));

				ShowInAppToast(FormatSimpleActionToast(res), locTitle, res.Success ? "info" : "warning");
				RefreshTweakHubStatus();
				RenderTweaksList();
			}
			finally
			{
				actionBtn.IsEnabled = true;
			}
		};

		Grid.SetRow(actionBtn, 0);
		Grid.SetRowSpan(actionBtn, 2);
		Grid.SetColumn(actionBtn, 1);
		root.Children.Add(actionBtn);

		string conciseDesc = L($"TweaksCatalog.{def.Id}_Desc", GetConciseTweakDescription(def));
		if (!string.IsNullOrWhiteSpace(conciseDesc))
		{
			var desc = new TextBlock
			{
				Text = conciseDesc,
				FontSize = 11,
				TextTrimming = TextTrimming.CharacterEllipsis,
				Margin = new Thickness(0, 0, 10, 0)
			};
			desc.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			Grid.SetRow(desc, 1);
			Grid.SetColumn(desc, 0);
			root.Children.Add(desc);
		}

		card.Child = root;
		return card;
	}

	private async void TweaksRollbackBtn_Click(object sender, RoutedEventArgs e)
	{
		if (_tweakBackup == null || _tweakServices == null) return;
		TweaksRollbackBtn.IsEnabled = false;
		try
		{
			int reverted = await Task.Run(() => _tweakBackup.RevertAllRecordedChanges(_tweakServices));
			ShowInAppToast($"Reverted {reverted} recorded registry/service changes.", "Undo Complete", "info");
			RefreshTweakHubStatus();
			RenderTweaksList();
		}
		finally
		{
			TweaksRollbackBtn.IsEnabled = true;
		}
	}

	// =========================================================================
	// SMART AUTO-DETECTING REPAIR & SYSTEM RECOVERY
	// =========================================================================
	private async void RescanRepairBtn_Click(object sender, RoutedEventArgs e)
	{
		if (RescanRepairBtn != null) RescanRepairBtn.IsEnabled = false;
		try
		{
			await RefreshSmartRepairViewAsync();
			ShowInAppToast("System hardware, network & service health rescanned.", "Repair Scan", "info");
		}
		finally
		{
			if (RescanRepairBtn != null) RescanRepairBtn.IsEnabled = true;
		}
	}

	private async Task RefreshSmartRepairViewAsync()
	{
		if (RepairActionsPanel == null) return;
		SystemRepairProfile profile = await Task.Run(ScanSystemRepairProfile);
		await Dispatcher.InvokeAsync(() => RenderSmartRepairView(profile));
	}

	private static SystemRepairProfile ScanSystemRepairProfile()
	{
		bool hasBt = false, hasCam = false, hasScan = false, hasWifi = false, hasEth = false, hasVirtNic = false, hasPrint = false, hasTouch = false, hasMic = false, hasAudio = false;
		var problemClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var brokenSvcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var modifiedPolicies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		// 1. Network interfaces & IPv6 usage check
		bool hasActiveGlobalIpv6 = false;
		try
		{
			foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
			{
				if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
				string desc = (nic.Description + " " + nic.Name).ToUpperInvariant();
				if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || desc.Contains("WI-FI") || desc.Contains("WIRELESS") || desc.Contains("802.11"))
					hasWifi = true;
				else if (desc.Contains("VIRTUAL") || desc.Contains("VMWARE") || desc.Contains("HYPER-V") || desc.Contains("TAP-") || desc.Contains("VPN") || desc.Contains("WG"))
					hasVirtNic = true;
				else if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
					hasEth = true;

				if (nic.OperationalStatus == OperationalStatus.Up && nic.Supports(NetworkInterfaceComponent.IPv6))
				{
					var props = nic.GetIPProperties();
					if (props.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal))
					{
						hasActiveGlobalIpv6 = true;
					}
				}
			}
		}
		catch { }

		// Check if IPv6 was disabled/modified in Registry
		bool ipv6DisabledInReg = false;
		try
		{
			using var tcp6 = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters");
			if (tcp6?.GetValue("DisabledComponents") is int dc && dc != 0)
			{
				ipv6DisabledInReg = true;
				modifiedPolicies.Add("fix_sys_7");
			}
		}
		catch { }

		// 2. PnP hardware presence & error code scan (disposing every ManagementObject cleanly)
		try
		{
			using var searcher = new ManagementObjectSearcher("SELECT Name, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity");
			using var collection = searcher.Get();
			foreach (ManagementBaseObject rawDev in collection)
			{
				using (rawDev)
				{
					string pnpClass = rawDev["PNPClass"]?.ToString() ?? string.Empty;
					string name = rawDev["Name"]?.ToString() ?? string.Empty;
					uint err = rawDev["ConfigManagerErrorCode"] != null ? Convert.ToUInt32(rawDev["ConfigManagerErrorCode"]) : 0u;

					if (pnpClass.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase)) hasBt = true;
					else if (pnpClass.Equals("Camera", StringComparison.OrdinalIgnoreCase) || name.Contains("Webcam", StringComparison.OrdinalIgnoreCase)) hasCam = true;
					else if (pnpClass.Equals("Image", StringComparison.OrdinalIgnoreCase)) hasScan = true;
					else if (pnpClass.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase) || pnpClass.Equals("Media", StringComparison.OrdinalIgnoreCase))
					{
						if (name.Contains("Mic", StringComparison.OrdinalIgnoreCase) || name.Contains("Mikrofon", StringComparison.OrdinalIgnoreCase)) hasMic = true;
						else hasAudio = true;
					}
					else if (pnpClass.Equals("Printer", StringComparison.OrdinalIgnoreCase) || pnpClass.Equals("PrintQueue", StringComparison.OrdinalIgnoreCase))
					{
						if (!name.Contains("PDF", StringComparison.OrdinalIgnoreCase) && !name.Contains("XPS", StringComparison.OrdinalIgnoreCase) && !name.Contains("OneNote", StringComparison.OrdinalIgnoreCase) && !name.Contains("Fax", StringComparison.OrdinalIgnoreCase))
							hasPrint = true;
					}
					else if (name.Contains("Touch screen", StringComparison.OrdinalIgnoreCase) || name.Contains("Touchscreen", StringComparison.OrdinalIgnoreCase) || name.Contains("Pen", StringComparison.OrdinalIgnoreCase))
					{
						hasTouch = true;
					}

					if (err != 0 && !string.IsNullOrWhiteSpace(pnpClass))
					{
						problemClasses.Add(pnpClass);
					}
				}
			}
		}
		catch { }

		// 3. Check service groups for disabled core services (disposing all ServiceController handles)
		ServiceController[]? rawServices = null;
		try
		{
			rawServices = ServiceController.GetServices();
			var allSvcs = rawServices.ToDictionary(s => s.ServiceName, StringComparer.OrdinalIgnoreCase);
			foreach (var kv in TweakCatalogData.FixServiceGroups)
			{
				foreach (string svcName in kv.Value)
				{
					if (allSvcs.TryGetValue(svcName, out var sc))
					{
						try
						{
							if (sc.StartType == ServiceStartMode.Disabled)
							{
								brokenSvcs.Add(kv.Key);
							}
						}
						catch { }
					}
				}
			}
		}
		catch { }
		finally
		{
			if (rawServices != null)
			{
				foreach (var sc in rawServices)
				{
					try { sc.Dispose(); } catch { }
				}
			}
		}

		// 4. Check modified system policies so we only show relevant policy repairs
		try
		{
			using (var bgKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications"))
				if (Convert.ToInt32(bgKey?.GetValue("GlobalUserDisabled") ?? 0) == 1) modifiedPolicies.Add("fix_sys_3");
			using (var locKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors"))
				if (Convert.ToInt32(locKey?.GetValue("DisableLocation") ?? 0) == 1) modifiedPolicies.Add("fix_sys_5");
			using (var drvKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DriverSearching"))
				if (Convert.ToInt32(drvKey?.GetValue("DontSearchWindowsUpdate") ?? 0) == 1) modifiedPolicies.Add("fix_sys_6");
			using (var dwmKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
				if (Convert.ToInt32(dwmKey?.GetValue("EnableTransparency") ?? 1) == 0) modifiedPolicies.Add("fix_sys_10");
			using (var vbsKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard"))
				if (vbsKey?.GetValue("EnableVirtualizationBasedSecurity") is int v && v == 0) modifiedPolicies.Add("fix_sys_12");
			if (!File.Exists(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "hiberfil.sys")))
				modifiedPolicies.Add("fix_sys_13");
		}
		catch { }

		var resultProfile = new SystemRepairProfile
		{
			HasBluetooth = hasBt,
			HasCamera = hasCam,
			HasScanner = hasScan,
			HasWifi = hasWifi,
			HasEthernet = hasEth,
			HasVirtualNic = hasVirtNic,
			HasPrinter = hasPrint,
			HasTouchDigitizer = hasTouch,
			HasMicrophone = hasMic,
			HasAudioOutput = hasAudio,
			UsesOrModifiedIpv6 = ipv6DisabledInReg || hasActiveGlobalIpv6
		};
		foreach (string cls in problemClasses) resultProfile.DisabledOrProblemDeviceClasses.Add(cls);
		foreach (string svc in brokenSvcs) resultProfile.BrokenServices.Add(svc);
		foreach (string pol in modifiedPolicies) resultProfile.ModifiedSystemPolicies.Add(pol);
		return resultProfile;
	}

	private static bool IsRepairItemRelevantForMachine(TweakDefinition def, SystemRepairProfile p)
	{
		return def.Id.ToLowerInvariant() switch
		{
			"fix_dev_net" => p.HasWifi || p.HasEthernet,
			"fix_dev_audio" => p.HasAudioOutput,
			"fix_dev_mic" => p.HasMicrophone,
			"fix_dev_bt" => p.HasBluetooth && p.DisabledOrProblemDeviceClasses.Contains("Bluetooth"),
			"fix_dev_cam" => p.HasCamera && p.DisabledOrProblemDeviceClasses.Contains("Camera"),
			"fix_dev_display" => p.DisabledOrProblemDeviceClasses.Contains("Display"),
			"fix_dev_virt" => p.HasVirtualNic && p.DisabledOrProblemDeviceClasses.Contains("Net"),
			"fix_dev_disk" => p.DisabledOrProblemDeviceClasses.Contains("DiskDrive"),

			"fix_svc_2" => p.HasAudioOutput,
			"fix_svc_3" => p.HasMicrophone,
			"fix_svc_4" => p.HasCamera && p.BrokenServices.Contains("fix_svc_4"),
			"fix_svc_5" => p.HasBluetooth && p.BrokenServices.Contains("fix_svc_5"),
			"fix_svc_6" => p.HasWifi,
			"fix_svc_7" => p.HasEthernet,
			"fix_svc_8" or "fix_svc_9" or "fix_svc_22" => p.BrokenServices.Contains(def.Id),

			"fix_sys_7" => p.UsesOrModifiedIpv6 && p.ModifiedSystemPolicies.Contains("fix_sys_7"),
			"fix_sys_3" or "fix_sys_5" or "fix_sys_6" or "fix_sys_10" or "fix_sys_12" or "fix_sys_13" => p.ModifiedSystemPolicies.Contains(def.Id),

			_ => false
		};
	}

	private void RenderSmartRepairView(SystemRepairProfile profile)
	{
		if (RepairActionsPanel == null) return;
		RepairActionsPanel.Children.Clear();

		var allRepairs = TweakCatalogData.All
			.Where(t => t.Id.StartsWith("fix_", StringComparison.OrdinalIgnoreCase))
			.ToList();

		var relevant = allRepairs
			.Where(t => IsRepairItemRelevantForMachine(t, profile))
			.OrderByDescending(t => profile.BrokenServices.Contains(t.Id) || profile.ModifiedSystemPolicies.Contains(t.Id))
			.ToList();

		if (RepairSubtitleText != null)
		{
			RepairSubtitleText.Text = L("Views.RepairMatched", "Matched to your hardware.");
		}

		var tileGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
		foreach (var def in relevant)
		{
			bool needsAttention = profile.BrokenServices.Contains(def.Id) || profile.ModifiedSystemPolicies.Contains(def.Id);

			var card = new Border
			{
				CornerRadius = new CornerRadius(10),
				BorderThickness = new Thickness(1),
				Padding = new Thickness(12, 10, 12, 10),
				Margin = new Thickness(4)
			};
			card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
			if (needsAttention)
				card.BorderBrush = CreateFrozenBrush(243, 156, 18);
			else
				card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

			var grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

			var icon = BuildVectorIcon(
				"M 8,1.8 L 13.2,4 V 7.8 C 13.2,11 11,13.4 8,14.5 C 5,13.4 2.8,11 2.8,7.8 V 4 Z M 5.8,8 L 7.4,9.6 L 10.4,6.4",
				15,
				"ColorPrimaryBrush",
				new Thickness(0, 0, 10, 0));

			var info = new StackPanel { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
			string locRepairTitle = L($"TweaksCatalog.{def.Id}_Title", def.Title);
			string locRepairDesc = L($"TweaksCatalog.{def.Id}_Desc", string.IsNullOrWhiteSpace(def.Description) ? def.Group : def.Description);
			var title = new TextBlock { Text = locRepairTitle, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
			title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

			string statusPrefix = needsAttention ? L("Views.RepairModifiedPrefix", "Modified / Disabled - ") : "";
			var sub = new TextBlock
			{
				Text = statusPrefix + locRepairDesc,
				FontSize = 10.5,
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			if (needsAttention)
				sub.Foreground = CreateFrozenBrush(243, 156, 18);
			else
				sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

			info.Children.Add(title);
			info.Children.Add(sub);

			var runBtn = new System.Windows.Controls.Button
			{
				Content = L("Views.BtnRestore", "Restore"),
				MinWidth = 70,
				Padding = new Thickness(10, 5, 10, 5),
				FontSize = 11,
				FontWeight = FontWeights.Bold,
				VerticalAlignment = VerticalAlignment.Center,
				Tag = def.Id,
				Style = (Style)FindResource("ModernRoundedBtn")
			};
			runBtn.Click += QuickAction_Click;

			Grid.SetColumn(icon, 0);
			Grid.SetColumn(info, 1);
			Grid.SetColumn(runBtn, 2);
			grid.Children.Add(icon);
			grid.Children.Add(info);
			grid.Children.Add(runBtn);
			card.Child = grid;
			tileGrid.Children.Add(card);
		}
		RepairActionsPanel.Children.Add(tileGrid);
	}

	private static Canvas BuildVectorIcon(string pathData, double size, string strokeResourceKey, Thickness margin)
	{
		var canvas = new Canvas
		{
			Width = size,
			Height = size,
			Margin = margin,
			VerticalAlignment = VerticalAlignment.Center
		};
		var path = new System.Windows.Shapes.Path
		{
			Data = Geometry.Parse(pathData),
			StrokeThickness = 1.45,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			StrokeLineJoin = PenLineJoin.Round
		};
		path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, strokeResourceKey);
		canvas.Children.Add(path);
		return canvas;
	}

	private static string GetBenchmarkIconData(string moduleId) => moduleId.ToLowerInvariant() switch
	{
		"cpu" => "M 4.5,4.5 H 11.5 V 11.5 H 4.5 Z M 6.5,6.5 H 9.5 V 9.5 H 6.5 Z M 6,2 V 4.5 M 10,2 V 4.5 M 6,11.5 V 14 M 10,11.5 V 14 M 2,6 H 4.5 M 2,10 H 4.5 M 11.5,6 H 14 M 11.5,10 H 14",
		"gpu" => "M 2,4.5 H 14 V 11.5 H 2 Z M 5.5,8 A 2,2 0 1 1 5.499,8 Z M 10.5,6.5 H 12.5 M 10.5,9.5 H 12.5",
		"memory" => "M 2,5 H 14 V 10.5 H 2 Z M 4.5,7 V 8.5 M 7,7 V 8.5 M 9.5,7 V 8.5 M 11.5,7 V 8.5 M 4,10.5 V 12.5 M 8,10.5 V 12.5 M 12,10.5 V 12.5",
		"storage" => "M 3,2.5 H 13 V 13.5 H 3 Z M 3,10 H 13 M 10.2,11.7 H 11.2",
		_ => "M 2,12 L 5,7 L 8.5,10 L 14,3.5"
	};

	private static string GetCategoryIconData(string category) => category switch
	{
		"CPU & Power" => "M 9.5,1.5 L 3.5,9.5 H 8 L 6.5,14.5 L 12.5,6.5 H 8 Z",
		"GPU & Input" => "M 2,4.5 H 14 V 11.5 H 2 Z M 5.5,8 A 2,2 0 1 1 5.499,8 Z M 10.5,6.5 H 12.5 M 10.5,9.5 H 12.5",
		"Network" => "M 8,2 A 6,6 0 1 1 7.999,2 Z M 2.5,8 H 13.5 M 8,2 C 10.2,4.5 10.2,11.5 8,14 M 8,2 C 5.8,4.5 5.8,11.5 8,14",
		_ => "M 8,1.8 L 13.2,4 V 7.8 C 13.2,11 11,13.4 8,14.5 C 5,13.4 2.8,11 2.8,7.8 V 4 Z M 5.8,8 L 7.4,9.6 L 10.4,6.4"
	};

	// =========================================================================
	// UPDATES & DRIVERS SCANNER + IN-APP DOWNLOADER
	// =========================================================================
	private sealed record SystemDriverItem(string DeviceName, string DriverClass, string Provider, string Version, string DateText);

	private static string DriverDownloadFolder => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
		"Downloads",
		"ParrotBoost_Drivers");

	private async void ScanUpdatesBtn_Click(object sender, RoutedEventArgs e)
	{
		await RunUpdatesAndDriversScanAsync();
	}

	private void OpenDriverFolderBtn_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			Directory.CreateDirectory(DriverDownloadFolder);
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DriverDownloadFolder) { UseShellExecute = true });
		}
		catch
		{
		}
	}

	private async Task RunUpdatesAndDriversScanAsync()
	{
		if (UpdatesListPanel == null) return;
		if (ScanUpdatesBtn != null) ScanUpdatesBtn.IsEnabled = false;
		if (UpdatesProgressBar != null)
		{
			UpdatesProgressBar.Visibility = Visibility.Visible;
			UpdatesProgressBar.IsIndeterminate = true;
		}
		if (UpdatesStatusText != null)
		{
			UpdatesStatusText.Text = "Scanning ParrotBoost updates, GPU drivers, and core system devices...";
		}

		try
		{
			var gpuSvc = new GpuDriverUpdateService();

			var appTask = ApplicationUpdateService.CheckForUpdatesAsync();
			var gpuTask = gpuSvc.CheckForUpdatesAsync();
			var sysTask = Task.Run(ScanCoreSystemDrivers);

			await Task.WhenAll(appTask, gpuTask, sysTask);

			var appInfo = await appTask;
			var gpuDrivers = await gpuTask;
			var sysDrivers = await sysTask;

			RenderUpdatesView(appInfo, gpuDrivers, sysDrivers);

			int gpuUpdates = gpuDrivers.Count(d => d.UpdateAvailable);
			if (UpdatesStatusText != null)
			{
				UpdatesStatusText.Text = gpuUpdates > 0
					? string.Format(L("Views.UpdFoundGpu", "Found {0} GPU driver update(s)."), gpuUpdates)
					: string.Format(L("Views.UpdAllGood", "All {0} checked drivers are up to date."), gpuDrivers.Count + sysDrivers.Count);
			}
			if (OpenDriverFolderBtn != null && Directory.Exists(DriverDownloadFolder))
			{
				OpenDriverFolderBtn.Visibility = Visibility.Visible;
			}
		}
		catch (Exception ex)
		{
			if (UpdatesStatusText != null)
			{
				UpdatesStatusText.Text = "Scan error: " + ex.Message;
			}
		}
		finally
		{
			if (UpdatesProgressBar != null)
			{
				UpdatesProgressBar.IsIndeterminate = false;
				UpdatesProgressBar.Visibility = Visibility.Collapsed;
			}
			if (ScanUpdatesBtn != null) ScanUpdatesBtn.IsEnabled = true;
		}
	}

	private static List<SystemDriverItem> ScanCoreSystemDrivers()
	{
		var items = new List<SystemDriverItem>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			using var searcher = new ManagementObjectSearcher(
				"SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate FROM Win32_PnPSignedDriver");
			using var results = searcher.Get();
			foreach (ManagementBaseObject raw in results)
			{
				using (raw)
				{
					string cls = raw["DeviceClass"]?.ToString()?.Trim() ?? string.Empty;
					if (!cls.Equals("NET", StringComparison.OrdinalIgnoreCase) &&
						!cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) &&
						!cls.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) &&
						!cls.Equals("USB", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					string name = raw["DeviceName"]?.ToString()?.Trim() ?? string.Empty;
					string ver = raw["DriverVersion"]?.ToString()?.Trim() ?? string.Empty;
					string prov = raw["DriverProviderName"]?.ToString()?.Trim() ?? "Microsoft";
					if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(ver)) continue;
					if (name.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase) ||
						name.Contains("Root Enumerator", StringComparison.OrdinalIgnoreCase) ||
						name.Contains("Composite Bus", StringComparison.OrdinalIgnoreCase) ||
						prov.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && cls.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
					if (!seen.Add(name)) continue;

					string rawDate = raw["DriverDate"]?.ToString() ?? string.Empty;
					string dateText = rawDate.Length >= 8 ? $"{rawDate[..4]}-{rawDate[4..6]}-{rawDate[6..8]}" : "-";
					items.Add(new SystemDriverItem(name, cls, prov, ver, dateText));
				}
			}
		}
		catch
		{
		}
		return items.OrderBy(i => i.DriverClass).ThenBy(i => i.DeviceName).Take(10).ToList();
	}

	private void RenderUpdatesView(
		UpdateCheckResult? appInfo,
		List<GpuDriverUpdateService.DriverInfo> gpuDrivers,
		List<SystemDriverItem> sysDrivers)
	{
		if (UpdatesListPanel == null) return;
		UpdatesListPanel.Children.Clear();

		AddUpdatesSectionHeader(L("Views.UpdSecParrot", "PARROTBOOST"));
		bool isStore = ApplicationUpdateService.IsPackagedMsix();
		bool appUpdateAvail = !isStore && appInfo?.IsUpdateAvailable == true;
		string appSub = appUpdateAvail
			? $"{L("Views.UpdAvailable", "Update available")} - v{appInfo!.LatestVersion}"
			: L("Views.UpdUpToDate", "Up to date");
		string appHex = appUpdateAvail ? "#F39C12" : "#2ECC71";

		var appCard = BuildColoredStatusUpdateCard(
			"ParrotBoost Desktop",
			appSub,
			isStore ? "Microsoft Store" : (appUpdateAvail ? L("Views.UpdBtnUpdate", "Update") : L("Views.UpdUpToDate", "Up to date")),
			appHex,
			async (btn) =>
			{
				if (isStore)
				{
					ApplicationUpdateService.OpenMicrosoftStoreUpdatesPage();
					return;
				}
				if (appUpdateAvail && !string.IsNullOrWhiteSpace(appInfo?.DownloadUrl))
				{
					await DownloadOrOpenDriverAsync(btn, "ParrotBoost_Setup.exe", appInfo.DownloadUrl);
				}
				else
				{
					OpenUrlSafe(ApplicationUpdateService.ReleasesPageUrl);
				}
			});
		UpdatesListPanel.Children.Add(appCard);

		AddUpdatesSectionHeader(L("Views.UpdSecGpu", "GRAPHICS DRIVERS"));
		foreach (var gpu in gpuDrivers)
		{
			bool overFiveMonths = gpu.IsOutdatedOverFiveMonths;
			string statusColorHex = !gpu.UpdateAvailable
				? "#2ECC71"
				: (overFiveMonths ? "#E74C3C" : "#F39C12");

			string sub = !gpu.UpdateAvailable
				? L("Views.UpdUpToDate", "Up to date")
				: (overFiveMonths
					? $"{L("Views.UpdOutdated", "Outdated (over 5 months)")} - {gpu.LatestVersion ?? "New"}"
					: $"{L("Views.UpdAvailable", "Update available")} - {gpu.LatestVersion ?? "New"}");

			string vendorShort = string.IsNullOrWhiteSpace(gpu.Manufacturer) || gpu.Manufacturer.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
				? "Driver"
				: gpu.Manufacturer;
			string btnLabel = gpu.UpdateAvailable ? $"{L("Views.UpdBtnUpdate", "Update")} {vendorShort}" : $"{L("Views.UpdBtnOpen", "Open")} {vendorShort}";

			var card = BuildColoredStatusUpdateCard(
				gpu.GpuName,
				sub,
				btnLabel,
				statusColorHex,
				_ =>
				{
					LaunchGpuVendorActionSameAsSpecs(gpu);
					return Task.CompletedTask;
				});
			UpdatesListPanel.Children.Add(card);
		}

		if (sysDrivers.Count > 0)
		{
			AddUpdatesSectionHeader(L("Views.UpdSecSys", "SYSTEM DRIVERS"));
			var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 0, -4, 0) };
			foreach (var sys in sysDrivers)
			{
				var card = new Border
				{
					CornerRadius = new CornerRadius(10),
					BorderThickness = new Thickness(1),
					Padding = new Thickness(14, 10, 14, 10),
					Margin = new Thickness(4)
				};
				card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
				card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

				var row = new Grid();
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

				var nameTxt = new TextBlock
				{
					Text = sys.DeviceName,
					FontSize = 12.5,
					FontWeight = FontWeights.SemiBold,
					VerticalAlignment = VerticalAlignment.Center,
					Margin = new Thickness(0, 0, 8, 0),
					TextTrimming = TextTrimming.CharacterEllipsis
				};
				nameTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

				var statusTxt = new TextBlock
				{
					Text = L("Views.UpdUpToDate", "Up to date"),
					FontSize = 11,
					FontWeight = FontWeights.SemiBold,
					VerticalAlignment = VerticalAlignment.Center
				};
				statusTxt.SetResourceReference(TextBlock.ForegroundProperty, "ColorPrimaryBrush");

				Grid.SetColumn(nameTxt, 0);
				Grid.SetColumn(statusTxt, 1);
				row.Children.Add(nameTxt);
				row.Children.Add(statusTxt);
				card.Child = row;
				grid.Children.Add(card);
			}
			UpdatesListPanel.Children.Add(grid);
		}
	}

	private void LaunchGpuVendorActionSameAsSpecs(GpuDriverUpdateService.DriverInfo gpu)
	{
		if (TryLaunchVendorGpuApp(gpu.Manufacturer))
		{
			return;
		}
		string targetUrl = !string.IsNullOrWhiteSpace(gpu.DownloadUrl) && !gpu.DownloadUrl.Contains("ms-windows-store", StringComparison.OrdinalIgnoreCase)
			? gpu.DownloadUrl
			: ResolveVendorDriverPageUrl(gpu.Manufacturer);
		OpenUrlSafe(targetUrl);
	}

	private Border BuildColoredStatusUpdateCard(
		string title,
		string subtitle,
		string buttonText,
		string accentHex,
		Func<System.Windows.Controls.Button, Task> onClick)
	{
		var accentColor = (Color)ColorConverter.ConvertFromString(accentHex);
		var accentBrush = new SolidColorBrush(accentColor);
		accentBrush.Freeze();
		var softBrush = new SolidColorBrush(Color.FromArgb(36, accentColor.R, accentColor.G, accentColor.B));
		softBrush.Freeze();

		var card = new Border
		{
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(1),
			BorderBrush = accentBrush,
			Padding = new Thickness(14, 12, 14, 12),
			Margin = new Thickness(0, 0, 0, 8)
		};
		card.SetResourceReference(Border.BackgroundProperty, "CardBackground");

		var grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
		var titleTxt = new TextBlock
		{
			Text = title,
			FontSize = 12.5,
			FontWeight = FontWeights.SemiBold,
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		titleTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

		var subTxt = new TextBlock
		{
			Text = subtitle,
			FontSize = 11,
			FontWeight = FontWeights.Medium,
			Foreground = accentBrush,
			Margin = new Thickness(0, 2, 0, 0),
			TextTrimming = TextTrimming.CharacterEllipsis
		};

		info.Children.Add(titleTxt);
		info.Children.Add(subTxt);

		var btn = new System.Windows.Controls.Button
		{
			Content = buttonText,
			MinWidth = 104,
			Padding = new Thickness(12, 5, 12, 5),
			FontSize = 11,
			FontWeight = FontWeights.Bold,
			VerticalAlignment = VerticalAlignment.Center,
			Background = softBrush,
			BorderBrush = accentBrush,
			BorderThickness = new Thickness(1.2),
			Foreground = accentBrush,
			Style = (Style)FindResource("ModernRoundedBtn")
		};
		btn.Click += async (_, _) => await onClick(btn);

		Grid.SetColumn(info, 0);
		Grid.SetColumn(btn, 1);
		grid.Children.Add(info);
		grid.Children.Add(btn);
		card.Child = grid;
		return card;
	}

	private void AddUpdatesSectionHeader(string title)
	{
		var tb = new TextBlock
		{
			Text = title,
			FontSize = 10.5,
			FontWeight = FontWeights.Bold,
			Margin = new Thickness(4, 12, 4, 6)
		};
		tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
		UpdatesListPanel.Children.Add(tb);
	}

	private Border BuildUpdateItemCard(
		string title,
		string subtitle,
		string buttonText,
		bool highlightAccent,
		Func<System.Windows.Controls.Button, Task> onClick)
	{
		var card = new Border
		{
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(1),
			Padding = new Thickness(14, 12, 14, 12),
			Margin = new Thickness(4, 4, 4, 6)
		};
		card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
		card.SetResourceReference(Border.BorderBrushProperty, highlightAccent ? "ColorPrimaryBrush" : "BorderBrush");

		var grid = new Grid();
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
		var titleTxt = new TextBlock
		{
			Text = title,
			FontSize = 13,
			FontWeight = FontWeights.SemiBold,
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		titleTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

		var subTxt = new TextBlock
		{
			Text = subtitle,
			FontSize = 11.5,
			Margin = new Thickness(0, 2, 0, 0),
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		subTxt.SetResourceReference(TextBlock.ForegroundProperty, highlightAccent ? "ColorPrimaryBrush" : "TextSecondary");

		info.Children.Add(titleTxt);
		info.Children.Add(subTxt);

		var btn = new System.Windows.Controls.Button
		{
			Content = buttonText,
			MinWidth = 120,
			Padding = new Thickness(12, 6, 12, 6),
			FontSize = 11.5,
			FontWeight = FontWeights.Bold,
			VerticalAlignment = VerticalAlignment.Center,
			Style = (Style)FindResource("ModernRoundedBtn")
		};
		if (highlightAccent)
		{
			btn.SetResourceReference(Control.BackgroundProperty, "ColorPrimaryBrush");
			btn.Foreground = System.Windows.Media.Brushes.White;
			btn.SetResourceReference(Control.BorderBrushProperty, "ColorPrimaryBrush");
		}
		else
		{
			btn.SetResourceReference(Control.BackgroundProperty, "SubtleCardBackground");
			btn.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
			btn.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
		}

		btn.Click += async (_, _) => await onClick(btn);

		Grid.SetColumn(info, 0);
		Grid.SetColumn(btn, 1);
		grid.Children.Add(info);
		grid.Children.Add(btn);
		card.Child = grid;
		return card;
	}

	private async Task DownloadOrOpenDriverAsync(System.Windows.Controls.Button btn, string fileName, string url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			ShowInAppToast("No download link available for this device.", "Updates", "warning");
			return;
		}

		btn.IsEnabled = false;
		object prevContent = btn.Content;
		btn.Content = "Connecting...";
		if (UpdatesProgressBar != null)
		{
			UpdatesProgressBar.Visibility = Visibility.Visible;
			UpdatesProgressBar.IsIndeterminate = true;
		}

		try
		{
			using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
			http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/126.0.0.0");

			using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
			string mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
			bool isBinaryDownload = resp.IsSuccessStatusCode &&
				!mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) &&
				(mediaType.Contains("octet-stream", StringComparison.OrdinalIgnoreCase) ||
				 mediaType.Contains("application/x-msdownload", StringComparison.OrdinalIgnoreCase) ||
				 mediaType.Contains("zip", StringComparison.OrdinalIgnoreCase) ||
				 url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
				 url.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ||
				 url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

			if (!isBinaryDownload)
			{
				OpenUrlSafe(url);
				ShowInAppToast("Opened official vendor download page in your browser.", "Driver Download", "info");
				return;
			}

			Directory.CreateDirectory(DriverDownloadFolder);
			if (OpenDriverFolderBtn != null) OpenDriverFolderBtn.Visibility = Visibility.Visible;

			string destPath = Path.Combine(DriverDownloadFolder, fileName);
			long totalBytes = resp.Content.Headers.ContentLength ?? -1L;

			if (UpdatesProgressBar != null && totalBytes > 0)
			{
				UpdatesProgressBar.IsIndeterminate = false;
				UpdatesProgressBar.Value = 0;
			}

			await using (var src = await resp.Content.ReadAsStreamAsync())
			await using (var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
			{
				byte[] buffer = new byte[81920];
				long readTotal = 0;
				int read;
				while ((read = await src.ReadAsync(buffer)) > 0)
				{
					await dst.WriteAsync(buffer.AsMemory(0, read));
					readTotal += read;
					if (totalBytes > 0)
					{
						int pct = (int)Math.Clamp((readTotal * 100L) / totalBytes, 0, 100);
						btn.Content = $"{pct}%";
						if (UpdatesProgressBar != null) UpdatesProgressBar.Value = pct;
					}
					else
					{
						btn.Content = $"{readTotal / (1024 * 1024)} MB";
					}
				}
			}

			ShowInAppToast($"Downloaded to Downloads\\ParrotBoost_Drivers\\{fileName}", "Driver Ready", "info");
			btn.Content = "Downloaded";
			try
			{
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(destPath) { UseShellExecute = true });
			}
			catch
			{
				OpenDriverFolderBtn_Click(this, new RoutedEventArgs());
			}
			return;
		}
		catch
		{
			OpenUrlSafe(url);
			ShowInAppToast("Opened vendor download page in your browser.", "Driver Download", "info");
		}
		finally
		{
			if (UpdatesProgressBar != null)
			{
				UpdatesProgressBar.IsIndeterminate = false;
				UpdatesProgressBar.Visibility = Visibility.Collapsed;
			}
			btn.IsEnabled = true;
			if (btn.Content?.ToString() == "Connecting...")
			{
				btn.Content = prevContent;
			}
		}
	}

	private static void OpenUrlSafe(string url)
	{
		try
		{
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
		}
		catch
		{
		}
	}
}
