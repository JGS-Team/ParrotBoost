using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using LibreHardwareMonitor.Hardware;
using NLog;

namespace ParrotBoost;

internal sealed class WindowsTemperatureProvider : ITemperatureProvider, IDisposable
{
	[StructLayout(LayoutKind.Sequential)]
	private struct SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
	{
		public long IdleTime;
		public long KernelTime;
		public long UserTime;
		public long DpcTime;
		public long InterruptTime;
		public uint InterruptCount;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct nvmlUtilization_t
	{
		public uint gpu;
		public uint memory;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct nvmlMemory_t
	{
		public ulong total;
		public ulong free;
		public ulong used;
	}

	private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

	private const int SystemProcessorPerformanceInformation = 8;

	private readonly int _processorCount = Math.Max(1, Environment.ProcessorCount);

	private SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]? _previousCoreTimes;

	private SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] _currentCoreTimes;

	private readonly float[] _coreLoadsScratch;

	private readonly Dictionary<uint, string> _nvmlGpuNames = new Dictionary<uint, string>();

	private bool _nvmlInitialized;

	private bool _nvmlUnavailable;

	private readonly Lock _lhmLock = new Lock();

	private Computer? _lhmComputer;

	private bool _lhmGpuEnabled;

	private bool _lhmFaulted;

	private int _lhmEmptyCpuReads;

	private int _lhmEmptyGpuReads;

	private DateTimeOffset _nextLhmCpuProbeUtc = DateTimeOffset.MinValue;

	private DateTimeOffset _nextLhmGpuProbeUtc = DateTimeOffset.MinValue;

	private readonly List<string> _detectedLhmGpuNames = new List<string>();

	private DateTimeOffset _nextExternalWmiProbeUtc = DateTimeOffset.MinValue;

	private string? _cachedExternalWmiNamespace;

	private DateTimeOffset _nextAcpiWmiProbeUtc = DateTimeOffset.MinValue;

	private DateTimeOffset _nextCimv2ThermalProbeUtc = DateTimeOffset.MinValue;

	private DateTimeOffset _nextThermalCounterProbeUtc = DateTimeOffset.MinValue;

	private List<PerformanceCounter>? _thermalPerfCounters;

	private DateTimeOffset _nextGpuEngineCounterProbeUtc = DateTimeOffset.MinValue;

	private DateTimeOffset _lastGpuEngineRefreshUtc = DateTimeOffset.MinValue;

	private List<PerformanceCounter>? _gpuEnginePerfCounters;

	private float? _lastValidGpuEngineLoad;

	private DateTimeOffset _nextNvidiaSmiProbeUtc = DateTimeOffset.MinValue;

	private DateTimeOffset _nextWin32TempProbeUtc = DateTimeOffset.MinValue;

	private DateTimeOffset _nextWmiGpuEngineProbeUtc = DateTimeOffset.MinValue;

	private bool _nvApiInitialized;

	private bool _nvApiUnavailable;

	private bool _adlInitialized;

	private bool _adlUnavailable;

	private IntPtr _adlLibHandle;

	private IntPtr _adlContext;

	private bool _lhmMotherboardEnabled;

	private bool _disposed;

	static WindowsTemperatureProvider()
	{
		try
		{
			NativeLibrary.SetDllImportResolver(typeof(WindowsTemperatureProvider).Assembly, ResolveNativeLibrary);
		}
		catch
		{
		}
	}

	private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
	{
		if (!string.Equals(libraryName, "nvml.dll", StringComparison.OrdinalIgnoreCase))
		{
			return IntPtr.Zero;
		}
		string sysPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
		if (File.Exists(sysPath) && NativeLibrary.TryLoad(sysPath, out IntPtr sysHandle))
		{
			return sysHandle;
		}
		string legacyNvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
		if (File.Exists(legacyNvsmi) && NativeLibrary.TryLoad(legacyNvsmi, out IntPtr nvsmiHandle))
		{
			return nvsmiHandle;
		}
		return IntPtr.Zero;
	}

	public string ProviderName => "Windows/LibreHardwareMonitor+NativeTelemetry";

	public WindowsTemperatureProvider()
	{
		_currentCoreTimes = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[_processorCount];
		_coreLoadsScratch = new float[_processorCount];
		try
		{
			SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] initial = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[_processorCount];
			int structSize = Marshal.SizeOf<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
			if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, initial, structSize * _processorCount, out _) == 0)
			{
				_previousCoreTimes = initial;
			}
		}
		catch
		{
		}
	}

	[DllImport("ntdll.dll")]
	private static extern int NtQuerySystemInformation(
		int SystemInformationClass,
		[Out] SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] SystemInformation,
		int SystemInformationLength,
		out int ReturnLength);

	[DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", ExactSpelling = true)]
	private static extern int nvmlInit();

	[DllImport("nvml.dll", EntryPoint = "nvmlShutdown", ExactSpelling = true)]
	private static extern int nvmlShutdown();

	[DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2", ExactSpelling = true)]
	private static extern int nvmlDeviceGetCount(out uint deviceCount);

	[DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", ExactSpelling = true)]
	private static extern int nvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

	[DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature", ExactSpelling = true)]
	private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

	[DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates", ExactSpelling = true)]
	private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out nvmlUtilization_t utilization);

	[DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo", ExactSpelling = true)]
	private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out nvmlMemory_t memory);

	[DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi, ExactSpelling = true)]
	private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

	public TemperatureProviderReadResult Read(DateTimeOffset timestampUtc)
	{
		List<TemperatureSensorReading> readings = new List<TemperatureSensorReading>(8);
		float[] cpuCoreLoads = ReadPerCoreCpuLoad(out float? totalCpuLoad);

		ReadNvidiaGpuTelemetry(timestampUtc, readings, out float? gpuLoad, out float? vramUsagePercent);

		if (!readings.Any(r => r.Origin == TemperatureOrigin.GpuCore) || !gpuLoad.HasValue)
		{
			TryReadNvApiFallback(timestampUtc, readings, ref gpuLoad);
		}

		if (!readings.Any(r => r.Origin == TemperatureOrigin.GpuCore) || !gpuLoad.HasValue)
		{
			TryReadAmdAdlFallback(timestampUtc, readings, ref gpuLoad);
		}

		bool hasNvmlGpuTemp = readings.Any(r => r.Origin == TemperatureOrigin.GpuCore);
		bool hasCpuTemp = TryReadLibreHardwareMonitorSensors(
			timestampUtc,
			readings,
			skipNvidiaGpuTemps: hasNvmlGpuTemp,
			skipNvidiaGpusCompletely: hasNvmlGpuTemp && gpuLoad.HasValue,
			ref gpuLoad,
			ref vramUsagePercent);

		if (!readings.Any(r => r.Origin == TemperatureOrigin.GpuCore) || !gpuLoad.HasValue)
		{
			TryReadNvidiaSmiFallback(timestampUtc, readings, ref gpuLoad);
		}

		if (!gpuLoad.HasValue)
		{
			gpuLoad = TryReadWindowsGpuEngineLoad(timestampUtc);
		}
		if (!gpuLoad.HasValue)
		{
			gpuLoad = TryReadWmiGpuEngineLoad(timestampUtc);
		}

		if (!hasCpuTemp)
		{
			float? cpuCelsius = TryReadFallbackRing3CpuTemperature(timestampUtc);
			if (cpuCelsius.HasValue)
			{
				readings.Add(new TemperatureSensorReading(
					"cpu/package",
					"CPU",
					"CPU Package",
					TemperatureOrigin.CpuPackage,
					cpuCelsius.Value,
					timestampUtc,
					TemperatureReadStatus.Ok));
			}
		}

		// iGPU / multi-GPU support: if no GPU temperature sensor reported a value, fall back to CPU temperature;
		// also add CPU-backed fallback readings for any detected iGPUs that lack dedicated temperature sensors.
		string? primaryDetectedLhmGpu;
		List<string> detectedLhmSnapshot;
		using (_lhmLock.EnterScope())
		{
			primaryDetectedLhmGpu = _detectedLhmGpuNames.FirstOrDefault();
			detectedLhmSnapshot = _detectedLhmGpuNames.ToList();
		}
		ApplyGpuCpuTemperatureFallback(readings, timestampUtc, primaryDetectedLhmGpu);
		ApplyPerIgpuCpuTemperatureFallbacks(readings, timestampUtc, detectedLhmSnapshot);

		return new TemperatureProviderReadResult
		{
			Readings = readings,
			CpuLoad = totalCpuLoad,
			GpuLoad = gpuLoad,
			VramUsagePercent = vramUsagePercent,
			CpuCoreLoads = cpuCoreLoads
		};
	}

	internal static void ApplyGpuCpuTemperatureFallback(
		List<TemperatureSensorReading> readings,
		DateTimeOffset timestampUtc,
		string? detectedGpuName = null)
	{
		if (readings == null || readings.Count == 0)
		{
			return;
		}

		bool hasValidGpuTemp = readings.Any((TemperatureSensorReading r) =>
			r.Origin == TemperatureOrigin.GpuCore &&
			r.IsValid &&
			r.Celsius.HasValue &&
			r.Celsius.Value > 5f &&
			r.Celsius.Value < 125f);
		if (hasValidGpuTemp)
		{
			return;
		}

		TemperatureSensorReading? cpuReading = HardwareTelemetryService.SelectPrimaryCpuTemperature(readings);
		if (cpuReading != null && cpuReading.Celsius.HasValue)
		{
			readings.Add(new TemperatureSensorReading(
				"gpu/fallback/cpu",
				string.IsNullOrWhiteSpace(detectedGpuName) ? "iGPU" : detectedGpuName,
				"GPU Core (CPU Fallback)",
				TemperatureOrigin.GpuCore,
				cpuReading.Celsius.Value,
				timestampUtc,
				TemperatureReadStatus.Ok));
		}
	}

	internal static void ApplyPerIgpuCpuTemperatureFallbacks(
		List<TemperatureSensorReading> readings,
		DateTimeOffset timestampUtc,
		IReadOnlyList<string>? detectedGpuNames)
	{
		if (readings == null || readings.Count == 0 || detectedGpuNames == null || detectedGpuNames.Count == 0)
		{
			return;
		}
		TemperatureSensorReading? cpuReading = HardwareTelemetryService.SelectPrimaryCpuTemperature(readings);
		if (cpuReading == null || !cpuReading.Celsius.HasValue)
		{
			return;
		}
		int fallbackIdx = 0;
		foreach (string gpuName in detectedGpuNames)
		{
			if (string.IsNullOrWhiteSpace(gpuName) || !MainWindow.IsIntegratedGpu(gpuName))
			{
				continue;
			}
			bool alreadyHasTemp = readings.Any((TemperatureSensorReading r) =>
				r.Origin == TemperatureOrigin.GpuCore &&
				r.IsValid &&
				r.Celsius.HasValue &&
				string.Equals(r.DeviceName, gpuName, StringComparison.OrdinalIgnoreCase));
			if (!alreadyHasTemp)
			{
				readings.Add(new TemperatureSensorReading(
					$"gpu/fallback/cpu/igpu/{fallbackIdx++}",
					gpuName,
					"GPU Core (CPU Fallback)",
					TemperatureOrigin.GpuCore,
					cpuReading.Celsius.Value,
					timestampUtc,
					TemperatureReadStatus.Ok));
			}
		}
	}

	private float[] ReadPerCoreCpuLoad(out float? totalLoad)
	{
		totalLoad = null;
		try
		{
			int structSize = Marshal.SizeOf<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
			int status = NtQuerySystemInformation(SystemProcessorPerformanceInformation, _currentCoreTimes, structSize * _processorCount, out _);
			if (status == 0)
			{
				int validCores = 0;
				if (_previousCoreTimes != null && _previousCoreTimes.Length == _currentCoreTimes.Length)
				{
					double sumLoad = 0.0;
					for (int i = 0; i < _currentCoreTimes.Length; i++)
					{
						long idleDiff = _currentCoreTimes[i].IdleTime - _previousCoreTimes[i].IdleTime;
						long kernelDiff = _currentCoreTimes[i].KernelTime - _previousCoreTimes[i].KernelTime;
						long userDiff = _currentCoreTimes[i].UserTime - _previousCoreTimes[i].UserTime;
						long totalDiff = kernelDiff + userDiff;
						if (totalDiff > 0)
						{
							long activeDiff = Math.Max(0L, totalDiff - idleDiff);
							float corePct = Compatibility.Clamp((float)(activeDiff * 100.0 / totalDiff), 0f, 100f);
							_coreLoadsScratch[validCores++] = corePct;
							sumLoad += corePct;
						}
					}
					if (validCores > 0)
					{
						totalLoad = Compatibility.Clamp((float)(sumLoad / validCores), 0f, 100f);
					}
				}
				_previousCoreTimes ??= new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[_processorCount];
				(_previousCoreTimes, _currentCoreTimes) = (_currentCoreTimes, _previousCoreTimes);
				if (validCores > 0)
				{
					float[] result = new float[validCores];
					Array.Copy(_coreLoadsScratch, result, validCores);
					return result;
				}
			}
		}
		catch
		{
		}
		return Array.Empty<float>();
	}

	private void ReadNvidiaGpuTelemetry(DateTimeOffset timestampUtc, List<TemperatureSensorReading> readings, out float? gpuLoad, out float? vramUsagePercent)
	{
		gpuLoad = null;
		vramUsagePercent = null;
		if (_nvmlUnavailable)
		{
			return;
		}
		try
		{
			if (!_nvmlInitialized)
			{
				if (nvmlInit() != 0)
				{
					_nvmlUnavailable = true;
					return;
				}
				_nvmlInitialized = true;
			}
			if (nvmlDeviceGetCount(out uint count) != 0 || count == 0)
			{
				_nvmlUnavailable = true;
				try
				{
					nvmlShutdown();
				}
				catch
				{
				}
				_nvmlInitialized = false;
				return;
			}
			for (uint i = 0; i < count; i++)
			{
				if (nvmlDeviceGetHandleByIndex(i, out IntPtr device) != 0 || device == IntPtr.Zero)
				{
					continue;
				}
				if (!_nvmlGpuNames.TryGetValue(i, out string? gpuName))
				{
					StringBuilder nameBuf = new StringBuilder(96);
					gpuName = (nvmlDeviceGetName(device, nameBuf, (uint)nameBuf.Capacity) == 0 && nameBuf.Length > 0)
						? nameBuf.ToString()
						: $"GPU {i}";
					_nvmlGpuNames[i] = gpuName;
				}

				if (nvmlDeviceGetTemperature(device, 0, out uint tempC) == 0 && tempC > 0 && tempC < 125)
				{
					readings.Add(new TemperatureSensorReading(
						$"gpu/{i}/core",
						gpuName,
						"GPU Core",
						TemperatureOrigin.GpuCore,
						tempC,
						timestampUtc,
						TemperatureReadStatus.Ok,
						null,
						(int)i));
				}

				if (nvmlDeviceGetUtilizationRates(device, out nvmlUtilization_t util) == 0)
				{
					float load = Compatibility.Clamp(util.gpu, 0f, 100f);
					gpuLoad = gpuLoad.HasValue ? Math.Max(gpuLoad.Value, load) : load;
				}

				if (nvmlDeviceGetMemoryInfo(device, out nvmlMemory_t mem) == 0 && mem.total > 0)
				{
					float vramPct = Compatibility.Clamp((float)((double)mem.used * 100.0 / mem.total), 0f, 100f);
					vramUsagePercent = vramUsagePercent.HasValue ? Math.Max(vramUsagePercent.Value, vramPct) : vramPct;
				}
			}
		}
		catch (DllNotFoundException)
		{
			_nvmlUnavailable = true;
		}
		catch (EntryPointNotFoundException)
		{
			_nvmlUnavailable = true;
		}
		catch (BadImageFormatException)
		{
			_nvmlUnavailable = true;
		}
		catch
		{
		}
	}

	private bool TryReadLibreHardwareMonitorSensors(
		DateTimeOffset timestampUtc,
		List<TemperatureSensorReading> readings,
		bool skipNvidiaGpuTemps,
		bool skipNvidiaGpusCompletely,
		ref float? gpuLoad,
		ref float? vramUsagePercent)
	{
		bool probeCpu = timestampUtc >= _nextLhmCpuProbeUtc;
		bool probeGpu = timestampUtc >= _nextLhmGpuProbeUtc;
		if (_lhmFaulted || (!probeCpu && !probeGpu))
		{
			return false;
		}

		using (_lhmLock.EnterScope())
		{
			probeCpu = timestampUtc >= _nextLhmCpuProbeUtc;
			probeGpu = timestampUtc >= _nextLhmGpuProbeUtc;
			if (_disposed || _lhmFaulted || (!probeCpu && !probeGpu))
			{
				return false;
			}

			try
			{
				if (_lhmComputer == null)
				{
					_lhmGpuEnabled = true;
					Computer computer = new Computer
					{
						IsCpuEnabled = true,
						IsGpuEnabled = true,
						IsMotherboardEnabled = false,
						IsMemoryEnabled = false,
						IsStorageEnabled = false,
						IsNetworkEnabled = false,
						IsControllerEnabled = false,
						IsPsuEnabled = false,
						IsBatteryEnabled = false
					};
					computer.Open();
					_lhmComputer = computer;
				}
				else if (!_lhmGpuEnabled)
				{
					_lhmGpuEnabled = true;
					try
					{
						_lhmComputer.IsGpuEnabled = true;
					}
					catch (Exception exGpuEnable)
					{
						Logger.Debug(exGpuEnable, "LibreHardwareMonitor GPU probe enable skipped (no supported GPU/iGPU sensor interface).");
						_lhmGpuEnabled = false;
						_nextLhmGpuProbeUtc = timestampUtc.AddMinutes(5);
						probeGpu = false;
					}
				}

				bool foundCpuTemp = false;
				bool foundGpuSensor = false;
				bool hasNonSkippedLhmGpu = false;
				int cpuSensorIndex = 0;
				int gpuSensorIndex = 0;

				foreach (IHardware hardware in _lhmComputer.Hardware)
				{
					if (hardware.HardwareType == HardwareType.Cpu)
					{
						if (!probeCpu)
						{
							continue;
						}
						try
						{
							hardware.Update();
							foundCpuTemp |= CollectLhmCpuTemperatureSensors(hardware, timestampUtc, readings, ref cpuSensorIndex);
							foreach (IHardware sub in hardware.SubHardware)
							{
								try
								{
									sub.Update();
									foundCpuTemp |= CollectLhmCpuTemperatureSensors(sub, timestampUtc, readings, ref cpuSensorIndex);
								}
								catch (Exception exSub)
								{
									Logger.Trace(exSub, "Skipping unsupported CPU sub-hardware sensor.");
								}
							}
						}
						catch (Exception exCpu)
						{
							Logger.Debug(exCpu, "LibreHardwareMonitor CPU update failed for {0}.", hardware.Name);
						}
					}
					else if (probeGpu && IsLhmGpuHardware(hardware.HardwareType))
					{
						if (skipNvidiaGpusCompletely && hardware.HardwareType == HardwareType.GpuNvidia)
						{
							continue;
						}
						bool allowGpuTemp = !(skipNvidiaGpuTemps && hardware.HardwareType == HardwareType.GpuNvidia);
						hasNonSkippedLhmGpu = true;
						try
						{
							hardware.Update();
							if (!string.IsNullOrWhiteSpace(hardware.Name) && !_detectedLhmGpuNames.Contains(hardware.Name, StringComparer.OrdinalIgnoreCase))
							{
								_detectedLhmGpuNames.Add(hardware.Name);
							}
							foundGpuSensor |= CollectLhmGpuSensors(hardware, timestampUtc, readings, ref gpuSensorIndex, ref gpuLoad, ref vramUsagePercent, allowGpuTemp);
							foreach (IHardware sub in hardware.SubHardware)
							{
								try
								{
									sub.Update();
									foundGpuSensor |= CollectLhmGpuSensors(sub, timestampUtc, readings, ref gpuSensorIndex, ref gpuLoad, ref vramUsagePercent, allowGpuTemp);
								}
								catch (Exception exGpuSub)
								{
									Logger.Trace(exGpuSub, "Skipping unsupported GPU sub-hardware sensor.");
								}
							}
						}
						catch (Exception exGpu)
						{
							Logger.Debug(exGpu, "LibreHardwareMonitor GPU/iGPU update skipped for {0}.", hardware.Name);
						}
					}
				}

				// Legacy CPU / LGA775 (e.g. Core 2 Duo E8400) SuperIO & ATK0110 motherboard fallback when CPU MSR sensors return empty:
				if (probeCpu && !foundCpuTemp)
				{
					try
					{
						if (!_lhmMotherboardEnabled)
						{
							_lhmMotherboardEnabled = true;
							_lhmComputer.IsMotherboardEnabled = true;
						}
						foreach (IHardware mb in _lhmComputer.Hardware.Where(h => h.HardwareType == HardwareType.Motherboard))
						{
							mb.Update();
							foundCpuTemp |= CollectMotherboardCpuTemperatureSensors(mb, timestampUtc, readings, ref cpuSensorIndex);
							foreach (IHardware subMb in mb.SubHardware)
							{
								subMb.Update();
								foundCpuTemp |= CollectMotherboardCpuTemperatureSensors(subMb, timestampUtc, readings, ref cpuSensorIndex);
							}
						}
					}
					catch
					{
					}
				}

				if (probeGpu)
				{
					if (foundGpuSensor)
					{
						_lhmEmptyGpuReads = 0;
					}
					else if (!hasNonSkippedLhmGpu || ++_lhmEmptyGpuReads >= 3)
					{
						// Single-NVIDIA system (handled by NVML) or iGPU/headless adapter with no LHM sensors; back off quietly.
						_nextLhmGpuProbeUtc = timestampUtc.AddSeconds(60);
					}
				}

				if (probeCpu)
				{
					if (foundCpuTemp)
					{
						_lhmEmptyCpuReads = 0;
						return true;
					}

					if (++_lhmEmptyCpuReads >= 3)
					{
						// PawnIO driver may not be installed/loaded; back off to avoid polling empty MSRs every second.
						_nextLhmCpuProbeUtc = timestampUtc.AddSeconds(60);
					}
				}
			}
			catch (Exception ex)
			{
				Logger.Debug(ex, "LibreHardwareMonitor sensor probe failed.");
				_lhmFaulted = true;
				try
				{
					_lhmComputer?.Close();
				}
				catch
				{
				}
				_lhmComputer = null;
			}
		}

		return false;
	}

	private static bool CollectLhmCpuTemperatureSensors(
		IHardware hardware,
		DateTimeOffset timestampUtc,
		List<TemperatureSensorReading> readings,
		ref int sensorIndex)
	{
		bool found = false;
		foreach (ISensor sensor in hardware.Sensors)
		{
			if (sensor.SensorType != SensorType.Temperature || !sensor.Value.HasValue)
			{
				continue;
			}
			float val = sensor.Value.Value;
			if (float.IsNaN(val) || float.IsInfinity(val) || val <= 5f || val >= 125f)
			{
				continue;
			}

			string sensorName = sensor.Name ?? "CPU Temperature";
			// Detect CPU-die integrated GPU sensors (Intel GT Cores / AMD APU GFX)
			if (sensorName.Contains("GT", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("Graphics", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("GFX", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("iGPU", StringComparison.OrdinalIgnoreCase))
			{
				readings.Add(new TemperatureSensorReading(
					$"gpu/cpu-die/{sensorIndex++}",
					"Integrated Graphics",
					sensorName,
					TemperatureOrigin.GpuCore,
					(float)Math.Round(val, 1),
					timestampUtc,
					TemperatureReadStatus.Ok,
					null,
					sensor.Index));
				continue;
			}

			bool isPackage = sensorName.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("Max", StringComparison.OrdinalIgnoreCase) ||
				sensorName.Contains("Average", StringComparison.OrdinalIgnoreCase);

			readings.Add(new TemperatureSensorReading(
				$"cpu/lhm/{sensorIndex++}",
				hardware.Name ?? "CPU",
				sensorName,
				isPackage ? TemperatureOrigin.CpuPackage : TemperatureOrigin.CpuCore,
				(float)Math.Round(val, 1),
				timestampUtc,
				TemperatureReadStatus.Ok,
				null,
				sensor.Index));
			found = true;
		}
		return found;
	}

	private static bool IsLhmGpuHardware(HardwareType type)
	{
		return type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
	}

	private static bool CollectMotherboardCpuTemperatureSensors(
		IHardware hardware,
		DateTimeOffset timestampUtc,
		List<TemperatureSensorReading> readings,
		ref int sensorIndex)
	{
		bool found = false;
		foreach (ISensor sensor in hardware.Sensors)
		{
			if (sensor.SensorType != SensorType.Temperature || !sensor.Value.HasValue)
			{
				continue;
			}
			float val = sensor.Value.Value;
			if (float.IsNaN(val) || float.IsInfinity(val) || val <= 10f || val >= 115f)
			{
				continue;
			}
			string name = sensor.Name ?? string.Empty;
			if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
				name.Contains("CPUTIN", StringComparison.OrdinalIgnoreCase) ||
				name.Contains("Processor", StringComparison.OrdinalIgnoreCase) ||
				name.Contains("Socket", StringComparison.OrdinalIgnoreCase))
			{
				readings.Add(new TemperatureSensorReading(
					$"cpu/mb/{sensorIndex++}",
					hardware.Name ?? "Motherboard SuperIO",
					name,
					TemperatureOrigin.CpuPackage,
					(float)Math.Round(val, 1),
					timestampUtc,
					TemperatureReadStatus.Ok,
					null,
					sensor.Index));
				found = true;
			}
		}
		return found;
	}

	private static bool CollectLhmGpuSensors(
		IHardware hardware,
		DateTimeOffset timestampUtc,
		List<TemperatureSensorReading> readings,
		ref int sensorIndex,
		ref float? gpuLoad,
		ref float? vramUsagePercent,
		bool allowTemperature = true)
	{
		bool foundAny = false;
		float? memUsedMb = null;
		float? memTotalMb = null;
		foreach (ISensor sensor in hardware.Sensors)
		{
			if (!sensor.Value.HasValue || float.IsNaN(sensor.Value.Value) || float.IsInfinity(sensor.Value.Value))
			{
				continue;
			}
			string name = sensor.Name ?? string.Empty;
			if (allowTemperature && sensor.SensorType == SensorType.Temperature && sensor.Value.Value > 5f && sensor.Value.Value < 125f)
			{
				readings.Add(new TemperatureSensorReading(
					$"gpu/lhm/{sensorIndex++}",
					hardware.Name ?? "GPU",
					string.IsNullOrWhiteSpace(name) ? "GPU Core" : name,
					TemperatureOrigin.GpuCore,
					(float)Math.Round(sensor.Value.Value, 1),
					timestampUtc,
					TemperatureReadStatus.Ok,
					null,
					sensor.Index));
				foundAny = true;
			}
			else if (sensor.SensorType == SensorType.Load)
			{
				if (name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
					name.Contains("D3D", StringComparison.OrdinalIgnoreCase) ||
					name.Equals("3D", StringComparison.OrdinalIgnoreCase) ||
					name.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
					name.Contains("Compute", StringComparison.OrdinalIgnoreCase) ||
					name.Contains("Video", StringComparison.OrdinalIgnoreCase))
				{
					float load = Compatibility.Clamp(sensor.Value.Value, 0f, 100f);
					gpuLoad = gpuLoad.HasValue ? Math.Max(gpuLoad.Value, load) : load;
					foundAny = true;
				}
				else if (name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
				{
					float memPct = Compatibility.Clamp(sensor.Value.Value, 0f, 100f);
					vramUsagePercent = vramUsagePercent.HasValue ? Math.Max(vramUsagePercent.Value, memPct) : memPct;
					foundAny = true;
				}
			}
			else if (sensor.SensorType is SensorType.SmallData or SensorType.Data)
			{
				if ((name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase) || name.Contains("Dedicated Memory Used", StringComparison.OrdinalIgnoreCase)) && sensor.Value.Value >= 0f)
				{
					memUsedMb = sensor.Value.Value;
					foundAny = true;
				}
				else if ((name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase) || name.Contains("Dedicated Memory Total", StringComparison.OrdinalIgnoreCase)) && sensor.Value.Value > 0f)
				{
					memTotalMb = sensor.Value.Value;
				}
			}
		}

		if (memUsedMb.HasValue && memTotalMb.HasValue && memTotalMb.Value > 0f)
		{
			float calcVramPct = Compatibility.Clamp(memUsedMb.Value * 100f / memTotalMb.Value, 0f, 100f);
			vramUsagePercent = vramUsagePercent.HasValue ? Math.Max(vramUsagePercent.Value, calcVramPct) : calcVramPct;
		}
		return foundAny;
	}

	private float? TryReadFallbackRing3CpuTemperature(DateTimeOffset nowUtc)
	{
		// Only report authentic hardware sensor readings; never fabricate a synthetic CPU temperature from CPU load.
		float? coreTemp = TryReadCoreTempSharedMemory();
		if (coreTemp.HasValue)
		{
			return coreTemp.Value;
		}

		float? hwInfoTemp = TryReadHwInfoSharedMemory();
		if (hwInfoTemp.HasValue)
		{
			return hwInfoTemp.Value;
		}

		float? aidaTemp = TryReadAida64SharedMemory();
		if (aidaTemp.HasValue)
		{
			return aidaTemp.Value;
		}

		float? extTemp = TryReadExternalMonitorWmiTemperature(nowUtc);
		if (extTemp.HasValue)
		{
			return extTemp.Value;
		}

		float? win32ProbeTemp = TryReadWin32TemperatureProbe(nowUtc);
		if (win32ProbeTemp.HasValue)
		{
			return win32ProbeTemp.Value;
		}

		float? acpiTemp = TryReadAcpiThermalZoneTemperature(nowUtc);
		if (acpiTemp.HasValue)
		{
			return acpiTemp.Value;
		}

		float? perfTemp = TryReadThermalZonePerfCounters(nowUtc);
		if (perfTemp.HasValue)
		{
			return perfTemp.Value;
		}

		return TryReadCimv2ThermalZoneTemperature(nowUtc);
	}

	private float? TryReadExternalMonitorWmiTemperature(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextExternalWmiProbeUtc)
		{
			return null;
		}

		string[] namespaces = _cachedExternalWmiNamespace != null
			? new[] { _cachedExternalWmiNamespace }
			: new[] { "root\\LibreHardwareMonitor", "root\\OpenHardwareMonitor" };

		foreach (string ns in namespaces)
		{
			try
			{
				using ManagementObjectSearcher searcher = new ManagementObjectSearcher(ns, "SELECT Name, Value, SensorType FROM Sensor WHERE SensorType='Temperature'");
				foreach (ManagementObject item in ((IEnumerable)searcher.Get()).Cast<ManagementObject>())
				{
					string name = item["Name"]?.ToString() ?? string.Empty;
					if ((name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || name.Contains("Package", StringComparison.OrdinalIgnoreCase) || name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) || name.Contains("Core", StringComparison.OrdinalIgnoreCase)) && item["Value"] != null)
					{
						float val = Convert.ToSingle(item["Value"]);
						if (val > 10f && val < 120f)
						{
							_cachedExternalWmiNamespace = ns;
							return (float)Math.Round(val, 1);
						}
					}
				}
			}
			catch
			{
			}
		}

		_cachedExternalWmiNamespace = null;
		_nextExternalWmiProbeUtc = nowUtc.AddSeconds(60);
		return null;
	}

	private float? TryReadAcpiThermalZoneTemperature(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextAcpiWmiProbeUtc)
		{
			return null;
		}
		try
		{
			ManagementScope scope = new ManagementScope("\\\\.\\root\\WMI", new ConnectionOptions { EnablePrivileges = true });
			scope.Connect();
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"));
			float? best = null;
			bool anyZone = false;
			foreach (ManagementObject item in ((IEnumerable)searcher.Get()).Cast<ManagementObject>())
			{
				anyZone = true;
				if (item["CurrentTemperature"] != null)
				{
					float celsius = Convert.ToSingle(item["CurrentTemperature"]) / 10f - 273.15f;
					if (celsius > 15f && celsius < 115f && Math.Abs(celsius - 27.85f) > 0.08f && Math.Abs(celsius - 29.85f) > 0.08f)
					{
						if (!best.HasValue || celsius > best.Value) best = celsius;
					}
				}
			}
			if (best.HasValue)
			{
				return (float)Math.Round(best.Value, 1);
			}
			_nextAcpiWmiProbeUtc = nowUtc.AddSeconds(anyZone ? 15 : 180);
			return null;
		}
		catch
		{
			_nextAcpiWmiProbeUtc = nowUtc.AddMinutes(3);
			return null;
		}
	}

	private float? TryReadThermalZonePerfCounters(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextThermalCounterProbeUtc)
		{
			return null;
		}
		try
		{
			if (_thermalPerfCounters == null)
			{
				if (!PerformanceCounterCategory.Exists("Thermal Zone Information"))
				{
					_nextThermalCounterProbeUtc = nowUtc.AddMinutes(5);
					return null;
				}
				var category = new PerformanceCounterCategory("Thermal Zone Information");
				string[] instances = category.GetInstanceNames();
				var list = new List<PerformanceCounter>(instances.Length);
				foreach (string inst in instances)
				{
					try
					{
						var pc = new PerformanceCounter("Thermal Zone Information", "High Precision Temperature", inst, readOnly: true);
						_ = pc.NextValue();
						list.Add(pc);
					}
					catch
					{
						try
						{
							var pcFallback = new PerformanceCounter("Thermal Zone Information", "Temperature", inst, readOnly: true);
							_ = pcFallback.NextValue();
							list.Add(pcFallback);
						}
						catch
						{
						}
					}
				}
				_thermalPerfCounters = list;
			}

			float? best = null;
			foreach (PerformanceCounter pc in _thermalPerfCounters)
			{
				float raw = pc.NextValue();
				float celsius = (raw > 2000f) ? (raw / 10f - 273.15f) : (raw - 273.15f);
				if (celsius > 15f && celsius < 115f && Math.Abs(celsius - 27.85f) > 0.08f && Math.Abs(celsius - 29.85f) > 0.08f)
				{
					if (!best.HasValue || celsius > best.Value) best = celsius;
				}
			}
			if (best.HasValue)
			{
				return (float)Math.Round(best.Value, 1);
			}
			_nextThermalCounterProbeUtc = nowUtc.AddSeconds(_thermalPerfCounters.Count > 0 ? 10 : 180);
			return null;
		}
		catch
		{
			DisposeThermalCounters();
			_nextThermalCounterProbeUtc = nowUtc.AddMinutes(3);
			return null;
		}
	}

	private void TryReadNvidiaSmiFallback(DateTimeOffset nowUtc, List<TemperatureSensorReading> readings, ref float? gpuLoad)
	{
		if (nowUtc < _nextNvidiaSmiProbeUtc)
		{
			return;
		}
		_nextNvidiaSmiProbeUtc = nowUtc.AddSeconds(3);
		try
		{
			string smiPath = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
			if (!File.Exists(smiPath))
			{
				smiPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
			}
			if (!File.Exists(smiPath))
			{
				_nextNvidiaSmiProbeUtc = nowUtc.AddMinutes(5);
				return;
			}
			using Process proc = new Process
			{
				StartInfo = new ProcessStartInfo
				{
					FileName = smiPath,
					Arguments = "--query-gpu=name,temperature.gpu,utilization.gpu --format=csv,noheader,nounits",
					CreateNoWindow = true,
					UseShellExecute = false,
					RedirectStandardOutput = true
				}
			};
			proc.Start();
			string output = proc.StandardOutput.ReadToEnd();
			proc.WaitForExit(1200);
			if (string.IsNullOrWhiteSpace(output))
			{
				return;
			}
			bool hasExistingGpuTemp = readings.Any(r => r.Origin == TemperatureOrigin.GpuCore);
			int idx = 0;
			foreach (string rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				string[] parts = rawLine.Split(',');
				if (parts.Length < 2) continue;
				string gName = parts[0].Trim();
				if (!hasExistingGpuTemp && float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float tempC) && tempC > 5f && tempC < 125f)
				{
					readings.Add(new TemperatureSensorReading(
						$"gpu/smi/{idx}",
						string.IsNullOrWhiteSpace(gName) ? "NVIDIA GPU" : gName,
						"GPU Core",
						TemperatureOrigin.GpuCore,
						tempC,
						nowUtc,
						TemperatureReadStatus.Ok,
						null,
						idx));
				}
				if (parts.Length >= 3 && float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float utilPct) && utilPct >= 0f && utilPct <= 100f)
				{
					gpuLoad = gpuLoad.HasValue ? Math.Max(gpuLoad.Value, utilPct) : utilPct;
				}
				idx++;
			}
		}
		catch
		{
			_nextNvidiaSmiProbeUtc = nowUtc.AddMinutes(2);
		}
	}

	private float? TryReadWindowsGpuEngineLoad(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextGpuEngineCounterProbeUtc)
		{
			return _lastValidGpuEngineLoad;
		}
		try
		{
			if (_gpuEnginePerfCounters == null || nowUtc - _lastGpuEngineRefreshUtc > TimeSpan.FromSeconds(30))
			{
				DisposeGpuEngineCounters();
				if (!PerformanceCounterCategory.Exists("GPU Engine"))
				{
					_nextGpuEngineCounterProbeUtc = nowUtc.AddMinutes(5);
					return null;
				}
				var category = new PerformanceCounterCategory("GPU Engine");
				string[] instances = category.GetInstanceNames();
				var counters = new List<PerformanceCounter>(Math.Min(instances.Length, 160));
				foreach (string inst in instances)
				{
					if (!inst.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase) &&
						!inst.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase) &&
						!inst.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase) &&
						!inst.Contains("engtype_Copy", StringComparison.OrdinalIgnoreCase) &&
						!inst.Contains("engtype_LegacyOverlay", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
					try
					{
						var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, readOnly: true);
						_ = pc.NextValue();
						counters.Add(pc);
					}
					catch
					{
					}
				}
				_gpuEnginePerfCounters = counters;
				_lastGpuEngineRefreshUtc = nowUtc;
				if (counters.Count == 0)
				{
					return _lastValidGpuEngineLoad;
				}
				if (_lastValidGpuEngineLoad.HasValue)
				{
					return _lastValidGpuEngineLoad;
				}
				Thread.Sleep(45);
			}

			double sum3D = 0, sumCompute = 0, sumVideo = 0, sumCopy = 0;
			foreach (PerformanceCounter pc in _gpuEnginePerfCounters)
			{
				try
				{
					float v = pc.NextValue();
					if (float.IsNaN(v) || float.IsInfinity(v) || v <= 0f) continue;
					string inst = pc.InstanceName;
					if (inst.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)) sum3D += v;
					else if (inst.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)) sumCompute += v;
					else if (inst.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase)) sumVideo += v;
					else sumCopy += v;
				}
				catch
				{
				}
			}
			double maxEngine = Math.Max(Math.Max(sum3D, sumCompute), Math.Max(sumVideo, sumCopy));
			float clamped = Compatibility.Clamp((float)maxEngine, 0f, 100f);
			_lastValidGpuEngineLoad = clamped;
			return clamped;
		}
		catch
		{
			DisposeGpuEngineCounters();
			_nextGpuEngineCounterProbeUtc = nowUtc.AddSeconds(30);
			return _lastValidGpuEngineLoad;
		}
	}

	private void DisposeGpuEngineCounters()
	{
		if (_gpuEnginePerfCounters != null)
		{
			foreach (PerformanceCounter pc in _gpuEnginePerfCounters)
			{
				try { pc.Dispose(); } catch { }
			}
			_gpuEnginePerfCounters = null;
		}
	}

	private void DisposeThermalCounters()
	{
		if (_thermalPerfCounters != null)
		{
			foreach (PerformanceCounter pc in _thermalPerfCounters)
			{
				try { pc.Dispose(); } catch { }
			}
			_thermalPerfCounters = null;
		}
	}

	private float? TryReadCimv2ThermalZoneTemperature(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextCimv2ThermalProbeUtc)
		{
			return null;
		}
		try
		{
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\CIMV2", "SELECT HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
			foreach (ManagementObject item in ((IEnumerable)searcher.Get()).Cast<ManagementObject>())
			{
				float? celsius = null;
				if (item["HighPrecisionTemperature"] != null)
				{
					float hp = Convert.ToSingle(item["HighPrecisionTemperature"]);
					if (hp > 2731f && hp < 4000f)
					{
						celsius = hp / 10f - 273.15f;
					}
				}
				if (!celsius.HasValue && item["Temperature"] != null)
				{
					float k = Convert.ToSingle(item["Temperature"]);
					if (k > 273f && k < 400f)
					{
						celsius = k - 273.15f;
					}
				}
				if (celsius.HasValue && celsius.Value > 15f && celsius.Value < 118f &&
					Math.Abs(celsius.Value - 27.85f) > 0.08f && Math.Abs(celsius.Value - 29.85f) > 0.08f)
				{
					return (float)Math.Round(celsius.Value, 1);
				}
			}
		}
		catch
		{
		}
		_nextCimv2ThermalProbeUtc = nowUtc.AddMinutes(5);
		return null;
	}

	internal static float? TryReadCoreTempSharedMemory()
	{
		try
		{
			using MemoryMappedFile mmf = MemoryMappedFile.OpenExisting("CoreTempMappingObject", MemoryMappedFileRights.Read);
			using MemoryMappedViewAccessor acc = mmf.CreateViewAccessor(0L, 1024L, MemoryMappedFileAccess.Read);
			int coreCount = acc.ReadInt32(8L);
			if (coreCount > 0 && coreCount <= 128)
			{
				float sum = 0f;
				int count = 0;
				for (int i = 0; i < coreCount; i++)
				{
					float t = acc.ReadSingle(12 + i * 4);
					if (t > 10f && t < 120f)
					{
						sum += t;
						count++;
					}
				}
				if (count > 0)
				{
					return (float)Math.Round(sum / count, 1);
				}
			}
		}
		catch
		{
		}
		return null;
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate IntPtr NvApiQueryInterfaceDelegate(uint id);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int NvApiInitializeDelegate();

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int NvApiEnumPhysicalGPUsDelegate([Out] IntPtr[] handles, out int count);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int NvApiGpuGetFullNameDelegate(IntPtr handle, [Out] byte[] nameBytes);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int NvApiGpuGetThermalSettingsDelegate(IntPtr handle, uint sensorIndex, [In, Out] byte[] thermalBytes);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int NvApiGpuGetDynamicPstatesInfoExDelegate(IntPtr handle, [In, Out] byte[] pstatesBytes);

	private IntPtr _nvApiLibHandle;
	private NvApiEnumPhysicalGPUsDelegate? _nvApiEnumGpus;
	private NvApiGpuGetFullNameDelegate? _nvApiGetFullName;
	private NvApiGpuGetThermalSettingsDelegate? _nvApiGetThermal;
	private NvApiGpuGetDynamicPstatesInfoExDelegate? _nvApiGetPstates;

	private void TryReadNvApiFallback(DateTimeOffset nowUtc, List<TemperatureSensorReading> readings, ref float? gpuLoad)
	{
		if (_nvApiUnavailable)
		{
			return;
		}
		try
		{
			if (!_nvApiInitialized)
			{
				if (!NativeLibrary.TryLoad("nvapi64.dll", out IntPtr lib))
				{
					_nvApiUnavailable = true;
					return;
				}
				if (!NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out IntPtr qiPtr) || qiPtr == IntPtr.Zero)
				{
					NativeLibrary.Free(lib);
					_nvApiUnavailable = true;
					return;
				}
				var qi = Marshal.GetDelegateForFunctionPointer<NvApiQueryInterfaceDelegate>(qiPtr);
				IntPtr initPtr = qi(0x0150E828u);
				IntPtr enumPtr = qi(0xE5AC921Fu);
				IntPtr namePtr = qi(0xCEEE8E9Fu);
				IntPtr thermPtr = qi(0xE3640A56u);
				IntPtr pstatePtr = qi(0x60DED2EDu);

				if (initPtr == IntPtr.Zero || enumPtr == IntPtr.Zero)
				{
					NativeLibrary.Free(lib);
					_nvApiUnavailable = true;
					return;
				}

				var initFn = Marshal.GetDelegateForFunctionPointer<NvApiInitializeDelegate>(initPtr);
				if (initFn() != 0)
				{
					NativeLibrary.Free(lib);
					_nvApiUnavailable = true;
					return;
				}

				_nvApiLibHandle = lib;
				_nvApiEnumGpus = Marshal.GetDelegateForFunctionPointer<NvApiEnumPhysicalGPUsDelegate>(enumPtr);
				_nvApiGetFullName = namePtr != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<NvApiGpuGetFullNameDelegate>(namePtr) : null;
				_nvApiGetThermal = thermPtr != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<NvApiGpuGetThermalSettingsDelegate>(thermPtr) : null;
				_nvApiGetPstates = pstatePtr != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<NvApiGpuGetDynamicPstatesInfoExDelegate>(pstatePtr) : null;
				_nvApiInitialized = true;
			}

			if (_nvApiEnumGpus == null)
			{
				return;
			}

			IntPtr[] handles = new IntPtr[64];
			if (_nvApiEnumGpus(handles, out int count) != 0 || count <= 0)
			{
				return;
			}

			bool hasTemp = readings.Any(r => r.Origin == TemperatureOrigin.GpuCore);
			for (int i = 0; i < Math.Min(count, 8); i++)
			{
				IntPtr gpu = handles[i];
				if (gpu == IntPtr.Zero) continue;

				string gpuName = "NVIDIA GeForce";
				if (_nvApiGetFullName != null)
				{
					byte[] nameBuf = new byte[64];
					if (_nvApiGetFullName(gpu, nameBuf) == 0)
					{
						int nul = Array.IndexOf(nameBuf, (byte)0);
						string parsed = Encoding.ASCII.GetString(nameBuf, 0, nul >= 0 ? nul : nameBuf.Length).Trim();
						if (!string.IsNullOrWhiteSpace(parsed))
						{
							gpuName = parsed;
						}
					}
				}

				if (!hasTemp && _nvApiGetThermal != null)
				{
					byte[] thermBuf = new byte[128];
					BitConverter.GetBytes((2 << 16) | 68).CopyTo(thermBuf, 0);
					int status = _nvApiGetThermal(gpu, 15u, thermBuf);
					if (status != 0)
					{
						Array.Clear(thermBuf, 0, thermBuf.Length);
						BitConverter.GetBytes((1 << 16) | 68).CopyTo(thermBuf, 0);
						status = _nvApiGetThermal(gpu, 15u, thermBuf);
					}
					if (status == 0)
					{
						int sensorCount = Math.Clamp(BitConverter.ToInt32(thermBuf, 4), 0, 3);
						for (int s = 0; s < sensorCount; s++)
						{
							int baseOff = 8 + s * 20;
							int curTemp = BitConverter.ToInt32(thermBuf, baseOff + 12);
							int target = BitConverter.ToInt32(thermBuf, baseOff + 16);
							if (curTemp > 5 && curTemp < 125 && (target == 1 || s == 0))
							{
								readings.Add(new TemperatureSensorReading(
									$"gpu/nvapi/{i}",
									gpuName,
									"GPU Core",
									TemperatureOrigin.GpuCore,
									curTemp,
									nowUtc,
									TemperatureReadStatus.Ok,
									null,
									i));
								hasTemp = true;
								break;
							}
						}
					}
				}

				if (!gpuLoad.HasValue && _nvApiGetPstates != null)
				{
					byte[] pstateBuf = new byte[128];
					BitConverter.GetBytes((1 << 16) | 72).CopyTo(pstateBuf, 0);
					if (_nvApiGetPstates(gpu, pstateBuf) == 0)
					{
						uint flags = BitConverter.ToUInt32(pstateBuf, 4);
						if ((flags & 1u) != 0)
						{
							uint isPresent = BitConverter.ToUInt32(pstateBuf, 8);
							uint pct = BitConverter.ToUInt32(pstateBuf, 12);
							if ((isPresent & 1u) != 0 && pct <= 100)
							{
								gpuLoad = Compatibility.Clamp(pct, 0f, 100f);
							}
						}
					}
				}
			}
		}
		catch
		{
			_nvApiUnavailable = true;
		}
	}

	private float? TryReadWmiGpuEngineLoad(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextWmiGpuEngineProbeUtc)
		{
			return null;
		}
		_nextWmiGpuEngineProbeUtc = nowUtc.AddSeconds(2);
		try
		{
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(
				"root\\CIMV2",
				"SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
			double sum3D = 0;
			double sumCompute = 0;
			double sumVideo = 0;
			bool foundAny = false;
			foreach (ManagementObject obj in ((IEnumerable)searcher.Get()).Cast<ManagementObject>())
			{
				foundAny = true;
				string name = obj["Name"]?.ToString() ?? string.Empty;
				float val = obj["UtilizationPercentage"] != null ? Convert.ToSingle(obj["UtilizationPercentage"]) : 0f;
				if (val <= 0f || float.IsNaN(val)) continue;
				if (name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)) sum3D += val;
				else if (name.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)) sumCompute += val;
				else if (name.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase)) sumVideo += val;
			}
			if (foundAny)
			{
				double maxEngine = Math.Max(sum3D, Math.Max(sumCompute, sumVideo));
				return Compatibility.Clamp((float)maxEngine, 0f, 100f);
			}
			_nextWmiGpuEngineProbeUtc = nowUtc.AddMinutes(3);
		}
		catch
		{
			_nextWmiGpuEngineProbeUtc = nowUtc.AddMinutes(3);
		}
		return null;
	}

	private float? TryReadWin32TemperatureProbe(DateTimeOffset nowUtc)
	{
		if (nowUtc < _nextWin32TempProbeUtc)
		{
			return null;
		}
		try
		{
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(
				"root\\CIMV2",
				"SELECT Name, CurrentReading FROM Win32_TemperatureProbe");
			foreach (ManagementObject item in ((IEnumerable)searcher.Get()).Cast<ManagementObject>())
			{
				if (item["CurrentReading"] == null) continue;
				float raw = Convert.ToSingle(item["CurrentReading"]);
				float celsius = raw > 2000f ? (raw / 10f - 273.15f) : (raw > 200f ? (raw - 273.15f) : (raw > 120f ? raw / 10f : raw));
				if (celsius > 15f && celsius < 118f)
				{
					return (float)Math.Round(celsius, 1);
				}
			}
		}
		catch
		{
		}
		_nextWin32TempProbeUtc = nowUtc.AddMinutes(5);
		return null;
	}

	private static float? TryReadHwInfoSharedMemory()
	{
		try
		{
			using MemoryMappedFile mmf = MemoryMappedFile.OpenExisting("Global\\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
			using MemoryMappedViewAccessor acc = mmf.CreateViewAccessor(0L, 64L, MemoryMappedFileAccess.Read);
			uint sig = acc.ReadUInt32(0L);
			if (sig == 0x53695748u) // "HWiS"
			{
				uint offsetReading = acc.ReadUInt32(28L);
				uint sizeReading = acc.ReadUInt32(32L);
				uint numReading = Math.Min(acc.ReadUInt32(36L), 512u);
				if (offsetReading > 0 && sizeReading >= 312 && numReading > 0)
				{
					using MemoryMappedViewAccessor rAcc = mmf.CreateViewAccessor(offsetReading, (long)sizeReading * numReading, MemoryMappedFileAccess.Read);
					byte[] labelBytes = new byte[128];
					for (uint i = 0; i < numReading; i++)
					{
						long pos = (long)i * sizeReading;
						int sensorType = rAcc.ReadInt32(pos);
						if (sensorType != 1) continue; // SENSOR_TYPE_TEMP
						rAcc.ReadArray(pos + 12, labelBytes, 0, 128);
						string label = Encoding.ASCII.GetString(labelBytes).TrimEnd('\0');
						if (label.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
							label.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
							label.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
							label.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
						{
							double val = rAcc.ReadDouble(pos + 280);
							if (val > 15.0 && val < 118.0)
							{
								return (float)Math.Round(val, 1);
							}
						}
					}
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static float? TryReadAida64SharedMemory()
	{
		try
		{
			using MemoryMappedFile mmf = MemoryMappedFile.OpenExisting("AIDA64_SensorValues", MemoryMappedFileRights.Read);
			using MemoryMappedViewAccessor acc = mmf.CreateViewAccessor(0L, 4096L, MemoryMappedFileAccess.Read);
			byte[] buf = new byte[4096];
			acc.ReadArray(0L, buf, 0, buf.Length);
			int len = Array.IndexOf(buf, (byte)0);
			string xml = Encoding.Default.GetString(buf, 0, len >= 0 ? len : buf.Length);
			var match = System.Text.RegularExpressions.Regex.Match(xml, @"<temp>.*?<label>([^<]*CPU[^<]*)</label>.*?<value>([0-9.]+)</value>", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			if (match.Success && float.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float temp) && temp > 15f && temp < 118f)
			{
				return (float)Math.Round(temp, 1);
			}
		}
		catch
		{
		}
		return null;
	}

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate IntPtr AdlMallocDelegate(int size);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int Adl2MainControlCreateDelegate(AdlMallocDelegate callback, int enumConnectedAdapters, out IntPtr context);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int Adl2MainControlDestroyDelegate(IntPtr context);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int Adl2AdapterNumberOfAdaptersGetDelegate(IntPtr context, out int numAdapters);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int Adl2Overdrive5TemperatureGetDelegate(IntPtr context, int adapterIndex, int thermalControllerIndex, [In, Out] byte[] tempBuf);

	[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
	private delegate int Adl2Overdrive5CurrentActivityGetDelegate(IntPtr context, int adapterIndex, [In, Out] byte[] activityBuf);

	private static readonly AdlMallocDelegate AdlMallocCallback = size => Marshal.AllocHGlobal(Math.Max(size, 16));

	private Adl2MainControlDestroyDelegate? _adl2Destroy;
	private Adl2AdapterNumberOfAdaptersGetDelegate? _adl2GetNumAdapters;
	private Adl2Overdrive5TemperatureGetDelegate? _adl2GetTemp;
	private Adl2Overdrive5CurrentActivityGetDelegate? _adl2GetActivity;

	private void TryReadAmdAdlFallback(DateTimeOffset nowUtc, List<TemperatureSensorReading> readings, ref float? gpuLoad)
	{
		if (_adlUnavailable)
		{
			return;
		}
		try
		{
			if (!_adlInitialized)
			{
				if (!NativeLibrary.TryLoad("atiadlxx.dll", out IntPtr lib) &&
					!NativeLibrary.TryLoad("atiadlxy.dll", out lib))
				{
					_adlUnavailable = true;
					return;
				}
				if (!NativeLibrary.TryGetExport(lib, "ADL2_Main_Control_Create", out IntPtr createPtr) ||
					!NativeLibrary.TryGetExport(lib, "ADL2_Adapter_NumberOfAdapters_Get", out IntPtr numPtr))
				{
					NativeLibrary.Free(lib);
					_adlUnavailable = true;
					return;
				}
				var createFn = Marshal.GetDelegateForFunctionPointer<Adl2MainControlCreateDelegate>(createPtr);
				if (createFn(AdlMallocCallback, 1, out IntPtr ctx) != 0 || ctx == IntPtr.Zero)
				{
					NativeLibrary.Free(lib);
					_adlUnavailable = true;
					return;
				}
				_adlLibHandle = lib;
				_adlContext = ctx;
				_adl2GetNumAdapters = Marshal.GetDelegateForFunctionPointer<Adl2AdapterNumberOfAdaptersGetDelegate>(numPtr);
				if (NativeLibrary.TryGetExport(lib, "ADL2_Main_Control_Destroy", out IntPtr destroyPtr) && destroyPtr != IntPtr.Zero)
				{
					_adl2Destroy = Marshal.GetDelegateForFunctionPointer<Adl2MainControlDestroyDelegate>(destroyPtr);
				}
				if (NativeLibrary.TryGetExport(lib, "ADL2_Overdrive5_Temperature_Get", out IntPtr tempPtr) && tempPtr != IntPtr.Zero)
				{
					_adl2GetTemp = Marshal.GetDelegateForFunctionPointer<Adl2Overdrive5TemperatureGetDelegate>(tempPtr);
				}
				if (NativeLibrary.TryGetExport(lib, "ADL2_Overdrive5_CurrentActivity_Get", out IntPtr actPtr) && actPtr != IntPtr.Zero)
				{
					_adl2GetActivity = Marshal.GetDelegateForFunctionPointer<Adl2Overdrive5CurrentActivityGetDelegate>(actPtr);
				}
				_adlInitialized = true;
			}

			if (_adl2GetNumAdapters == null || _adlContext == IntPtr.Zero)
			{
				return;
			}
			if (_adl2GetNumAdapters(_adlContext, out int numAdapters) != 0 || numAdapters <= 0)
			{
				return;
			}

			bool hasGpuTemp = readings.Any(r => r.Origin == TemperatureOrigin.GpuCore);
			int limit = Math.Min(numAdapters, 16);
			for (int idx = 0; idx < limit; idx++)
			{
				if (!hasGpuTemp && _adl2GetTemp != null)
				{
					byte[] tBuf = new byte[32];
					BitConverter.GetBytes(8).CopyTo(tBuf, 0);
					if (_adl2GetTemp(_adlContext, idx, 0, tBuf) == 0)
					{
						int milliC = BitConverter.ToInt32(tBuf, 4);
						float tempC = milliC > 500 ? (milliC / 1000f) : milliC;
						if (tempC > 5f && tempC < 125f)
						{
							readings.Add(new TemperatureSensorReading(
								$"gpu/adl/{idx}",
								"AMD Radeon GPU",
								"GPU Core",
								TemperatureOrigin.GpuCore,
								(float)Math.Round(tempC, 1),
								nowUtc,
								TemperatureReadStatus.Ok,
								null,
								idx));
							hasGpuTemp = true;
						}
					}
				}
				if (!gpuLoad.HasValue && _adl2GetActivity != null)
				{
					byte[] aBuf = new byte[64];
					BitConverter.GetBytes(36).CopyTo(aBuf, 0);
					if (_adl2GetActivity(_adlContext, idx, aBuf) == 0)
					{
						int actPct = BitConverter.ToInt32(aBuf, 16);
						if (actPct >= 0 && actPct <= 100)
						{
							gpuLoad = Compatibility.Clamp(actPct, 0f, 100f);
						}
					}
				}
				if (hasGpuTemp && gpuLoad.HasValue) break;
			}
		}
		catch
		{
			_adlUnavailable = true;
		}
	}

	public void Dispose()
	{
		using (_lhmLock.EnterScope())
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			try
			{
				_lhmComputer?.Close();
			}
			catch
			{
			}
			_lhmComputer = null;
		}
		DisposeThermalCounters();
		DisposeGpuEngineCounters();
		if (_nvmlInitialized)
		{
			try
			{
				nvmlShutdown();
			}
			catch
			{
			}
			_nvmlInitialized = false;
		}
		if (_nvApiLibHandle != IntPtr.Zero)
		{
			try
			{
				NativeLibrary.Free(_nvApiLibHandle);
			}
			catch
			{
			}
			_nvApiLibHandle = IntPtr.Zero;
			_nvApiInitialized = false;
		}
		if (_adlContext != IntPtr.Zero && _adl2Destroy != null)
		{
			try
			{
				_adl2Destroy(_adlContext);
			}
			catch
			{
			}
			_adlContext = IntPtr.Zero;
		}
		if (_adlLibHandle != IntPtr.Zero)
		{
			try
			{
				NativeLibrary.Free(_adlLibHandle);
			}
			catch
			{
			}
			_adlLibHandle = IntPtr.Zero;
			_adlInitialized = false;
		}
	}
}
