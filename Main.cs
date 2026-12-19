using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Text;

namespace DetailManagerCS
{
    /// <summary>
    /// DetailManager - ATS Plugin Proxy/Loader
    /// 将多个子插件同时载入BVE Trainsim中运行，协调它们之间的手柄状态
    /// </summary>
    public static class AtsMain
    {
        // ==================== 常量定义 ====================
        const int ATS_VERSION = 0x00020000;
        const int MAX_DETAILMODULE_NUM = 64;

        // ==================== ATS Keys ====================
        public enum AtsKey
        {
            S = 0, A1, A2, B1, B2, C1, C2, D, E, F, G, H, I, J, K, L
        }

        // ==================== 初始手柄位置 ====================
        public enum AtsInitialHandlePosition
        {
            ServiceBrake = 0,
            EmergencyBrake,
            Removed
        }

        // ==================== 声音控制指令 ====================
        public static class AtsSoundControlInstruction
        {
            public const int Stop = -10000;
            public const int Play = 1;
            public const int PlayLooping = 0;
            public const int Continue = 2;
        }

        // ==================== 汽笛类型 ====================
        public enum AtsHornType
        {
            Primary = 0,
            Secondary,
            Music
        }

        // ==================== 定速控制指令 ====================
        public static class AtsCscInstruction
        {
            public const int Continue = 0;
            public const int Enable = 1;
            public const int Disable = 2;
        }

        // ==================== 数据结构 ====================
        [StructLayout(LayoutKind.Sequential)]
        public struct AtsVehicleSpec
        {
            public int BrakeNotches;
            public int PowerNotches;
            public int AtsNotch;
            public int B67Notch;
            public int Cars;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct AtsVehicleState
        {
            public double Location;
            public float Speed;
            public int Time;
            public float BcPressure;
            public float MrPressure;
            public float ErPressure;
            public float BpPressure;
            public float SapPressure;
            public float Current;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct AtsBeaconData
        {
            public int Type;
            public int Signal;
            public float Distance;
            public int Optional;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct AtsHandles
        {
            public int Brake;
            public int Power;
            public int Reverser;
            public int ConstantSpeed;
        }

        // ==================== 非托管数组操作 ====================
        /// <summary>
        /// 非托管数组操作（安全版本，无需 /unsafe）
        /// </summary>
        public class AtsIoArray
        {
            /// <summary>
            /// 非托管数组地址
            /// </summary>
            private IntPtr Address { get; set; } = IntPtr.Zero;

            /// <summary>
            /// 数组长度
            /// </summary>
            public int Length { get; private set; } = -1;

            /// <summary>
            /// 获取或设置非托管数组元素
            /// </summary>
            public int this[int index]
            {
                get
                {
                    if (index >= Length || index < 0)
                    {
                        throw new IndexOutOfRangeException(
                            "Unmanaged array index is out of range: " +
                            AppDomain.CurrentDomain.BaseDirectory);
                    }

                    // 使用 Marshal 读取 int（4字节偏移）
                    return Marshal.ReadInt32(Address, index * sizeof(int));
                }
                set
                {
                    if (index >= Length || index < 0)
                    {
                        throw new IndexOutOfRangeException(
                            "Unmanaged array index is out of range: " +
                            AppDomain.CurrentDomain.BaseDirectory);
                    }

                    // 使用 Marshal 写入 int（4字节偏移）
                    Marshal.WriteInt32(Address, index * sizeof(int), value);
                }
            }

            public AtsIoArray() { }

            public AtsIoArray(IntPtr source, int length = 256)
            {
                SetSource(source, length);
            }

            public void SetSource(IntPtr source, int length = 256)
            {
                Address = source;
                Length = length;
            }
        }

        // ==================== 子插件委托类型定义 ====================
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateLoad();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateDispose();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int DelegateGetPluginVersion();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateSetVehicleSpec(AtsVehicleSpec vehicleSpec);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateInitialize(int initialHandlePosition);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate AtsHandles DelegateElapse(AtsVehicleState vehicleState, IntPtr panel, IntPtr sound);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateSetPower(int notch);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateSetBrake(int notch);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateSetReverser(int pos);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateKeyDown(int keyIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateKeyUp(int keyIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateHornBlow(int hornIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateDoorOpen();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateDoorClose();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateSetSignal(int signalIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DelegateSetBeaconData(AtsBeaconData beaconData);

        // ==================== 子插件信息结构 ====================
        private class DetailModule
        {
            public IntPtr HModule { get; set; } = IntPtr.Zero;

            public DelegateLoad AtsLoad { get; set; }
            public DelegateDispose AtsDispose { get; set; }
            public DelegateGetPluginVersion AtsGetPluginVersion { get; set; }
            public DelegateSetVehicleSpec AtsSetVehicleSpec { get; set; }
            public DelegateInitialize AtsInitialize { get; set; }
            public DelegateElapse AtsElapse { get; set; }
            public DelegateSetPower AtsSetPower { get; set; }
            public DelegateSetBrake AtsSetBrake { get; set; }
            public DelegateSetReverser AtsSetReverser { get; set; }
            public DelegateKeyDown AtsKeyDown { get; set; }
            public DelegateKeyUp AtsKeyUp { get; set; }
            public DelegateHornBlow AtsHornBlow { get; set; }
            public DelegateDoorOpen AtsDoorOpen { get; set; }
            public DelegateDoorClose AtsDoorClose { get; set; }
            public DelegateSetSignal AtsSetSignal { get; set; }
            public DelegateSetBeaconData AtsSetBeaconData { get; set; }

            public AtsHandles LastHandle { get; set; } = new AtsHandles();
        }

        // ==================== 全局状态 ====================
        private static string g_moduleDir = string.Empty;
        private static readonly List<DetailModule> g_detailModules = new List<DetailModule>();
        private static readonly AtsHandles[] g_handles = new AtsHandles[2]; // [0]=当前帧, [1]=上一帧
        private static bool g_firstTime = true;

        // ==================== 辅助方法 ====================

        /// <summary>
        /// 从DLL中获取委托
        /// </summary>
        private static T GetDelegate<T>(IntPtr hModule, string procName) where T : Delegate
        {
            IntPtr procAddr = NativeMethods.GetProcAddress(hModule, procName);
            if (procAddr == IntPtr.Zero)
                return null;
            return Marshal.GetDelegateForFunctionPointer<T>(procAddr);
        }

        /// <summary>
        /// 初始化模块目录
        /// </summary>
        private static void InitializeModuleDir()
        {
            if (!string.IsNullOrEmpty(g_moduleDir))
                return;

            // 获取当前DLL的完整路径
            string assemblyPath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            g_moduleDir = Path.GetDirectoryName(assemblyPath) ?? string.Empty;
        }

        // ==================== ATS 导出函数 ====================

        /// <summary>
        /// Called when this plug-in is loaded
        /// 读取 detailmodules.txt，加载所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void Load()
        {
            InitializeModuleDir();
            g_firstTime = true;
            g_detailModules.Clear();
            g_handles[0] = new AtsHandles();
            g_handles[1] = new AtsHandles();

            string configPath = Path.Combine(g_moduleDir, "detailmodules.txt");

            if (!File.Exists(configPath))
            {
                // 配置文件不存在，与C++版本保持一致的行为（抛出异常）
                throw new FileNotFoundException("detailmodules.txt not found", configPath);
            }

            string[] lines = File.ReadAllLines(configPath, Encoding.UTF8);

            foreach (string line in lines)
            {
                string trimmedLine = line.Trim();

                // 跳过空行和注释行
                if (string.IsNullOrEmpty(trimmedLine) || trimmedLine.StartsWith(";") || trimmedLine.StartsWith("#"))
                    continue;

                // 去掉可能的换行符（已经由ReadAllLines处理）
                string modulePath = trimmedLine;

                // 拼接完整路径
                string fullPath = Path.Combine(g_moduleDir, modulePath);

                // 规范化路径（处理 .. 等）
                fullPath = Path.GetFullPath(fullPath);

                if (!File.Exists(fullPath))
                    continue;

                // 加载DLL
                IntPtr hModule = NativeMethods.LoadLibrary(fullPath);
                if (hModule == IntPtr.Zero)
                    continue;

                var module = new DetailModule { HModule = hModule };

                // 获取所有函数指针
                module.AtsLoad = GetDelegate<DelegateLoad>(hModule, "Load");
                module.AtsDispose = GetDelegate<DelegateDispose>(hModule, "Dispose");
                module.AtsGetPluginVersion = GetDelegate<DelegateGetPluginVersion>(hModule, "GetPluginVersion");
                module.AtsSetVehicleSpec = GetDelegate<DelegateSetVehicleSpec>(hModule, "SetVehicleSpec");
                module.AtsInitialize = GetDelegate<DelegateInitialize>(hModule, "Initialize");
                module.AtsElapse = GetDelegate<DelegateElapse>(hModule, "Elapse");
                module.AtsSetPower = GetDelegate<DelegateSetPower>(hModule, "SetPower");
                module.AtsSetBrake = GetDelegate<DelegateSetBrake>(hModule, "SetBrake");
                module.AtsSetReverser = GetDelegate<DelegateSetReverser>(hModule, "SetReverser");
                module.AtsKeyDown = GetDelegate<DelegateKeyDown>(hModule, "KeyDown");
                module.AtsKeyUp = GetDelegate<DelegateKeyUp>(hModule, "KeyUp");
                module.AtsHornBlow = GetDelegate<DelegateHornBlow>(hModule, "HornBlow");
                module.AtsDoorOpen = GetDelegate<DelegateDoorOpen>(hModule, "DoorOpen");
                module.AtsDoorClose = GetDelegate<DelegateDoorClose>(hModule, "DoorClose");
                module.AtsSetSignal = GetDelegate<DelegateSetSignal>(hModule, "SetSignal");
                module.AtsSetBeaconData = GetDelegate<DelegateSetBeaconData>(hModule, "SetBeaconData");

                module.LastHandle = new AtsHandles();

                // 调用子插件的 Load
                module.AtsLoad?.Invoke();

                g_detailModules.Add(module);

                if (g_detailModules.Count >= MAX_DETAILMODULE_NUM)
                    break;
            }
        }

        /// <summary>
        /// Called when this plug-in is unloaded
        /// 卸载所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void Dispose()
        {
            foreach (var module in g_detailModules)
            {
                module.AtsDispose?.Invoke();
                if (module.HModule != IntPtr.Zero)
                {
                    NativeMethods.FreeLibrary(module.HModule);
                }
            }

            g_detailModules.Clear();
            g_handles[0] = new AtsHandles();
            g_handles[1] = new AtsHandles();
        }

        /// <summary>
        /// Returns the version numbers of ATS plug-in
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static int GetPluginVersion()
        {
            return ATS_VERSION;
        }

        /// <summary>
        /// Called when the train is loaded
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void SetVehicleSpec(AtsVehicleSpec vehicleSpec)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsSetVehicleSpec?.Invoke(vehicleSpec);
            }
        }

        /// <summary>
        /// Called when the game is started
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void Initialize(int initialHandlePosition)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsInitialize?.Invoke(initialHandlePosition);
            }
        }

        /// <summary>
        /// Called every frame
        /// 核心协调逻辑：链式传递手柄状态
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static AtsHandles Elapse(AtsVehicleState vehicleState, IntPtr panel, IntPtr sound)
        {
            AtsHandles ret = new AtsHandles();

            if (g_detailModules.Count > 0)
            {
                if (g_firstTime)
                {
                    // 第一帧：将所有子插件的手柄状态同步为初始值
                    for (int i = 0; i < g_detailModules.Count; i++)
                    {
                        var module = g_detailModules[i];

                        if (module.AtsSetPower != null)
                            module.AtsSetPower(g_handles[0].Power);

                        if (module.AtsSetBrake != null)
                            module.AtsSetBrake(g_handles[0].Brake);

                        if (module.AtsSetReverser != null)
                            module.AtsSetReverser(g_handles[0].Reverser);
                    }

                    g_firstTime = false;
                }
                else
                {
                    // 检测 BVE 传来的手柄状态变化，只在变化时通知第0个插件
                    if (g_handles[0].Power != g_handles[1].Power)
                    {
                        if (g_detailModules[0].AtsSetPower != null)
                            g_detailModules[0].AtsSetPower(g_handles[0].Power);
                    }

                    if (g_handles[0].Brake != g_handles[1].Brake)
                    {
                        if (g_detailModules[0].AtsSetBrake != null)
                            g_detailModules[0].AtsSetBrake(g_handles[0].Brake);
                    }

                    if (g_handles[0].Reverser != g_handles[1].Reverser)
                    {
                        if (g_detailModules[0].AtsSetReverser != null)
                            g_detailModules[0].AtsSetReverser(g_handles[0].Reverser);
                    }
                }

                // 保存当前帧状态到上一帧
                g_handles[1] = g_handles[0];

                // 第0个插件：接收 BVE 原始手柄状态，返回新的手柄状态
                if (g_detailModules[0].AtsElapse != null)
                {
                    ret = g_detailModules[0].AtsElapse(vehicleState, panel, sound);
                }

                // 第1~N个插件：接收前一个插件的输出，形成链式处理
                for (int i = 1; i < g_detailModules.Count; i++)
                {
                    var module = g_detailModules[i];

                    // 检测前一个插件的输出与当前插件上一帧的输出是否有变化
                    if (module.LastHandle.Power != ret.Power)
                    {
                        if (module.AtsSetPower != null)
                            module.AtsSetPower(ret.Power);
                    }

                    if (module.LastHandle.Brake != ret.Brake)
                    {
                        if (module.AtsSetBrake != null)
                            module.AtsSetBrake(ret.Brake);
                    }

                    if (module.LastHandle.Reverser != ret.Reverser)
                    {
                        if (module.AtsSetReverser != null)
                            module.AtsSetReverser(ret.Reverser);
                    }

                    // 更新该插件记录的上一次输出
                    module.LastHandle = ret;

                    // 调用该插件的 Elapse，其返回值可能覆盖前面的结果
                    if (module.AtsElapse != null)
                    {
                        ret = module.AtsElapse(vehicleState, panel, sound);
                    }
                }
            }
            else
            {
                // 没有子插件，返回零值
                ret = new AtsHandles();
            }

            return ret;
        }

        /// <summary>
        /// Called when the power is changed
        /// 只更新缓存，不直接通知子插件（在 Elapse 中处理）
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void SetPower(int notch)
        {
            g_handles[0].Power = notch;
        }

        /// <summary>
        /// Called when the brake is changed
        /// 只更新缓存，不直接通知子插件（在 Elapse 中处理）
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void SetBrake(int notch)
        {
            g_handles[0].Brake = notch;
        }

        /// <summary>
        /// Called when the reverser is changed
        /// 只更新缓存，不直接通知子插件（在 Elapse 中处理）
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void SetReverser(int pos)
        {
            g_handles[0].Reverser = pos;
        }

        /// <summary>
        /// Called when any ATS key is pressed
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void KeyDown(int keyIndex)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsKeyDown?.Invoke(keyIndex);
            }
        }

        /// <summary>
        /// Called when any ATS key is released
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void KeyUp(int keyIndex)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsKeyUp?.Invoke(keyIndex);
            }
        }

        /// <summary>
        /// Called when the horn is used
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void HornBlow(int hornIndex)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsHornBlow?.Invoke(hornIndex);
            }
        }

        /// <summary>
        /// Called when the door is opened
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void DoorOpen()
        {
            foreach (var module in g_detailModules)
            {
                module.AtsDoorOpen?.Invoke();
            }
        }

        /// <summary>
        /// Called when the door is closed
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void DoorClose()
        {
            foreach (var module in g_detailModules)
            {
                module.AtsDoorClose?.Invoke();
            }
        }

        /// <summary>
        /// Called when current signal is changed
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void SetSignal(int signalIndex)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsSetSignal?.Invoke(signalIndex);
            }
        }

        /// <summary>
        /// Called when the beacon data is received
        /// 广播给所有子插件
        /// </summary>
        [DllExport(CallingConvention.StdCall)]
        public static void SetBeaconData(AtsBeaconData beaconData)
        {
            foreach (var module in g_detailModules)
            {
                module.AtsSetBeaconData?.Invoke(beaconData);
            }
        }
    }

    /// <summary>
    /// Windows API 封装
    /// </summary>
    internal static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        public static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);
    }
}