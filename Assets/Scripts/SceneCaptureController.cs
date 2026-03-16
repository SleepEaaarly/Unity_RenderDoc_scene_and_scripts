/******************************************************************************
 * SceneCaptureController.cs
 *
 * RenderDoc 自动场景捕获控制器（Vulkan 管线专用）。
 *
 * 功能：
 *   1. 在场景 Start() 时检测图形 API 是否为 Vulkan
 *   2. 初始化 RenderDoc API
 *   3. 使用 RenderDoc 默认路径保存 .rdc 文件（兼容桌面端远程连接）
 *   4. 等待若干帧让渲染稳定
 *   5. 使用 StartFrameCapture/EndFrameCapture 手动帧捕获并验证结果
 *   6. 如果有下一个场景需要捕获，自动加载并重复流程
 *
 * 捕获方式说明：
 *   使用 RenderDoc 的手动帧捕获 API（StartFrameCapture + EndFrameCapture），
 *   而非 TriggerCapture。在 Vulkan 模式下，传入 NULL,NULL 即可 ——
 *   RenderDoc 自动匹配当前进程中唯一的 Vulkan device/swapchain。
 *
 * 重要前提：
 *   - Player Settings > Auto Graphics API = OFF
 *   - Graphics APIs = 仅 Vulkan（删除所有 OpenGLES）
 *   - Development Build = ON
 *   - 打包前必须 Clean Build（删除 Library/Bee/Android 缓存）
 *
 * 使用方法：
 *   1. 将此脚本挂载到每个需要捕获的场景中的一个空 GameObject 上
 *   2. 在 Inspector 中配置 sceneName（当前场景标识）和 nextSceneName（下一场景名）
 *   3. 第一个场景（SceneA_Full）设置 nextSceneName 为 "SceneB_Partial"
 *   4. 最后一个场景（SceneB_Partial）的 nextSceneName 留空
 ******************************************************************************/

using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public class SceneCaptureController : MonoBehaviour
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

    // =========================================================================
    // 日志标签
    // =========================================================================
    private const string TAG = "[SceneCaptureController]";

    // =========================================================================
    // 生命周期
    // =========================================================================

    void Start()
    {
        Debug.Log($"{TAG} ===== Scene [{sceneName}] loaded =====");

        // 步骤 0：检测图形 API —— 必须是 Vulkan
        var gfxType = SystemInfo.graphicsDeviceType;
        Debug.Log($"{TAG} Graphics API: {gfxType} ({(int)gfxType})");
        Debug.Log($"{TAG} Graphics Device: {SystemInfo.graphicsDeviceName}");
        Debug.Log($"{TAG} Graphics Version: {SystemInfo.graphicsDeviceVersion}");

        if (gfxType != GraphicsDeviceType.Vulkan)
        {
            Debug.LogError($"{TAG} ╔════════════════════════════════════════════════════╗");
            Debug.LogError($"{TAG} ║  FATAL: 当前图形 API 不是 Vulkan！                ║");
            Debug.LogError($"{TAG} ║  当前 API: {gfxType} ({(int)gfxType})");
            Debug.LogError($"{TAG} ║  RenderDoc 帧捕获需要 Vulkan 管线。               ║");
            Debug.LogError($"{TAG} ╠════════════════════════════════════════════════════╣");
            Debug.LogError($"{TAG} ║  请检查以下设置：                                 ║");
            Debug.LogError($"{TAG} ║  1. Player Settings > Other Settings              ║");
            Debug.LogError($"{TAG} ║     Auto Graphics API: OFF（取消勾选）            ║");
            Debug.LogError($"{TAG} ║     Graphics APIs: 仅保留 Vulkan                  ║");
            Debug.LogError($"{TAG} ║     （删除 OpenGLES3 和 OpenGLES2）                ║");
            Debug.LogError($"{TAG} ║  2. 修改设置后，必须删除 Library 缓存：           ║");
            Debug.LogError($"{TAG} ║     删除 Library/Bee/Android/                      ║");
            Debug.LogError($"{TAG} ║     删除 Library/Bee/artifacts/Android/            ║");
            Debug.LogError($"{TAG} ║     删除 Library/PlayerDataCache/Android/          ║");
            Debug.LogError($"{TAG} ║  3. 然后 Clean Build（File > Build Settings > Build）║");
            Debug.LogError($"{TAG} ╚════════════════════════════════════════════════════╝");
            return; // 不继续执行捕获流程
        }

        Debug.Log($"{TAG} ✓ Vulkan 管线已确认，继续初始化 RenderDoc...");

        // 步骤 1：初始化 RenderDoc API
        bool success = RenderDocBridge.Initialize();

        if (!success)
        {
            Debug.LogWarning($"{TAG} RenderDoc not available. " +
                "Capture will be skipped. This is normal in Editor or without Vulkan debug layers.");
            return;
        }

        if (!RenderDocBridge.IsAttached)
        {
            Debug.LogWarning($"{TAG} RenderDoc API init succeeded but IsAttached=false. Skipping capture.");
            return;
        }

        // 步骤 2：捕获路径设置
        //   方案 A：不自定义路径，让 RenderDoc 使用默认路径。
        //   当通过 RenderDoc 桌面端远程连接启动 App 时，RenderDoc 会将 .rdc 文件
        //   保存在它自己管理的临时目录中，桌面端可以直接定位和打开这些文件。
        //
        //   如需自动化回传（如 CI/CD），可在截帧完成后通过
        //   RenderDocBridge.GetCapturePath(idx) 获取实际保存路径，再 adb pull 拉回。
        //
        // [已禁用] 自定义路径会导致 RenderDoc 桌面端 "File not found" 错误：
        // string captureDir = Path.Combine(Application.persistentDataPath, "captures");
        // if (!Directory.Exists(captureDir))
        // {
        //     Directory.CreateDirectory(captureDir);
        //     Debug.Log($"{TAG} Created capture directory: {captureDir}");
        // }
        // string capturePathTemplate = Path.Combine(captureDir, sceneName);
        // RenderDocBridge.SetCapturePath(capturePathTemplate);
        // Debug.Log($"{TAG} Capture path set to: {capturePathTemplate}");

        // 使用 SetCaptureTitle 为截帧添加场景标识（不影响文件路径，但在 RenderDoc UI 中可见）
        RenderDocBridge.SetCaptureTitle(sceneName);
        Debug.Log($"{TAG} Using RenderDoc default capture path (managed by RenderDoc desktop)");
        Debug.Log($"{TAG} Capture title set to: {sceneName}");
        Debug.Log($"{TAG} Current capture count: {RenderDocBridge.GetCaptureCount()}");

        // 步骤 3：启动自动捕获协程
        StartCoroutine(CaptureSequence());
    }

    // =========================================================================
    // 捕获协程
    // =========================================================================

    /// <summary>
    /// 自动捕获流程：等待渲染稳定 → StartFrameCapture → 等一帧 → EndFrameCapture → 验证 → 加载下一场景
    /// 
    /// Vulkan 模式下：
    ///   StartFrameCapture/EndFrameCapture 传入 NULL,NULL，
    ///   RenderDoc 自动匹配当前进程中唯一的 Vulkan device/window。
    ///   无需额外的 EGL context 缓存等操作。
    /// </summary>
    private IEnumerator CaptureSequence()
    {
        // ----- 阶段 1：等待渲染稳定 -----
        Debug.Log($"{TAG} Waiting {waitFrames} frames for rendering to stabilize...");

        for (int i = 0; i < waitFrames; i++)
        {
            yield return null; // 等待一帧
        }

        Debug.Log($"{TAG} Wait complete. Ready to capture [{sceneName}].");

        // ----- 阶段 2：使用 StartFrameCapture/EndFrameCapture 手动捕获 -----
        int countBefore = RenderDocBridge.GetCaptureCount();
        bool captureVerified = false;

        for (int retry = 0; retry < maxRetries; retry++)
        {
            Debug.Log($"{TAG} Capture attempt {retry + 1}/{maxRetries} for [{sceneName}]... " +
                $"(current count: {countBefore})");

            // 等到当前帧渲染完毕（确保在帧边界开始捕获）
            yield return new WaitForEndOfFrame();

            // 打印捕获前状态
            Debug.Log($"{TAG} Pre-capture state: IsFrameCapturing={RenderDocBridge.IsFrameCapturing}");

            // 开始捕获 —— 从此刻起 RenderDoc 开始记录所有 Vulkan 命令
            Debug.Log($"{TAG} >>> StartFrameCapture");
            RenderDocBridge.StartFrameCapture();

            // 关键检查：Start 是否真正成功？
            bool startOk = RenderDocBridge.IsFrameCapturing;
            Debug.Log($"{TAG} Post-start state: IsFrameCapturing={startOk}");

            if (!startOk)
            {
                Debug.LogError($"{TAG} StartFrameCapture FAILED! " +
                    "IsFrameCapturing is still false after StartFrameCapture.");
                Debug.LogError($"{TAG} This means RenderDoc could not find a matching Vulkan device.");
                Debug.LogError($"{TAG} Check logcat tag 'RenderDocBridge' for details.");

                // 重试前等几帧
                for (int i = 0; i < verifyWaitFrames; i++)
                {
                    yield return null;
                }
                continue;
            }

            // 等一帧让 GPU 渲染一个完整的帧
            yield return null;

            // 等到这一帧渲染完毕（确保所有 GPU 命令已提交）
            yield return new WaitForEndOfFrame();

            // 结束捕获 —— RenderDoc 停止记录并保存 .rdc 文件
            Debug.Log($"{TAG} >>> EndFrameCapture");
            bool endResult = RenderDocBridge.EndFrameCapture();

            if (endResult)
            {
                // EndFrameCapture 返回 true，双重验证：检查 capture count 是否增加
                int countAfter = RenderDocBridge.GetCaptureCount();

                if (countAfter > countBefore)
                {
                    captureVerified = true;

                    // 获取最新一次捕获的文件路径
                    string capturePath = RenderDocBridge.GetCapturePath(countAfter - 1);

                    Debug.Log($"{TAG} ✓ [{sceneName}] capture completed! " +
                        $"(captures: {countBefore} → {countAfter})");

                    if (!string.IsNullOrEmpty(capturePath))
                    {
                        Debug.Log($"{TAG}   .rdc file: {capturePath}");

                        // 为 .rdc 文件添加注释
                        RenderDocBridge.SetCaptureFileComments(capturePath,
                            $"Auto-captured from Unity scene: {sceneName}\n" +
                            $"Timestamp: {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    }

                    break;
                }
                else
                {
                    Debug.LogWarning($"{TAG} EndFrameCapture succeeded but capture count unchanged " +
                        $"(still {countAfter}). Retry {retry + 1}/{maxRetries}...");
                }
            }
            else
            {
                Debug.LogWarning($"{TAG} EndFrameCapture returned false. " +
                    $"Retry {retry + 1}/{maxRetries}...");

                // EndFrameCapture 失败时，检查是否仍在捕获状态
                if (RenderDocBridge.IsFrameCapturing)
                {
                    Debug.LogWarning($"{TAG} Still in capturing state, discarding...");
                    RenderDocBridge.DiscardFrameCapture();
                }
            }

            // 重试前等几帧让系统稳定
            for (int i = 0; i < verifyWaitFrames; i++)
            {
                yield return null;
            }
        }

        // ----- 阶段 3：输出结果 -----
        if (!captureVerified)
        {
            Debug.LogError($"{TAG} ✗ [{sceneName}] capture FAILED after {maxRetries} retries!");
            Debug.LogError($"{TAG} ========== TROUBLESHOOTING GUIDE ==========");
            Debug.LogError($"{TAG} 1. Check logcat for 'RenderDocBridge' tag:");
            Debug.LogError($"{TAG}    adb logcat -s RenderDocBridge:* Unity:* RenderDoc:*");
            Debug.LogError($"{TAG} 2. Ensure Unity is running in Vulkan mode:");
            Debug.LogError($"{TAG}    Player Settings > Auto Graphics API OFF > Vulkan only");
            Debug.LogError($"{TAG} 3. Launch App via RenderDoc desktop (remote connection):");
            Debug.LogError($"{TAG}    Do NOT use gpu_debug_layers (breaks Vulkan init!)");
            Debug.LogError($"{TAG}    Instead: RenderDoc > Replay Context > select device > Launch");
            Debug.LogError($"{TAG} 4. Clear any residual gpu_debug_layers settings:");
            Debug.LogError($"{TAG}    adb shell settings delete global enable_gpu_debug_layers");
            Debug.LogError($"{TAG}    adb shell settings delete global gpu_debug_layers");
            Debug.LogError($"{TAG} 5. Verify RenderDoc layer loaded: check for 'RENDERDOC_GetAPI' in logcat");
            Debug.LogError($"{TAG} 6. Ensure Development Build is enabled in Player Settings");
            Debug.LogError($"{TAG} ============================================");
        }

        // ----- 阶段 4：加载下一个场景或结束 -----
        if (!string.IsNullOrEmpty(nextSceneName))
        {
            Debug.Log($"{TAG} Loading next scene: [{nextSceneName}]...");

            // 等待几帧确保日志刷新
            for (int i = 0; i < 5; i++)
            {
                yield return null;
            }

            SceneManager.LoadScene(nextSceneName);
        }
        else
        {
            Debug.Log($"{TAG} ===== All captures completed! =====");
            Debug.Log($"{TAG} Total captures in this session: {RenderDocBridge.GetCaptureCount()}");

            // 列出所有捕获文件
            int totalCaptures = RenderDocBridge.GetCaptureCount();
            for (int i = 0; i < totalCaptures; i++)
            {
                string path = RenderDocBridge.GetCapturePath(i);
                Debug.Log($"{TAG}   Capture[{i}]: {path}");
            }

            Debug.Log($"{TAG} Capture files are managed by RenderDoc (default path).");
            Debug.Log($"{TAG} You can open them directly in RenderDoc desktop via the Captures panel.");
            Debug.Log($"{TAG} To retrieve files manually, use the paths listed above with 'adb pull'.");
        }
    }
}
