using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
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

	// Curated, proven, non-placebo tweaks ordered from highest FPS/latency impact to privacy & shell snappiness
	private static readonly (string Id, string Category)[] CuratedTweaks =
	[
		// 1. CPU, Power & Frame Pacing (Highest Impact)
		("cm_unpark", "CPU & Power"),
		("ss_pow", "CPU & Power"),
		("cm_prio", "CPU & Power"),
		("cm_mmcss", "CPU & Power"),
		("nra_mem_profile", "CPU & Power"),
		("ss_3", "CPU & Power"),
		("sc_fth", "CPU & Power"),
		("ss_tim", "CPU & Power"),

		// 2. GPU, Display & Input Latency
		("gd_hws", "GPU & Input"),
		("gd_fso", "GPU & Input"),
		("gd_mpo", "GPU & Input"),
		("p_dvr", "GPU & Input"),
		("gd_dwm", "GPU & Input"),
		("ws_mouse", "GPU & Input"),
		("di_iq", "GPU & Input"),
		("di_xhci", "GPU & Input"),
		("ux_sticky", "GPU & Input"),
		("gd_nv_tel", "GPU & Input"),
		("gd_nv_hdcp", "GPU & Input"),
		("gd_amd_tel", "GPU & Input"),
		("gd_amd_crash", "GPU & Input"),

		// 3. Network & Online Ping
		("no_thr", "Network"),
		("no_nag", "Network"),
		("p_dodl", "Network"),
		("no_ter", "Network"),
		("cm_dns", "Network"),

		// 4. Privacy, AI & Bloat
		("p_tel", "Privacy & AI"),
		("is_1", "Privacy & AI"),
		("p_cop", "Privacy & AI"),
		("p_recall", "Privacy & AI"),
		("p_clicktodo", "Privacy & AI"),
		("p_wid", "Privacy & AI"),
		("p_bg", "Privacy & AI"),
		("p_bingweb", "Privacy & AI"),
		("ws_vis", "Privacy & AI"),
		("ws_clas", "Privacy & AI")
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
						DashActivePlanText.Text = $"Power Plan: {planName}";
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
		if (RepairView != null) RepairView.Visibility = target == "Repair" ? Visibility.Visible : Visibility.Collapsed;

		UpdateNavButtonHighlight(NavDashboardBtn, target == "Dashboard");
		UpdateNavButtonHighlight(NavBenchmarksBtn, target == "Benchmarks");
		UpdateNavButtonHighlight(NavTweaksBtn, target == "Tweaks");
		UpdateNavButtonHighlight(NavRepairBtn, target == "Repair");

		if (target == "Tweaks" && TweaksListPanel != null && TweaksListPanel.Children.Count == 0)
		{
			RenderTweaksList();
		}
		if (target == "Benchmarks")
		{
			LoadSavedBenchmarkHistory();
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

	private async void QuickAction_Click(object sender, RoutedEventArgs e)
	{
		if (_tweakEngine == null || sender is not System.Windows.Controls.Button btn || btn.Tag is not string actionId)
		{
			return;
		}

		btn.IsEnabled = false;
		try
		{
			TweakExecutionResult res = await Task.Run(() => _tweakEngine.RunAction(actionId));
			ShowInAppToast(res.Message, res.Success ? "ParrotBoost" : "Action Notice", res.Success ? "info" : "warning");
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
			ShowInAppToast(ex.Message, "ParrotBoost", "warning");
		}
		finally
		{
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
				if (BenchOverallScoreText != null) BenchOverallScoreText.Text = "-";
				if (BenchOverallDeltaText != null) BenchOverallDeltaText.Text = "No benchmark runs saved yet";
				if (BenchProgressText != null) BenchProgressText.Text = "Ready";
				if (BenchHistoryHeader != null) BenchHistoryHeader.Visibility = Visibility.Collapsed;
				if (BenchHistoryPanel != null) BenchHistoryPanel.Children.Clear();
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
		ShowInAppToast("Saved benchmark results have been cleared.", "Benchmarks", "info");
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
			ShowInAppToast("Run a benchmark first before downloading a report.", "Benchmarks", "warning");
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
			Title = "Save ParrotBoost JGS Benchmark Report",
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
			ShowInAppToast("Benchmark report saved: " + Path.GetFileName(dlg.FileName), "Report Downloaded", "info");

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
			ShowInAppToast("Could not save report: " + ex.Message, "Report Error", "warning");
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

		string cpuTempStr = cpuTempC.HasValue && cpuTempC.Value > 0f ? $"{cpuTempC.Value:F1} &deg;C" : "Sensor N/A";
		string gpuTempStr = gpuTempC.HasValue && gpuTempC.Value > 0f ? $"{gpuTempC.Value:F1} &deg;C" : "Sensor N/A";
		string boostBadge = boostActive ? "ACTIVE (Optimized)" : "Standby (Default)";
		string deltaSummary = latest.PreviousOverallScore > 0
			? $"{(latest.OverallDeltaPercent >= 0 ? "+" : "")}{latest.OverallDeltaPercent:F1}% vs previous ({latest.PreviousOverallScore:N0} pts)"
			: "Baseline run recorded locally";

		var sb = new StringBuilder(16384);
		sb.AppendLine("<!DOCTYPE html>");
		sb.AppendLine("<html lang=\"en\"><head><meta charset=\"UTF-8\" />");
		sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />");
		sb.AppendLine("<title>ParrotBoost Benchmark Report - JGS-Team</title>");
		sb.AppendLine("<style>");
		sb.AppendLine("*{box-sizing:border-box;margin:0;padding:0}");
		sb.AppendLine("body{background:#0b110e;color:#eef6f1;font-family:'Segoe UI',Inter,system-ui,sans-serif;padding:34px 20px;line-height:1.5}");
		sb.AppendLine(".wrap{max-width:980px;margin:0 auto;background:#111a15;border:1px solid #24382d;border-radius:16px;padding:30px;box-shadow:0 24px 64px rgba(0,0,0,0.55)}");
		sb.AppendLine(".top{display:flex;flex-wrap:wrap;justify-content:space-between;align-items:center;gap:16px;padding-bottom:22px;border-bottom:1px solid #22352b}");
		sb.AppendLine(".brand{display:flex;align-items:center;gap:14px}");
		sb.AppendLine(".jgs-parrot{width:52px;height:52px;image-rendering:pixelated;background:#16241d;border:1px solid #2b4738;border-radius:12px;padding:6px}");
		sb.AppendLine(".jgs-word{font-size:24px;font-weight:900;letter-spacing:-0.02em;font-style:italic}");
		sb.AppendLine(".jgs-word .jgs{color:#e7f1eb}.jgs-word .team{background:linear-gradient(90deg,#2ecc71,#a3e635,#facc15,#fb923c);-webkit-background-clip:text;-webkit-text-fill-color:transparent}");
		sb.AppendLine(".sub{font-size:12.5px;color:#8fb09e;font-weight:600}");
		sb.AppendLine(".print-btn{background:#2ecc71;color:#062112;border:none;border-radius:8px;padding:9px 16px;font-weight:800;font-size:12.5px;cursor:pointer}");
		sb.AppendLine(".hero{display:grid;grid-template-columns:1.1fr 1.9fr;gap:16px;margin-top:22px}");
		sb.AppendLine(".box{background:#15201a;border:1px solid #24382d;border-radius:12px;padding:18px}");
		sb.AppendLine(".kicker{font-size:11px;font-weight:800;letter-spacing:0.1em;text-transform:uppercase;color:#8fb09e}");
		sb.AppendLine(".big-score{font-size:40px;font-weight:900;color:#2ecc71;margin:4px 0}");
		sb.AppendLine(".delta{font-size:12.5px;color:#b8d1c3;font-weight:600}");
		sb.AppendLine(".thermals{display:grid;grid-template-columns:repeat(2,1fr);gap:10px;margin-top:10px}");
		sb.AppendLine(".t-cell{background:#101814;border:1px solid #203228;border-radius:9px;padding:10px 12px}");
		sb.AppendLine(".t-lbl{font-size:11px;color:#8fb09e;font-weight:700;text-transform:uppercase}");
		sb.AppendLine(".t-val{font-size:17px;font-weight:800;color:#ffffff;margin-top:2px}.t-val span{color:#2ecc71;font-size:13px;margin-left:6px}");
		sb.AppendLine(".specs{margin-top:16px;display:grid;grid-template-columns:repeat(2,1fr);gap:8px 18px;font-size:12.8px;color:#c7ddd0}");
		sb.AppendLine(".specs strong{color:#8fb09e;font-weight:700}");
		sb.AppendLine(".mods{display:grid;grid-template-columns:repeat(2,1fr);gap:14px;margin-top:20px}");
		sb.AppendLine(".mod-head{display:flex;justify-content:space-between;align-items:center;margin-bottom:8px}");
		sb.AppendLine(".mod-title{font-weight:800;font-size:13.5px;letter-spacing:0.04em;text-transform:uppercase}");
		sb.AppendLine(".mod-pts{font-weight:800;font-size:14.5px;color:#2ecc71}");
		sb.AppendLine(".bar{height:6px;background:#0d1410;border-radius:99px;overflow:hidden;margin-bottom:10px}");
		sb.AppendLine(".fill{height:100%;background:linear-gradient(90deg,#2ecc71,#84cc16);border-radius:99px}");
		sb.AppendLine(".m-row{display:flex;justify-content:space-between;font-size:12.2px;padding:3px 0;border-bottom:1px solid rgba(255,255,255,0.04)}");
		sb.AppendLine(".m-row:last-child{border-bottom:none}.m-lbl{color:#9ab8a8}.m-val{font-weight:700;color:#eef6f1}");
		sb.AppendLine(".hist{margin-top:22px}.hist table{width:100%;border-collapse:collapse;font-size:12.5px;margin-top:8px}");
		sb.AppendLine(".hist th,.hist td{text-align:left;padding:8px 10px;border-bottom:1px solid #203228}.hist th{color:#8fb09e;font-size:11px;text-transform:uppercase}");
		sb.AppendLine(".foot{margin-top:22px;padding-top:14px;border-top:1px solid #203228;display:flex;justify-content:space-between;font-size:11.5px;color:#789886}");
		sb.AppendLine("@media print{body{background:#fff;color:#111;padding:0}.wrap{box-shadow:none;border:1px solid #ccc;background:#fff;color:#111}.print-btn{display:none}.box,.t-cell{background:#f7faf8;border-color:#d0ddd5}.t-val,.m-val,.mod-title,.jgs-word .jgs{color:#111}}");
		sb.AppendLine("@media(max-width:720px){.hero,.mods,.specs{grid-template-columns:1fr}}");
		sb.AppendLine("</style></head><body><div class=\"wrap\">");

		sb.AppendLine("<div class=\"top\"><div class=\"brand\">");
		sb.AppendLine(logoImgTag);
		sb.AppendLine("<div><div class=\"jgs-word\"><span class=\"jgs\">JGS-</span><span class=\"team\">Team</span> &middot; ParrotBoost</div>");
		sb.AppendLine($"<div class=\"sub\">System Benchmark &amp; Thermal Diagnostic Report &middot; {Esc(latest.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"))}</div></div></div>");
		sb.AppendLine("<button class=\"print-btn\" onclick=\"window.print()\">Print / Save PDF</button></div>");

		sb.AppendLine("<div class=\"hero\">");
		sb.AppendLine("<div class=\"box\"><div class=\"kicker\">Overall Performance Score</div>");
		sb.AppendLine($"<div class=\"big-score\">{latest.OverallScore:N0} pts</div>");
		sb.AppendLine($"<div class=\"delta\">Mode: {Esc(latest.Mode.ToUpperInvariant())} &middot; {Esc(deltaSummary)}</div></div>");

		sb.AppendLine("<div class=\"box\"><div class=\"kicker\">Live Temperatures &amp; System Load Snapshot</div><div class=\"thermals\">");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">CPU Temp &amp; Load</div><div class=\"t-val\">{cpuTempStr}<span>({cpuLoadPct:F0}% load)</span></div></div>");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">GPU Temp &amp; Load</div><div class=\"t-val\">{gpuTempStr}<span>({gpuLoadPct:F0}% load)</span></div></div>");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">Memory Usage</div><div class=\"t-val\">{ramUsedGb:F1} / {ramTotalGb:F0} GB<span>({ramLoadPct}%)</span></div></div>");
		sb.AppendLine($"<div class=\"t-cell\"><div class=\"t-lbl\">Boost &amp; Power Plan</div><div class=\"t-val\" style=\"font-size:13.5px\">{Esc(boostBadge)}<span>{Esc(powerPlanName)}</span></div></div>");
		sb.AppendLine("</div></div></div>");

		sb.AppendLine("<div class=\"box specs\">");
		sb.AppendLine($"<div><strong>Processor:</strong> {Esc(latest.Hardware.Cpu)} ({latest.Hardware.LogicalProcessors} Threads)</div>");
		sb.AppendLine($"<div><strong>Graphics:</strong> {Esc(latest.Hardware.Gpu)}</div>");
		sb.AppendLine($"<div><strong>Installed RAM:</strong> {latest.Hardware.RamGb:F1} GB</div>");
		sb.AppendLine($"<div><strong>System Drive:</strong> {Esc(latest.Hardware.SystemDrive)} ({Esc(Environment.OSVersion.VersionString)})</div>");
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
			sb.AppendLine("<div class=\"box hist\"><div class=\"kicker\">Recent Local Benchmark History</div><table><thead><tr><th>Date</th><th>Mode</th><th>Hardware</th><th>Score</th></tr></thead><tbody>");
			foreach (var run in history.Reverse().Take(6))
			{
				sb.AppendLine($"<tr><td>{Esc(run.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm"))}</td><td>{Esc(run.Mode.ToUpperInvariant())}</td><td>{Esc(run.Hardware.Cpu)}</td><td style=\"color:#2ecc71;font-weight:700\">{run.OverallScore:N0} pts</td></tr>");
			}
			sb.AppendLine("</tbody></table></div>");
		}

		sb.AppendLine("<div class=\"foot\"><span>Generated offline by ParrotBoost (JGS-Team) - Zero external telemetry</span><span>jgs-team.github.io/ParrotBoost</span></div>");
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

		BenchProgressText.Text = $"Running {mode}...";
		BenchOverallScoreText.Text = "...";
		BenchOverallDeltaText.Text = "Measuring hardware throughput & latency";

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
				});
			}));

			RenderBenchmarkResult(result, isSavedHistory: false);
			RenderBenchmarkHistoryStrip(_benchmarkSuite.LoadHistory());
		}
		catch (Exception ex)
		{
			BenchProgressText.Text = "Benchmark error: " + ex.Message;
		}
		finally
		{
			_benchmarkRunning = false;
			RunBenchmarkBtn.IsEnabled = true;
			if (ClearBenchHistoryBtn != null) ClearBenchHistoryBtn.IsEnabled = true;
			if (ExportBenchReportBtn != null) ExportBenchReportBtn.IsEnabled = true;
		}
	}

	private void RenderBenchmarkResult(BenchmarkRunResult result, bool isSavedHistory)
	{
		BenchResultsPanel.Children.Clear();

		BenchOverallScoreText.Text = $"{result.OverallScore:N0} pts";
		if (result.PreviousOverallScore > 0)
		{
			string sign = result.OverallDeltaPercent >= 0 ? "+" : "";
			BenchOverallDeltaText.Text = $"{sign}{result.OverallDeltaPercent:F1}% vs previous ({result.PreviousOverallScore:N0} pts)";
		}
		else
		{
			BenchOverallDeltaText.Text = "Baseline score saved locally";
		}

		BenchProgressText.Text = isSavedHistory
			? $"Last run: {result.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm} ({result.Mode})"
			: $"Finished {result.Timestamp.LocalDateTime:HH:mm:ss} · Saved";

		var grid = new UniformGrid { Columns = 2 };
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

		var title = new TextBlock
		{
			Text = mod.Label.ToUpperInvariant(),
			FontSize = 12,
			FontWeight = FontWeights.Bold,
			VerticalAlignment = VerticalAlignment.Center
		};
		title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
		titlePanel.Children.Add(title);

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
	private void BuildCategoryChips()
	{
		if (TweaksCategoryChipsPanel == null) return;
		TweaksCategoryChipsPanel.Children.Clear();

		foreach (string cat in ChipCategories)
		{
			string label = cat == "ALL" ? "All Curated" : cat;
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

	private void TweaksFilter_Changed(object sender, EventArgs e)
	{
		if (TweaksSearchHint != null && TweaksSearchBox != null)
		{
			TweaksSearchHint.Visibility = string.IsNullOrEmpty(TweaksSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
		}
		if (!_tweakHubInitialized || TweaksView == null || TweaksView.Visibility != Visibility.Visible)
		{
			return;
		}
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

		string query = (TweaksSearchBox?.Text ?? string.Empty).Trim();
		bool activeOnly = TweaksActiveOnlyCheck?.IsChecked == true;

		TweaksListPanel.Children.Clear();

		var filtered = TweakCatalogData.All
			.Where(t => CuratedLookup.ContainsKey(t.Id))
			.Where(t => IsGpuVendorTweakRelevant(t.Id))
			.Select(t => (Def: t, Meta: CuratedLookup[t.Id]))
			.Where(x => _selectedTweakChip == "ALL" || string.Equals(x.Meta.Category, _selectedTweakChip, StringComparison.OrdinalIgnoreCase))
			.Where(x => !activeOnly || (x.Def.Kind == TweakKind.Switch && _tweakEngine.GetTweakState(x.Def.Id)))
			.Where(x => string.IsNullOrEmpty(query)
				|| x.Def.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
				|| x.Def.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
				|| x.Meta.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
			.OrderBy(x => x.Meta.Order)
			.ToList();

		if (filtered.Count == 0)
		{
			var emptyTxt = new TextBlock
			{
				Text = activeOnly ? "No curated switches are currently active." : "No tweaks match your search.",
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
				Margin = new Thickness(4, 10, 4, 6)
			};
			headerRow.Children.Add(BuildVectorIcon(GetCategoryIconData(group.Key), 15, "ColorPrimaryBrush", new Thickness(0, 0, 8, 0)));
			var headerTxt = new TextBlock
			{
				Text = $"{group.Key.ToUpperInvariant()} ({group.Count()})",
				FontSize = 11,
				FontWeight = FontWeights.Bold,
				VerticalAlignment = VerticalAlignment.Center
			};
			headerTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			headerRow.Children.Add(headerTxt);
			TweaksListPanel.Children.Add(headerRow);

			var tileGrid = new UniformGrid { Columns = 2 };
			foreach (var item in group)
			{
				tileGrid.Children.Add(BuildTweakTileCard(item.Def, item.Meta.Category));
			}
			TweaksListPanel.Children.Add(tileGrid);
		}
	}

	private Border BuildTweakTileCard(TweakDefinition def, string category)
	{
		var card = new Border
		{
			CornerRadius = new CornerRadius(10),
			BorderThickness = new Thickness(1),
			Padding = new Thickness(12, 10, 12, 10),
			Margin = new Thickness(4)
		};
		card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
		card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

		var root = new Grid();
		root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

		var topRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
		topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		var icon = BuildVectorIcon(GetCategoryIconData(category), 16, "ColorPrimaryBrush", new Thickness(0, 1, 8, 0));
		Grid.SetColumn(icon, 0);
		topRow.Children.Add(icon);

		var titleStack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
		var title = new TextBlock
		{
			Text = def.Title,
			FontSize = 12,
			FontWeight = FontWeights.SemiBold,
			TextTrimming = TextTrimming.CharacterEllipsis
		};
		title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

		string impactLabel = category is "CPU & Power" or "GPU & Input" ? "High Impact" : "Recommended";
		var metaText = new TextBlock
		{
			Text = $"{impactLabel} · {def.Risk} Risk",
			FontSize = 10,
			FontWeight = FontWeights.Bold,
			Margin = new Thickness(0, 1, 0, 0),
			Foreground = def.Risk switch
			{
				RiskLevel.High => CreateFrozenBrush(231, 76, 60),
				RiskLevel.Medium => CreateFrozenBrush(243, 156, 18),
				_ => CreateFrozenBrush(46, 204, 113)
			}
		};

		titleStack.Children.Add(title);
		titleStack.Children.Add(metaText);
		Grid.SetColumn(titleStack, 1);
		topRow.Children.Add(titleStack);

		bool isSwitch = def.Kind == TweakKind.Switch;
		bool currentState = isSwitch && (_tweakEngine?.GetTweakState(def.Id) ?? false);

		var actionBtn = new System.Windows.Controls.Button
		{
			Content = isSwitch ? (currentState ? "ON" : "OFF") : "Apply",
			MinWidth = 60,
			Padding = new Thickness(10, 5, 10, 5),
			FontSize = 11,
			FontWeight = FontWeights.Bold,
			VerticalAlignment = VerticalAlignment.Top,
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

				ShowInAppToast(res.Message, def.Title, res.Success ? "info" : "warning");
				RefreshTweakHubStatus();
				RenderTweaksList();
			}
			finally
			{
				actionBtn.IsEnabled = true;
			}
		};

		Grid.SetColumn(actionBtn, 2);
		topRow.Children.Add(actionBtn);

		Grid.SetRow(topRow, 0);
		root.Children.Add(topRow);

		if (!string.IsNullOrWhiteSpace(def.Description))
		{
			var desc = new TextBlock
			{
				Text = def.Description,
				FontSize = 10.5,
				TextWrapping = TextWrapping.Wrap,
				MaxHeight = 32,
				TextTrimming = TextTrimming.CharacterEllipsis
			};
			desc.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
			Grid.SetRow(desc, 1);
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
			// Device repairs - only show if device exists on this PC
			"fix_dev_bt" => p.HasBluetooth,
			"fix_dev_cam" => p.HasCamera,
			"fix_dev_imaging" => p.HasScanner,
			"fix_dev_virt" => p.HasVirtualNic,
			"fix_dev_printer" => p.HasPrinter,
			"fix_dev_mic" => p.HasMicrophone,
			"fix_dev_audio" => p.HasAudioOutput,
			"fix_dev_net" => p.HasWifi || p.HasEthernet,
			"fix_dev_disk" => p.DisabledOrProblemDeviceClasses.Contains("DiskDrive"),

			// Service repairs - hide absent hardware services!
			"fix_svc_1" or "fix_svc_23" => p.HasPrinter,
			"fix_svc_4" => p.HasCamera || p.HasScanner,
			"fix_svc_5" => p.HasBluetooth,
			"fix_svc_6" => p.HasWifi,
			"fix_svc_7" => p.HasEthernet,
			"fix_svc_3" => p.HasMicrophone,
			"fix_svc_2" => p.HasAudioOutput,
			"fix_svc_15" => p.HasTouchDigitizer,
			"fix_svc_16" or "fix_svc_17" or "fix_svc_18" or "fix_svc_19" => p.BrokenServices.Contains(def.Id),

			// System policy repairs - only show IPv6/Teredo if user uses IPv6 or disabled it, and only show policy repairs that are actually modified!
			"fix_sys_7" or "fix_sys_8" => p.UsesOrModifiedIpv6 && p.ModifiedSystemPolicies.Contains("fix_sys_7"),
			_ when def.Id.StartsWith("fix_sys_", StringComparison.OrdinalIgnoreCase) => p.ModifiedSystemPolicies.Contains(def.Id),

			_ => true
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

		int hiddenCount = allRepairs.Count - relevant.Count;
		if (RepairSubtitleText != null)
		{
			RepairSubtitleText.Text = $"Showing {relevant.Count} modules matched to your PC ({hiddenCount} unused/absent features hidden automatically).";
		}

		var tileGrid = new UniformGrid { Columns = 2 };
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
			var title = new TextBlock { Text = def.Title, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
			title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

			string statusPrefix = needsAttention ? "Modified / Disabled · " : "";
			var sub = new TextBlock
			{
				Text = statusPrefix + (string.IsNullOrWhiteSpace(def.Description) ? def.Group : def.Description),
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
				Content = "Restore",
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
}
