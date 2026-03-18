/******************************************************************************
 * StandaloneCaptureController.cs
 *
 * RenderDoc 离线独立捕获控制器（Vulkan 管线专用）。
 *
 * 与 SceneCaptureController 的区别：
 *   本脚本用于"手机不连接 PC"的离线场景。进入场景后 App 自行完成：
 *     1. 通过 InitializeEx() 从 APK 内的 .so 直接加载 RenderDoc API
 *     2. 将 .rdc 文件保存到手机本地存储（Application.persistentDataPath）
 *     3. 在屏幕上显示捕获进度和结果（因为离线时看不到 logcat）
 *     4. 自动切换场景并重复捕获
 *
 * 捕获方式说明：
 *   使用 RenderDoc 的手动帧捕获 API（StartFrameCapture + EndFrameCapture）。
 *   在 Vulkan 模式下，传入 NULL,NULL —— RenderDoc 自动匹配当前进程中
 *   唯一的 Vulkan device/swapchain。
 *
 * ★ 关键架构说明 ★
 *   RenderDoc 的 Vulkan 捕获完全依赖 Vulkan Layer dispatch chain 机制
 *   （源码注释："we don't register any library or function hooks because
 *    we use the layer system"）。
 *
 *   仅通过 System.loadLibrary 加载 .so 是不够的！Vulkan Loader 必须
 *   知道 RenderDoc Layer 的存在才能将其插入 dispatch chain。
 *
 *   启用方式：通过 adb 设置系统属性（启动 App 前）：
 *     adb shell setprop debug.vulkan.layers VK_LAYER_RENDERDOC_Capture
 *     adb shell am start -n com.zfy.renderdocdemo/com.unity3d.player.UnityPlayerActivity
 *
 *   这与 gpu_debug_layers（Android Settings 数据库）不同：
 *     - gpu_debug_layers: 通过 GraphicsEnvironment 处理，会导致 Unity 降级到 OpenGLES2
 *     - debug.vulkan.layers: Vulkan Loader 直接读取的系统属性，不干扰 Unity 初始化
 *
 *   使用一键脚本 adb_launch_capture.bat 可以自动完成上述设置。
 *
 * 重要前提：
 *   - Player Settings > Auto Graphics API = OFF
 *   - Graphics APIs = 仅 Vulkan（删除所有 OpenGLES）
 *   - Development Build = ON
 *   - APK 中必须包含：
 *       Assets/Plugins/Android/libs/arm64-v8a/libVkLayer_GLES_RenderDoc.so
 *       Assets/Plugins/Android/libs/arm64-v8a/librenderdoc_bridge.so
 *   - 通过 adb_launch_capture.bat 启动（设置 debug.vulkan.layers）
 *   - 打包前必须 Clean Build（删除 Library/Bee/Android 缓存）
 *
 * 使用方法：
 *   1. 将此脚本挂载到每个需要捕获的场景中的一个空 GameObject 上
 *   2. 在 Inspector 中配置 sceneName 和 nextSceneName
 *   3. 确保 SceneCaptureController（连接模式）脚本在此场景中 **未启用**
 *      （两个控制器不应同时激活）
 *   4. 通过 adb_launch_capture.bat 启动 App（而非直接打开 App）
 *
 * .rdc 文件回传：
 *   捕获完成后，.rdc 文件保存在：
 *     /sdcard/Android/data/<packageName>/files/RenderDocCaptures/
 *   通过 adb pull 回传到 PC：
 *     adb pull /sdcard/Android/data/com.zfy.renderdocdemo/files/RenderDocCaptures/ C:\RenderDocCaptures\
 *   或使用 adb_pull_captures.bat 脚本
 ******************************************************************************/

using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public class StandaloneCaptureController : MonoBehaviour
{
    // =========================================================================
    // Inspector 可配置参数
    // =========================================================================

    [Header("场景标识")]
    [Tooltip("当前场景的名称标识，用于 .rdc 文件命名和日志")]
    public string sceneName = "SceneA_Full";

    [Header("下一个要捕获的场景")]
    [Tooltip("填写场景名（需在 Build Settings 中注册）。留空 = 捕获完当前场景后结束")]
    public string nextSceneName = "";

    [Header("捕获设置")]
    [Tooltip("触发捕获前等待的帧数（确保渲染稳定）")]
    public int waitFrames = 120;

    [Tooltip("捕获后等待验证的帧数（确保 .rdc 文件写入完成）")]
    public int verifyWaitFrames = 10;

    [Tooltip("验证重试次数（如果 capture count 没有增加）")]
    public int maxRetries = 3;

    [Header("离线模式设置")]
    [Tooltip("自定义 .rdc 输出根目录名（在 persistentDataPath 下）")]
    public string captureSubDir = "RenderDocCaptures";

    [Tooltip("在屏幕上显示捕获状态 UI（离线模式推荐开启）")]
    public bool showOnScreenUI = true;

    // =========================================================================
    // 日志标签
    // =========================================================================
    private const string TAG = "[StandaloneCapture]";

    // =========================================================================
    // 状态跟踪（用于屏幕 UI 显示）
    // =========================================================================
    private string _statusText = "初始化中...";
    private Color _statusColor = Color.white;
    private bool _captureComplete = false;
    private string _captureOutputDir = "";

    // 收集所有捕获的文件路径，最终一并显示
    private readonly System.Collections.Generic.List<string> _capturedFiles =
        new System.Collections.Generic.List<string>();

    // =========================================================================
    // 生命周期
    // =========================================================================

    void Start()
    {
        Debug.Log($"{TAG} ===== Scene [{sceneName}] loaded (STANDALONE/OFFLINE mode) =====");
        UpdateStatus("检测图形 API...", Color.white);

        // ----- 步骤 0：检测图形 API —— 必须是 Vulkan -----
        var gfxType = SystemInfo.graphicsDeviceType;
        Debug.Log($"{TAG} Graphics API: {gfxType} ({(int)gfxType})");
        Debug.Log($"{TAG} Graphics Device: {SystemInfo.graphicsDeviceName}");
        Debug.Log($"{TAG} Graphics Version: {SystemInfo.graphicsDeviceVersion}");

        if (gfxType != GraphicsDeviceType.Vulkan)
        {
            string errorMsg = $"FATAL: 图形 API 不是 Vulkan！当前: {gfxType}";
            Debug.LogError($"{TAG} {errorMsg}");
            Debug.LogError($"{TAG} 请确认 Player Settings > Graphics APIs 仅保留 Vulkan");
            UpdateStatus($"❌ {errorMsg}\n请检查 Player Settings", Color.red);
            return;
        }

        Debug.Log($"{TAG} ✓ Vulkan 管线已确认");
        UpdateStatus("Vulkan ✓ 正在加载 RenderDoc...", Color.white);

        // ----- 步骤 1：使用 InitializeEx 初始化（离线模式） -----
        // InitializeEx 会尝试从 APK 内的 lib 目录 dlopen RenderDoc .so
        // 不需要 RenderDoc 桌面端注入
        bool success = RenderDocBridge.InitializeEx(null);

        if (!success)
        {
            string errorMsg = "RenderDoc API 加载失败";
            Debug.LogError($"{TAG} {errorMsg}. " +
                "确认 libVkLayer_GLES_RenderDoc.so 已打包在 Plugins/Android/libs/arm64-v8a/");
            UpdateStatus($"❌ {errorMsg}\n确认 .so 文件已打包", Color.red);
            return;
        }

        if (!RenderDocBridge.IsAttached)
        {
            string errorMsg = "RenderDoc API init 成功但 IsAttached=false";
            Debug.LogWarning($"{TAG} {errorMsg}");
            UpdateStatus($"⚠ {errorMsg}", Color.yellow);
            return;
        }

        Debug.Log($"{TAG} ✓ RenderDoc API 加载成功（离线模式）");

        // ----- 步骤 2：设置 capture 路径（离线模式必须自定义路径） -----
        _captureOutputDir = Path.Combine(Application.persistentDataPath, captureSubDir);
        if (!Directory.Exists(_captureOutputDir))
        {
            Directory.CreateDirectory(_captureOutputDir);
            Debug.Log($"{TAG} Created capture directory: {_captureOutputDir}");
        }

        string capturePathTemplate = Path.Combine(_captureOutputDir, sceneName);
        RenderDocBridge.SetCapturePath(capturePathTemplate);
        Debug.Log($"{TAG} Capture path template: {capturePathTemplate}");

        // 设置标题（在 RenderDoc UI 中可见，后续打开 .rdc 时显示）
        RenderDocBridge.SetCaptureTitle($"[Standalone] {sceneName}");

        Debug.Log($"{TAG} Current capture count: {RenderDocBridge.GetCaptureCount()}");
        UpdateStatus($"RenderDoc ✓ 等待渲染稳定...", Color.green);

        // ----- 步骤 3：启动自动捕获协程 -----
        StartCoroutine(CaptureSequence());
    }

    // =========================================================================
    // 捕获协程
    // =========================================================================

    /// <summary>
    /// 自动捕获流程：
    ///   等待渲染稳定 → StartFrameCapture 精确捕获
    ///   → 如果 StartFrameCapture 失败 → 回退到 TriggerCapture
    ///   → 验证 → 加载下一场景或完成
    ///
    /// 关键前提：
    ///   App 必须通过 adb_launch_capture.bat 启动（或手动执行）：
    ///     adb shell setprop debug.vulkan.layers VK_LAYER_RENDERDOC_Capture
    ///     adb shell am start -n {package}/{activity}
    ///
    ///   这让 Vulkan Loader 在 vkCreateInstance 时将 RenderDoc Layer
    ///   插入 dispatch chain，从而能够跟踪 Vulkan device/swapchain。
    ///
    ///   注意：仅通过 ContentProvider + System.loadLibrary 加载 .so 不够！
    ///   RenderDoc 的 Vulkan 捕获依赖 Layer dispatch chain（非 PLT hooking），
    ///   必须通过 debug.vulkan.layers 属性让 Vulkan Loader 知道 Layer 的存在。
    /// </summary>
    private IEnumerator CaptureSequence()
    {
        // ----- 阶段 1：等待渲染稳定 -----
        Debug.Log($"{TAG} Waiting {waitFrames} frames for rendering to stabilize...");

        for (int i = 0; i < waitFrames; i++)
        {
            if (i % 30 == 0) // 每 30 帧更新一次 UI
            {
                UpdateStatus($"等待渲染稳定... {i}/{waitFrames}", Color.white);
            }
            yield return null;
        }

        Debug.Log($"{TAG} Wait complete. Ready to capture [{sceneName}].");
        UpdateStatus($"开始捕获 [{sceneName}]...", Color.cyan);

        // ----- 阶段 2：捕获 -----
        int countBefore = RenderDocBridge.GetCaptureCount();
        bool captureVerified = false;
        bool useTriggerFallback = false;  // 是否已切换到 TriggerCapture 回退模式

        for (int retry = 0; retry < maxRetries; retry++)
        {
            Debug.Log($"{TAG} Capture attempt {retry + 1}/{maxRetries} for [{sceneName}]... " +
                $"(current count: {countBefore}, mode: {(useTriggerFallback ? "TriggerCapture" : "Start/EndFrameCapture")})");
            UpdateStatus($"捕获中 [{sceneName}] (尝试 {retry + 1}/{maxRetries})...", Color.cyan);

            if (!useTriggerFallback)
            {
                // ===== 方式 A：StartFrameCapture + EndFrameCapture（精确捕获） =====
                // 前提：RenderDocEarlyLoader ContentProvider 已在 Vulkan 初始化前加载了 .so
                yield return new WaitForEndOfFrame();

                Debug.Log($"{TAG} Pre-capture: IsFrameCapturing={RenderDocBridge.IsFrameCapturing}");

                Debug.Log($"{TAG} >>> StartFrameCapture");
                RenderDocBridge.StartFrameCapture();

                bool startOk = RenderDocBridge.IsFrameCapturing;
                Debug.Log($"{TAG} Post-start: IsFrameCapturing={startOk}");

                if (!startOk)
                {
                    Debug.LogWarning($"{TAG} StartFrameCapture FAILED (IsFrameCapturing=false).");
                    Debug.LogWarning($"{TAG} This means RenderDoc has no tracked Vulkan device.");
                    Debug.LogWarning($"{TAG} Likely cause: App was NOT launched via adb_launch_capture.bat.");
                    Debug.LogWarning($"{TAG}   RenderDoc Vulkan capture requires the Layer dispatch chain,");
                    Debug.LogWarning($"{TAG}   which is only established when debug.vulkan.layers is set BEFORE app start.");
                    Debug.LogWarning($"{TAG}   Run: adb shell setprop debug.vulkan.layers VK_LAYER_RENDERDOC_Capture");
                    Debug.LogWarning($"{TAG}   Or use adb_launch_capture.bat for one-click setup.");
                    Debug.Log($"{TAG} >>> Falling back to TriggerCapture mode (may also fail without Layer)...");

                    useTriggerFallback = true;
                    UpdateStatus($"StartFrameCapture 不可用，切换到 TriggerCapture...\n" +
                        "⚠ 请使用 adb_launch_capture.bat 启动 App\n" +
                        "（需要 debug.vulkan.layers 系统属性）", Color.yellow);

                    // 不消耗重试次数，立即用 TriggerCapture 重试
                    retry--;

                    for (int i = 0; i < 5; i++)
                        yield return null;

                    continue;
                }

                // 等一帧让 GPU 渲染一个完整的帧
                yield return null;

                // 等到这一帧渲染完毕
                yield return new WaitForEndOfFrame();

                // 结束捕获
                Debug.Log($"{TAG} >>> EndFrameCapture");
                bool endResult = RenderDocBridge.EndFrameCapture();

                if (!endResult)
                {
                    Debug.LogWarning($"{TAG} EndFrameCapture returned false. " +
                        $"Retry {retry + 1}/{maxRetries}...");

                    if (RenderDocBridge.IsFrameCapturing)
                    {
                        Debug.LogWarning($"{TAG} Still capturing, discarding...");
                        RenderDocBridge.DiscardFrameCapture();
                    }

                    for (int i = 0; i < verifyWaitFrames; i++)
                        yield return null;
                    continue;
                }
            }
            else
            {
                // ===== 方式 B：TriggerCapture（回退模式） =====
                // 注意：如果 debug.vulkan.layers 未设置，RenderDoc Layer 不在
                // Vulkan dispatch chain 中，TriggerCapture 也无法工作。

                yield return new WaitForEndOfFrame();

                Debug.Log($"{TAG} >>> TriggerCapture (fallback mode)");
                RenderDocBridge.TriggerCapture();

                // TriggerCapture 会在下一次 Present 时截取
                // 给更长的等待时间（至少 30 帧 ≈ 0.5秒），因为 .rdc 写盘可能比较慢
                Debug.Log($"{TAG} Waiting for TriggerCapture to complete (extended wait)...");
                UpdateStatus($"TriggerCapture 已触发，等待截取完成...", Color.cyan);

                int triggerWaitFrames = Mathf.Max(verifyWaitFrames, 30);
                for (int i = 0; i < triggerWaitFrames; i++)
                    yield return null;
            }

            // ===== 验证捕获结果 =====
            int countAfter = RenderDocBridge.GetCaptureCount();
            Debug.Log($"{TAG} Capture count: {countBefore} → {countAfter}");

            if (countAfter > countBefore)
            {
                captureVerified = true;

                // 获取 .rdc 文件路径
                string capturePath = RenderDocBridge.GetCapturePath(countAfter - 1);

                Debug.Log($"{TAG} ✓ [{sceneName}] capture completed! " +
                    $"(captures: {countBefore} → {countAfter}, " +
                    $"mode: {(useTriggerFallback ? "TriggerCapture" : "Start/EndFrameCapture")})");

                if (!string.IsNullOrEmpty(capturePath))
                {
                    Debug.Log($"{TAG}   .rdc file: {capturePath}");
                    _capturedFiles.Add(capturePath);

                    // 为 .rdc 文件添加注释
                    RenderDocBridge.SetCaptureFileComments(capturePath,
                        $"[Standalone Capture] Scene: {sceneName}\n" +
                        $"Mode: {(useTriggerFallback ? "TriggerCapture (fallback)" : "Start/EndFrameCapture")}\n" +
                        $"Device: {SystemInfo.deviceModel}\n" +
                        $"GPU: {SystemInfo.graphicsDeviceName}\n" +
                        $"Vulkan: {SystemInfo.graphicsDeviceVersion}\n" +
                        $"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
                        $"Unity: {Application.unityVersion}");
                }

                UpdateStatus($"✓ [{sceneName}] 捕获成功！" +
                    (useTriggerFallback ? "（TriggerCapture 模式）" : ""), Color.green);
                break;
            }
            else
            {
                Debug.LogWarning($"{TAG} Capture count unchanged (still {countAfter}). " +
                    $"Retry {retry + 1}/{maxRetries}...");

                if (useTriggerFallback && retry == maxRetries - 1)
                {
                    Debug.LogError($"{TAG} === CRITICAL: Neither StartFrameCapture nor TriggerCapture produced a capture ===");
                    Debug.LogError($"{TAG} Root cause: RenderDoc Vulkan Layer was NOT in the Vulkan dispatch chain.");
                    Debug.LogError($"{TAG} ");
                    Debug.LogError($"{TAG} RenderDoc's Vulkan capture uses the Layer system (NOT PLT hooking).");
                    Debug.LogError($"{TAG} System.loadLibrary alone does NOT enable Vulkan Layer interception.");
                    Debug.LogError($"{TAG} ");
                    Debug.LogError($"{TAG} FIX: Launch app via adb_launch_capture.bat, which runs:");
                    Debug.LogError($"{TAG}   adb shell setprop debug.vulkan.layers VK_LAYER_RENDERDOC_Capture");
                    Debug.LogError($"{TAG}   adb shell am start -n {Application.identifier}/com.unity3d.player.UnityPlayerActivity");
                    Debug.LogError($"{TAG} ");
                    Debug.LogError($"{TAG} Do NOT use gpu_debug_layers (breaks Unity Vulkan initialization).");
                    Debug.LogError($"{TAG} After capture completes, clean up: adb shell setprop debug.vulkan.layers \"\"");
                }

                for (int i = 0; i < verifyWaitFrames; i++)
                    yield return null;
            }
        }

        // ----- 阶段 3：输出结果 -----
        if (!captureVerified)
        {
            Debug.LogError($"{TAG} ✗ [{sceneName}] capture FAILED after {maxRetries} retries!");
            Debug.LogError($"{TAG} Troubleshooting:");
            Debug.LogError($"{TAG}   1. Launch via: adb shell setprop debug.vulkan.layers VK_LAYER_RENDERDOC_Capture");
            Debug.LogError($"{TAG}      then: adb shell am start -n {Application.identifier}/com.unity3d.player.UnityPlayerActivity");
            Debug.LogError($"{TAG}   2. Or use adb_launch_capture.bat (recommended)");
            Debug.LogError($"{TAG}   3. Ensure libVkLayer_GLES_RenderDoc.so is in APK (Plugins/Android/libs/arm64-v8a/)");
            Debug.LogError($"{TAG}   4. Ensure Player Settings > Graphics API = Vulkan only");
            Debug.LogError($"{TAG}   5. Ensure Development Build is enabled");
            Debug.LogError($"{TAG}   6. Do NOT use gpu_debug_layers (breaks Unity Vulkan init)");
            Debug.LogError($"{TAG}   7. CLEAN BUILD required (delete Library/Bee/Android cache)");
            UpdateStatus($"❌ [{sceneName}] 捕获失败！\n" +
                "请使用 adb_launch_capture.bat 启动 App\n" +
                "（需要 debug.vulkan.layers 系统属性）\n" +
                "检查 logcat 获取详情", Color.red);
        }

        // ----- 阶段 4：加载下一场景或结束 -----
        if (!string.IsNullOrEmpty(nextSceneName))
        {
            Debug.Log($"{TAG} Loading next scene: [{nextSceneName}]...");
            UpdateStatus($"加载下一场景: {nextSceneName}...", Color.white);

            // 等待几帧确保日志刷新和 .rdc 写盘
            for (int i = 0; i < 10; i++)
                yield return null;

            // 下一场景加载前，更新 capture path template
            string nextCaptureTemplate = Path.Combine(_captureOutputDir, nextSceneName);
            RenderDocBridge.SetCapturePath(nextCaptureTemplate);
            Debug.Log($"{TAG} Updated capture path for next scene: {nextCaptureTemplate}");

            SceneManager.LoadScene(nextSceneName);
        }
        else
        {
            // ===== 全部完成 =====
            _captureComplete = true;

            int totalCaptures = RenderDocBridge.GetCaptureCount();
            Debug.Log($"{TAG} ===== All captures completed! =====");
            Debug.Log($"{TAG} Total captures: {totalCaptures}");
            if (useTriggerFallback)
            {
                Debug.Log($"{TAG} Note: Used TriggerCapture fallback (StartFrameCapture unavailable).");
                Debug.Log($"{TAG} This usually means debug.vulkan.layers was properly set.");
            }

            for (int i = 0; i < totalCaptures; i++)
            {
                string path = RenderDocBridge.GetCapturePath(i);
                Debug.Log($"{TAG}   Capture[{i}]: {path}");
            }

            Debug.Log($"{TAG} Capture directory: {_captureOutputDir}");
            Debug.Log($"{TAG} To retrieve files, use:");
            Debug.Log($"{TAG}   adb pull {_captureOutputDir}/ C:\\RenderDocCaptures\\");
            Debug.Log($"{TAG} To clean up system property:");
            Debug.Log($"{TAG}   adb shell setprop debug.vulkan.layers \"\"");

            string finalStatus =
                $"===== 全部捕获完成！ =====\n" +
                $"总计: {totalCaptures} 个 .rdc 文件\n" +
                (useTriggerFallback ? $"模式: TriggerCapture (自动回退)\n" : "") +
                $"\n保存位置:\n{_captureOutputDir}/\n\n" +
                $"回传命令:\nadb pull \"{_captureOutputDir}/\" C:\\RenderDocCaptures\\";

            UpdateStatus(finalStatus, Color.green);
        }
    }

    // =========================================================================
    // 屏幕 UI —— 显示捕获进度和结果
    // =========================================================================

    private void UpdateStatus(string text, Color color)
    {
        _statusText = text;
        _statusColor = color;
        Debug.Log($"{TAG} [UI] {text}");
    }

    void OnGUI()
    {
        if (!showOnScreenUI) return;

        // 计算 UI 参数，适配不同分辨率
        float dpiScale = Mathf.Max(1f, Screen.dpi / 160f);
        int fontSize = Mathf.RoundToInt(14 * dpiScale);
        int padding = Mathf.RoundToInt(12 * dpiScale);

        // 半透明背景样式
        GUIStyle bgStyle = new GUIStyle(GUI.skin.box);
        Texture2D bgTex = new Texture2D(1, 1);
        bgTex.SetPixel(0, 0, new Color(0, 0, 0, 0.75f));
        bgTex.Apply();
        bgStyle.normal.background = bgTex;

        // 文字样式
        GUIStyle textStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = fontSize,
            wordWrap = true,
            richText = true,
            alignment = TextAnchor.UpperLeft
        };
        textStyle.normal.textColor = _statusColor;

        // 标题样式
        GUIStyle titleStyle = new GUIStyle(textStyle)
        {
            fontSize = Mathf.RoundToInt(fontSize * 1.2f),
            fontStyle = FontStyle.Bold
        };
        titleStyle.normal.textColor = Color.white;

        // 计算区域尺寸
        float boxWidth = Mathf.Min(Screen.width * 0.9f, 600 * dpiScale);

        // 内容
        string title = "🎯 RenderDoc Standalone Capture";
        string mode = $"模式: 离线独立捕获 | Vulkan";

        // 估算高度
        float contentHeight = _captureComplete
            ? Mathf.Max(200 * dpiScale, 300 * dpiScale)
            : 120 * dpiScale;

        float boxX = (Screen.width - boxWidth) / 2f;
        float boxY = padding;

        // 绘制背景
        GUI.Box(new Rect(boxX, boxY, boxWidth, contentHeight), "", bgStyle);

        float curY = boxY + padding;
        float contentWidth = boxWidth - padding * 2;

        // 标题
        GUI.Label(new Rect(boxX + padding, curY, contentWidth, fontSize * 2), title, titleStyle);
        curY += fontSize * 2 + padding / 2;

        // 模式行
        GUIStyle modeStyle = new GUIStyle(textStyle);
        modeStyle.normal.textColor = new Color(0.7f, 0.7f, 0.7f);
        modeStyle.fontSize = Mathf.RoundToInt(fontSize * 0.85f);
        GUI.Label(new Rect(boxX + padding, curY, contentWidth, fontSize * 1.5f), mode, modeStyle);
        curY += fontSize * 1.5f + padding;

        // 分隔线（用 Box 模拟）
        Texture2D lineTex = new Texture2D(1, 1);
        lineTex.SetPixel(0, 0, new Color(1, 1, 1, 0.2f));
        lineTex.Apply();
        GUI.DrawTexture(new Rect(boxX + padding, curY, contentWidth, 1), lineTex);
        curY += padding;

        // 状态文字
        GUI.Label(new Rect(boxX + padding, curY, contentWidth, contentHeight - (curY - boxY) - padding),
            _statusText, textStyle);
    }

    // =========================================================================
    // 清理
    // =========================================================================
    void OnDestroy()
    {
        // 清理 OnGUI 创建的临时纹理（虽然 GC 会处理，但显式清理更好）
    }
}
