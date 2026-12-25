using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Threading;
using NLog;
using NLog.Config;

namespace ParrotBoost;

public partial class App : System.Windows.Application
{
	private static Logger? _logger;

	private static Mutex? _singleInstanceMutex;

	private static EventWaitHandle? _wakeupEvent;

	private static RegisteredWaitHandle? _registeredWakeupWait;

	private static bool _ownsMutex;

	private static volatile bool _startupCompleted;

	private const int SW_RESTORE = 9;

	private const string SingleInstanceMutexName = "Local\\ParrotBoost_SingleInstance_EC963CDD";

	private const string SingleInstanceWakeupEventName = "Local\\ParrotBoost_Wakeup_EC963CDD";

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(nint hWnd);

	[DllImport("user32.dll")]
	private static extern bool ShowWindow(nint hWnd, int nCmdShow);

	protected override void OnStartup(StartupEventArgs e)
	{
		System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
		base.OnStartup(e);
		ConfigureNLog(e.Args);
		_logger = LogManager.GetCurrentClassLogger();

		// 1. Headless self-diagnostics mode runs immediately without UAC prompt or GUI mutex.
		if (e.Args.Contains("--self-diagnostics", StringComparer.OrdinalIgnoreCase))
		{
			_logger.Info("Application ParrotBoost v3.2.6 (JGS-Team) started (--self-diagnostics).");
			try
			{
				ParrotBoostRuntimeOptimizer.RunSelfDiagnostics();
				Shutdown(0);
				return;
			}
			catch (Exception ex)
			{
				_logger?.Error(ex, "Self-diagnostics failed.");
				Shutdown(1);
				return;
			}
		}

		// 2. Automatically elevate to Administrator on startup (works for standalone .exe, Setup .exe, AND Microsoft Store MSIX via allowElevation + AppExecutionAlias).
		if (AdminHelper.ShouldAutoElevateOnStartup(e.Args))
		{
			_logger.Info("Process is not elevated; auto-restarting with Administrator privileges...");
			if (AdminHelper.RestartAsAdmin(e.Args, exitCurrentProcess: false))
			{
				Shutdown(0);
				return;
			}
			_logger.Warn("Administrator auto-elevation was declined or unavailable; continuing in standard user mode.");
		}

		_logger.Info("Application ParrotBoost v3.2.6 (JGS-Team) started (Admin={0}, MSIX={1}).",
			AdminHelper.IsRunningAsAdmin(), ApplicationUpdateService.IsPackagedMsix());

		DispatcherUnhandledException += (object sender, DispatcherUnhandledExceptionEventArgs args) =>
		{
			_logger?.Error(args.Exception, "Unhandled UI Exception caught by App. {0}", args.Exception?.ToString());
			if (_startupCompleted && Current?.MainWindow != null && Current.MainWindow.IsLoaded)
			{
				args.Handled = true;
			}
			else
			{
				// Never leave an invisible zombie process holding the single-instance mutex if startup failed!
				ReleaseSingleInstanceResources();
			}
		};
		AppDomain.CurrentDomain.UnhandledException += (object sender, UnhandledExceptionEventArgs args) =>
		{
			_logger?.Error(args.ExceptionObject as Exception, "Unhandled AppDomain Exception. {0}", (args.ExceptionObject as Exception)?.ToString());
			if (args.IsTerminating)
			{
				ReleaseSingleInstanceResources();
			}
		};
		TaskScheduler.UnobservedTaskException += (object? sender, UnobservedTaskExceptionEventArgs args) =>
		{
			_logger?.Error((Exception)args.Exception, "Unobserved Task Exception. {0}", args.Exception?.ToString());
			args.SetObserved();
		};

		// 3. Single-instance mutex & wakeup event with explicit AuthenticatedUser ACL so elevated & standard tokens can always communicate.
		try
		{
			var authSid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);

			var mutexSecurity = new MutexSecurity();
			mutexSecurity.AddAccessRule(new MutexAccessRule(authSid, MutexRights.FullControl, AccessControlType.Allow));
			_singleInstanceMutex = MutexAcl.Create(initiallyOwned: true, SingleInstanceMutexName, out _ownsMutex, mutexSecurity);

			if (!_ownsMutex)
			{
				bool acquired = false;
				try
				{
					acquired = _singleInstanceMutex.WaitOne(0, exitContext: false);
				}
				catch (AbandonedMutexException)
				{
					acquired = true;
				}

				if (!acquired)
				{
					_logger.Info("Another instance of ParrotBoost is already running. Activating existing window and exiting.");
					ActivateExistingInstance();
					Shutdown(0);
					return;
				}
				_ownsMutex = true;
			}

			var eventSecurity = new EventWaitHandleSecurity();
			eventSecurity.AddAccessRule(new EventWaitHandleAccessRule(authSid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
			_wakeupEvent = EventWaitHandleAcl.Create(initialState: false, EventResetMode.AutoReset, SingleInstanceWakeupEventName, out _, eventSecurity);

			_registeredWakeupWait = ThreadPool.RegisterWaitForSingleObject(_wakeupEvent, (object? _, bool _) =>
			{
				Dispatcher?.BeginInvoke((Action)(() =>
				{
					try
					{
						if (MainWindow is MainWindow mainWindow2)
						{
							mainWindow2.RestoreWindowFromTray();
						}
					}
					catch (Exception wakeEx)
					{
						_logger?.Warn(wakeEx, "Failed to restore window on wakeup signal.");
					}
				}));
			}, null, -1, executeOnlyOnce: false);
		}
		catch (UnauthorizedAccessException uaEx)
		{
			// An elevated instance is already running with a stricter legacy DACL - wake/focus it and exit cleanly.
			_logger.Warn(uaEx, "Existing elevated instance owns single-instance mutex; signaling wakeup.");
			ActivateExistingInstance();
			Shutdown(0);
			return;
		}
		catch (Exception ex2)
		{
			_logger.Warn(ex2, "Failed to acquire single-instance mutex.");
		}

		// 4. Construct and display MainWindow safely; if construction fails, release mutex and report error instead of hanging invisibly.
		try
		{
			MainWindow mainWindow = new MainWindow();
			MainWindow = mainWindow;
			mainWindow.Show();
			_startupCompleted = true;
		}
		catch (Exception startupEx)
		{
			_logger.Fatal(startupEx, "Fatal error constructing or showing MainWindow.");
			ReleaseSingleInstanceResources();
			try
			{
				System.Windows.MessageBox.Show(
					$"ParrotBoost could not start properly:\n\n{startupEx.Message}",
					"ParrotBoost Startup Error",
					MessageBoxButton.OK,
					MessageBoxImage.Error);
			}
			catch
			{
			}
			Shutdown(1);
		}
	}

	private static void ReleaseSingleInstanceResources()
	{
		try
		{
			_registeredWakeupWait?.Unregister(null);
			_registeredWakeupWait = null;
			_wakeupEvent?.Dispose();
			_wakeupEvent = null;
			if (_ownsMutex && _singleInstanceMutex != null)
			{
				try
				{
					_singleInstanceMutex.ReleaseMutex();
				}
				catch
				{
				}
				_ownsMutex = false;
			}
			_singleInstanceMutex?.Dispose();
			_singleInstanceMutex = null;
		}
		catch
		{
		}
	}

	private static void ActivateExistingInstance()
	{
		try
		{
			using EventWaitHandle eventWaitHandle = EventWaitHandle.OpenExisting(SingleInstanceWakeupEventName);
			eventWaitHandle.Set();
		}
		catch (Exception ex)
		{
			_logger?.Debug(ex, "Could not signal wakeup event directly.");
		}
		Process[]? array = null;
		try
		{
			using Process process = Process.GetCurrentProcess();
			array = Process.GetProcessesByName(process.ProcessName);
			foreach (Process process2 in array)
			{
				if (process2.Id != process.Id && process2.MainWindowHandle != IntPtr.Zero)
				{
					ShowWindow(process2.MainWindowHandle, SW_RESTORE);
					SetForegroundWindow(process2.MainWindowHandle);
					break;
				}
			}
		}
		catch
		{
		}
		finally
		{
			if (array != null)
			{
				foreach (Process process3 in array)
				{
					try
					{
						process3.Dispose();
					}
					catch
					{
					}
				}
			}
		}
	}

	private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
	{
		SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
		brush.Freeze();
		return brush;
	}

	private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
	{
		SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
		brush.Freeze();
		return brush;
	}

	public static void ApplyThemeResources(ResourceDictionary resources, bool isDark)
	{
		SolidColorBrush windowBg = (isDark ? CreateFrozenBrush(18, 19, 18) : CreateFrozenBrush(239, 247, 243));
		SolidColorBrush cardBg = (isDark ? CreateFrozenBrush(30, 31, 28) : Brushes.White);
		SolidColorBrush textPrimary = (isDark ? CreateFrozenBrush(239, 247, 243) : CreateFrozenBrush(30, 31, 28));
		SolidColorBrush textSecondary = (isDark ? CreateFrozenBrush(152, 160, 155) : CreateFrozenBrush(68, 96, 80));
		SolidColorBrush borderBrush = (isDark ? CreateFrozenBrush(44, 46, 42) : CreateFrozenBrush(210, 224, 216));
		SolidColorBrush headerBg = (isDark ? CreateFrozenBrush(22, 23, 21) : CreateFrozenBrush(239, 247, 243));
		SolidColorBrush sidebarBg = (isDark ? CreateFrozenBrush(22, 23, 21) : CreateFrozenBrush(239, 247, 243));
		SolidColorBrush subtleCardBg = (isDark ? CreateFrozenBrush(37, 38, 34) : CreateFrozenBrush(228, 239, 233));
		SolidColorBrush boostBorder = (isDark ? CreateFrozenBrush(239, 247, 243) : CreateFrozenBrush(68, 96, 80));
		SolidColorBrush sliderTrackBg = (isDark ? CreateFrozenBrush(30, 31, 28) : CreateFrozenBrush(213, 226, 218));
		SolidColorBrush sliderTrackBorder = (isDark ? CreateFrozenBrush(44, 46, 42) : CreateFrozenBrush(180, 200, 188));
		SolidColorBrush sliderThumbBg = (isDark ? CreateFrozenBrush(30, 31, 28) : Brushes.White);
		SolidColorBrush primarySoft = CreateFrozenBrush(32, 46, 204, 113);
		SolidColorBrush linkHover = (isDark ? CreateFrozenBrush(46, 204, 113) : CreateFrozenBrush(68, 96, 80));
		SolidColorBrush surfaceTrack = (isDark ? CreateFrozenBrush(44, 46, 42) : CreateFrozenBrush(213, 226, 218));
		resources["WindowBackground"] = windowBg;
		resources["CardBackground"] = cardBg;
		resources["SidebarBackground"] = sidebarBg;
		resources["SubtleCardBackground"] = subtleCardBg;
		resources["TextPrimary"] = textPrimary;
		resources["TextSecondary"] = textSecondary;
		resources["BorderBrush"] = borderBrush;
		resources["HeaderBackground"] = headerBg;
		resources["BoostButtonBorderBrush"] = boostBorder;
		resources["SliderTrackBackground"] = sliderTrackBg;
		resources["SliderTrackBorder"] = sliderTrackBorder;
		resources["SliderThumbBackground"] = sliderThumbBg;
		resources["ColorPrimarySoft"] = primarySoft;
		resources["LinkHoverBrush"] = linkHover;
		resources["SurfaceTrackBrush"] = surfaceTrack;
	}

	private static void ConfigureNLog(string[]? args = null)
	{
		try
		{
			Assembly executingAssembly = Assembly.GetExecutingAssembly();
			string name = "ParrotBoost.nlog.config";
			using Stream? stream = executingAssembly.GetManifestResourceStream(name);
			if (stream != null)
			{
				using StreamReader streamReader = new StreamReader(stream);
				LogManager.Configuration = XmlLoggingConfiguration.CreateFromXmlString(streamReader.ReadToEnd());
			}
		}
		catch (Exception ex)
		{
			string value = "Error initializing NLog from embedded resource: " + ex.Message;
			if (IsHeadlessDiagnosticsMode(args))
			{
				Console.Error.WriteLine(value);
			}
		}
	}

	private static bool IsHeadlessDiagnosticsMode(string[]? args)
	{
		return (args ?? Environment.GetCommandLineArgs()).Contains("--self-diagnostics", StringComparer.OrdinalIgnoreCase);
	}

	protected override void OnExit(ExitEventArgs e)
	{
		try
		{
			SoundPlayerHelper.Cleanup();
			ReleaseSingleInstanceResources();
		}
		catch
		{
		}
		_logger?.Info("Application ParrotBoost v3.2.6 (JGS-Team) exiting.");
		LogManager.Shutdown();
		base.OnExit(e);
	}
}
