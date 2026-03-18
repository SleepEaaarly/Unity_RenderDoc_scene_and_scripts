/******************************************************************************
 * RenderDocBridge.cs
 *
 * Unity C# P/Invoke 封装层 —— 对应 renderdoc_bridge.c 的全部导出函数。
 *
 * 用法：
 *   RenderDocBridge.Initialize();
 *   if (RenderDocBridge.IsAttached) {
 *       RenderDocBridge.SetCapturePath("/sdcard/.../captures/sceneA");
 *       RenderDocBridge.TriggerCapture();
 *   }
 *
 * 注意：
 *   - 仅在 Android 真机上运行（Editor / 非 Android 平台会跳过所有调用）
 *   - 需要将 librenderdoc_bridge.so 放在
 *     Assets/Plugins/Android/libs/arm64-v8a/ 下
 ******************************************************************************/

using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

/// <summary>
/// RenderDoc In-Application API 的 C# 封装。
/// 通过 P/Invoke 调用 librenderdoc_bridge.so 中的 bridge_* 函数。
/// </summary>
public static class RenderDocBridge
{
    private const string LIB_NAME = "renderdoc_bridge";
    private static bool _initialized = false;

    // =========================================================================
    // 日志标签
    // =========================================================================
    private const string TAG = "[RenderDocBridge]";

    // =========================================================================
    // P/Invoke 声明
    // =========================================================================
#if UNITY_ANDROID && !UNITY_EDITOR

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_init();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_init_ex(
        [MarshalAs(UnmanagedType.LPStr)] string soPath);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_is_attached();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_trigger_capture();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_trigger_multi_frame_capture(uint numFrames);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_start_frame_capture();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_end_frame_capture();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_is_frame_capturing();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_set_capture_file_path(
        [MarshalAs(UnmanagedType.LPStr)] string path);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr bridge_get_capture_file_path();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_get_capture_count();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_get_capture_path(
        uint idx,
        [MarshalAs(UnmanagedType.LPStr)] StringBuilder pathBuf,
        uint pathBufLen);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_get_api_version(
        out int major, out int minor, out int patch);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_discard_frame_capture();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_capture_egl_context();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_get_egl_context_info();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_set_capture_option_u32(int option, uint value);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint bridge_get_capture_option_u32(int option);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_set_capture_title(
        [MarshalAs(UnmanagedType.LPStr)] string title);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_set_capture_file_comments(
        [MarshalAs(UnmanagedType.LPStr)] string filePath,
        [MarshalAs(UnmanagedType.LPStr)] string comments);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_is_target_control_connected();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int bridge_show_replay_ui();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint bridge_launch_replay_ui(
        uint connectTargetControl,
        [MarshalAs(UnmanagedType.LPStr)] string cmdline);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint bridge_get_overlay_bits();

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_mask_overlay_bits(uint andMask, uint orMask);

    [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void bridge_set_active_window(IntPtr device, IntPtr wndHandle);

#endif

    // =========================================================================
    // Capture Option 枚举（对应 renderdoc_app.h 中的 RENDERDOC_CaptureOption）
    // =========================================================================

    /// <summary>
    /// RenderDoc 捕获选项枚举。
    /// </summary>
    public enum CaptureOption
    {
        /// <summary>允许 Vulkan 验证层（可能影响性能）</summary>
        AllowVSync = 0,
        /// <summary>允许全屏模式</summary>
        AllowFullscreen = 1,
        /// <summary>启用 API 验证（如 D3D Debug Layer、GL Debug）</summary>
        APIValidation = 2,
        /// <summary>捕获所有命令列表（即使未执行的也捕获）</summary>
        CaptureAllCmdLists = 3,
        /// <summary>调试输出是否静音</summary>
        DebugOutputMute = 4,
        /// <summary>允许非 VSync 的 Fullscreen 模式</summary>
        AllowUnsupportedVendorExtensions = 5,
        /// <summary>捕获所有资源（而不仅仅是被引用的）</summary>
        RefAllResources = 6,
        /// <summary>保存所有初始状态（即使未在帧中使用的资源也保存）</summary>
        SaveAllInitials = 7,
        /// <summary>捕获所有资源的完整初始内容</summary>
        CaptureCallstacks = 8,
        /// <summary>仅在 draw 时捕获调用栈</summary>
        CaptureCallstacksOnlyDraws = 9,
        /// <summary>延迟捕获时间（毫秒）</summary>
        DelayForDebugger = 10,
        /// <summary>验证缓冲区内容</summary>
        VerifyBufferAccess = 11,
        /// <summary>在引用模式下捕获</summary>
        HookIntoChildren = 12,
        /// <summary>软内存限制（MB）</summary>
        SoftMemoryLimit = 13,
    }

    // =========================================================================
    // 公共 API
    // =========================================================================

    /// <summary>
    /// 初始化 RenderDoc API。
    /// 内部执行 dlopen 加载 RenderDoc .so 并调用 RENDERDOC_GetAPI 获取函数指针。
    /// </summary>
    /// <returns>true = 初始化成功, false = 失败（RenderDoc 未加载到进程中）</returns>
    public static bool Initialize()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (_initialized)
        {
            Debug.Log($"{TAG} Already initialized.");
            return true;
        }

        Debug.Log($"{TAG} Initializing RenderDoc API...");

        try
        {
            int result = bridge_init();
            _initialized = (result == 1);

            if (_initialized)
            {
                bridge_get_api_version(out int major, out int minor, out int patch);
                Debug.Log($"{TAG} RenderDoc API loaded successfully! Version: {major}.{minor}.{patch}");
            }
            else
            {
                Debug.LogWarning($"{TAG} bridge_init() returned {result}. " +
                    "RenderDoc is NOT loaded. Make sure Vulkan debug layers are enabled via adb.");
            }
        }
        catch (DllNotFoundException e)
        {
            Debug.LogError($"{TAG} librenderdoc_bridge.so not found! " +
                $"Ensure it's placed in Plugins/Android/libs/arm64-v8a/. Exception: {e.Message}");
            _initialized = false;
        }
        catch (EntryPointNotFoundException e)
        {
            Debug.LogError($"{TAG} bridge_init entry point not found! " +
                $"Library version mismatch? Exception: {e.Message}");
            _initialized = false;
        }

        return _initialized;
#else
        Debug.Log($"{TAG} RenderDoc bridge is only available on Android device. Skipping initialization.");
        return false;
#endif
    }

    /// <summary>
    /// 初始化 RenderDoc API（离线/独立模式）。
    /// 与 Initialize() 的区别：支持传入自定义 .so 路径，适用于手机脱离 PC 的独立捕获。
    /// 内部会按以下优先级尝试加载：
    ///   1. 调用者传入的自定义路径
    ///   2. APK 内的 lib 目录（Android 自动解压的 .so）
    ///   3. RTLD_DEFAULT（进程中已存在的库）
    /// </summary>
    /// <param name="soPath">libVkLayer_GLES_RenderDoc.so 的完整路径，传 null 表示自动搜索</param>
    /// <returns>true = 初始化成功, false = 失败</returns>
    public static bool InitializeEx(string soPath = null)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (_initialized)
        {
            Debug.Log($"{TAG} Already initialized.");
            return true;
        }

        Debug.Log($"{TAG} Initializing RenderDoc API (standalone mode)...");
        if (!string.IsNullOrEmpty(soPath))
        {
            Debug.Log($"{TAG} Custom .so path: {soPath}");
        }

        try
        {
            int result = bridge_init_ex(soPath);
            _initialized = (result == 1);

            if (_initialized)
            {
                bridge_get_api_version(out int major, out int minor, out int patch);
                Debug.Log($"{TAG} RenderDoc API loaded successfully (standalone)! Version: {major}.{minor}.{patch}");
            }
            else
            {
                Debug.LogWarning($"{TAG} bridge_init_ex() returned {result}. " +
                    "RenderDoc library could not be loaded. " +
                    "Ensure libVkLayer_GLES_RenderDoc.so is in Plugins/Android/libs/arm64-v8a/.");
            }
        }
        catch (DllNotFoundException e)
        {
            Debug.LogError($"{TAG} librenderdoc_bridge.so not found! " +
                $"Ensure it's placed in Plugins/Android/libs/arm64-v8a/. Exception: {e.Message}");
            _initialized = false;
        }
        catch (EntryPointNotFoundException e)
        {
            Debug.LogError($"{TAG} bridge_init_ex entry point not found! " +
                $"Need to recompile librenderdoc_bridge.so with standalone support. Exception: {e.Message}");
            _initialized = false;
        }

        return _initialized;
#else
        Debug.Log($"{TAG} RenderDoc bridge is only available on Android device. Skipping initialization.");
        return false;
#endif
    }

    /// <summary>
    /// RenderDoc 是否已成功加载并初始化。
    /// </summary>
    public static bool IsAttached
    {
        get
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return _initialized && bridge_is_attached() == 1;
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// 触发下一帧的单帧捕获。
    /// RenderDoc 会在下一个 Present/SwapBuffers 时捕获完整的一帧。
    /// </summary>
    public static void TriggerCapture()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("TriggerCapture"); return; }
        Debug.Log($"{TAG} Triggering single frame capture...");
        bridge_trigger_capture();
#endif
    }

    /// <summary>
    /// 触发多帧捕获。
    /// </summary>
    /// <param name="numFrames">要捕获的帧数</param>
    public static void TriggerMultiFrameCapture(uint numFrames)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("TriggerMultiFrameCapture"); return; }
        Debug.Log($"{TAG} Triggering multi-frame capture ({numFrames} frames)...");
        bridge_trigger_multi_frame_capture(numFrames);
#endif
    }

    /// <summary>
    /// 手动开始帧捕获（配合 EndFrameCapture 使用）。
    /// 与 TriggerCapture 不同，这允许精确控制捕获的起止范围。
    /// </summary>
    public static void StartFrameCapture()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("StartFrameCapture"); return; }
        Debug.Log($"{TAG} Starting frame capture...");
        bridge_start_frame_capture();
#endif
    }

    /// <summary>
    /// 手动结束帧捕获。
    /// </summary>
    /// <returns>true = 成功, false = 失败</returns>
    public static bool EndFrameCapture()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("EndFrameCapture"); return false; }
        int ret = bridge_end_frame_capture();
        Debug.Log($"{TAG} End frame capture result: {(ret == 1 ? "success" : "failed")}");
        return ret == 1;
#else
        return false;
#endif
    }

    /// <summary>
    /// 检查当前是否正在进行帧捕获。
    /// </summary>
    public static bool IsFrameCapturing
    {
        get
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!_initialized) return false;
            return bridge_is_frame_capturing() == 1;
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// 设置 .rdc 文件的输出路径模板。
    /// RenderDoc 会在路径后追加帧号和时间戳，例如：
    ///   输入: "/sdcard/.../captures/sceneA"
    ///   输出: "/sdcard/.../captures/sceneA_frame1234_2024.01.01_12.00.00.rdc"
    /// </summary>
    /// <param name="path">路径模板字符串（不含 .rdc 后缀）</param>
    public static void SetCapturePath(string path)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("SetCapturePath"); return; }
        Debug.Log($"{TAG} Setting capture path: {path}");
        bridge_set_capture_file_path(path);
#endif
    }

    /// <summary>
    /// 获取当前的 .rdc 文件输出路径模板。
    /// </summary>
    /// <returns>路径模板字符串</returns>
    public static string GetCapturePath()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("GetCapturePath"); return ""; }
        IntPtr ptr = bridge_get_capture_file_path();
        return ptr != IntPtr.Zero ? Marshal.PtrToStringAnsi(ptr) : "";
#else
        return "";
#endif
    }

    /// <summary>
    /// 获取当前会话中已完成的捕获数量。
    /// </summary>
    public static int GetCaptureCount()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) return 0;
        return bridge_get_capture_count();
#else
        return 0;
#endif
    }

    /// <summary>
    /// 获取第 idx 次捕获的 .rdc 文件完整路径。
    /// </summary>
    /// <param name="idx">捕获索引（0 ~ GetCaptureCount()-1）</param>
    /// <returns>.rdc 文件路径，失败返回 null</returns>
    public static string GetCapturePath(int idx)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) return null;

        const int BUF_SIZE = 1024;
        StringBuilder sb = new StringBuilder(BUF_SIZE);
        int ret = bridge_get_capture_path((uint)idx, sb, BUF_SIZE);
        return ret == 1 ? sb.ToString() : null;
#else
        return null;
#endif
    }

    /// <summary>
    /// 获取 RenderDoc API 版本号。
    /// </summary>
    /// <param name="major">主版本号</param>
    /// <param name="minor">次版本号</param>
    /// <param name="patch">补丁版本号</param>
    public static void GetAPIVersion(out int major, out int minor, out int patch)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { major = 0; minor = 0; patch = 0; return; }
        bridge_get_api_version(out major, out minor, out patch);
#else
        major = 0; minor = 0; patch = 0;
#endif
    }

    /// <summary>
    /// 丢弃当前正在进行的帧捕获（不保存到文件）。
    /// </summary>
    /// <returns>true = 成功, false = 失败</returns>
    public static bool DiscardFrameCapture()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("DiscardFrameCapture"); return false; }
        return bridge_discard_frame_capture() == 1;
#else
        return false;
#endif
    }

    /// <summary>
    /// 设置一个 uint32 类型的捕获选项。
    /// </summary>
    /// <param name="option">捕获选项</param>
    /// <param name="value">选项值</param>
    /// <returns>true = 成功, false = 失败</returns>
    public static bool SetCaptureOption(CaptureOption option, uint value)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("SetCaptureOption"); return false; }
        return bridge_set_capture_option_u32((int)option, value) == 1;
#else
        return false;
#endif
    }

    /// <summary>
    /// 获取一个 uint32 类型的捕获选项的当前值。
    /// </summary>
    /// <param name="option">捕获选项</param>
    /// <returns>选项当前值</returns>
    public static uint GetCaptureOption(CaptureOption option)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) return 0;
        return bridge_get_capture_option_u32((int)option);
#else
        return 0;
#endif
    }

    /// <summary>
    /// 为当前正在进行的捕获设置自定义标题（需要 API v1.6.0+）。
    /// 此标题会在 RenderDoc UI 中显示。
    /// </summary>
    /// <param name="title">标题字符串</param>
    public static void SetCaptureTitle(string title)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("SetCaptureTitle"); return; }
        bridge_set_capture_title(title);
#endif
    }

    /// <summary>
    /// 为指定的 .rdc 文件设置注释（需要 API v1.2.0+）。
    /// </summary>
    /// <param name="filePath">.rdc 文件路径，传 null 或 "" 则作用于最近一次捕获</param>
    /// <param name="comments">注释内容</param>
    public static void SetCaptureFileComments(string filePath, string comments)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("SetCaptureFileComments"); return; }
        bridge_set_capture_file_comments(filePath, comments);
#endif
    }

    /// <summary>
    /// 检查 RenderDoc UI 是否已连接到此应用。
    /// </summary>
    public static bool IsTargetControlConnected
    {
        get
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!_initialized) return false;
            return bridge_is_target_control_connected() == 1;
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// 请求 RenderDoc Replay UI 显示到前台（需要 API v1.5.0+）。
    /// </summary>
    /// <returns>true = 请求成功, false = 失败</returns>
    public static bool ShowReplayUI()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("ShowReplayUI"); return false; }
        return bridge_show_replay_ui() == 1;
#else
        return false;
#endif
    }

    /// <summary>
    /// 启动 RenderDoc Replay UI。
    /// </summary>
    /// <param name="connectTargetControl">启动后是否自动连接到此应用</param>
    /// <param name="cmdline">额外命令行参数，可传 null</param>
    /// <returns>Replay UI 进程 PID（> 0 = 成功）</returns>
    public static uint LaunchReplayUI(bool connectTargetControl = true, string cmdline = null)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("LaunchReplayUI"); return 0; }
        return bridge_launch_replay_ui(connectTargetControl ? 1u : 0u, cmdline);
#else
        return 0;
#endif
    }

    /// <summary>
    /// 获取当前的叠加层（Overlay）显示位掩码。
    /// </summary>
    public static uint GetOverlayBits()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) return 0;
        return bridge_get_overlay_bits();
#else
        return 0;
#endif
    }

    /// <summary>
    /// 设置叠加层显示位掩码。新值 = (当前值 & andMask) | orMask
    /// </summary>
    /// <param name="andMask">AND 掩码</param>
    /// <param name="orMask">OR 掩码</param>
    public static void MaskOverlayBits(uint andMask, uint orMask)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("MaskOverlayBits"); return; }
        bridge_mask_overlay_bits(andMask, orMask);
#endif
    }

    /// <summary>
    /// 关闭所有 RenderDoc 叠加层显示。
    /// </summary>
    public static void DisableOverlay()
    {
        MaskOverlayBits(0, 0);
    }

    /// <summary>
    /// 恢复默认的 RenderDoc 叠加层显示。
    /// </summary>
    public static void EnableDefaultOverlay()
    {
        MaskOverlayBits(0, 0xF);
    }

    /// <summary>
    /// 设置活跃窗口。在 Android/Unity 中通常不需要手动调用。
    /// </summary>
    public static void SetActiveWindow(IntPtr device = default, IntPtr wndHandle = default)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!_initialized) { LogNotInitialized("SetActiveWindow"); return; }
        bridge_set_active_window(device, wndHandle);
#endif
    }

    // =========================================================================
    // 内部辅助
    // =========================================================================

    private static void LogNotInitialized(string methodName)
    {
        Debug.LogWarning($"{TAG} {methodName}: RenderDoc API not initialized! " +
            "Call RenderDocBridge.Initialize() first.");
    }
}
