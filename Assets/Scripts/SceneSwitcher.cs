/******************************************************************************
 * SceneSwitcher.cs
 *
 * 极简场景切换脚本，配合 UI Button 的 OnClick() 事件使用。
 *
 * 使用方法：
 *   1. 将此脚本挂载到场景中任意 GameObject 上
 *   2. 在 Inspector 中填写 targetSceneName（目标场景名）
 *   3. 选中 Button，在 OnClick() 中：
 *      - 拖入挂载了此脚本的 GameObject
 *      - 选择 SceneSwitcher > SwitchScene()
 ******************************************************************************/

using UnityEngine;
using UnityEngine.SceneManagement;

public class SceneSwitcher : MonoBehaviour
{
    [Tooltip("点击按钮后要切换到的目标场景名（需在 Build Settings 中注册）")]
    public string targetSceneName = "";

    /// <summary>
    /// 切换到目标场景。供 Button OnClick() 调用。
    /// </summary>
    public void SwitchScene()
    {
        if (string.IsNullOrEmpty(targetSceneName))
        {
            Debug.LogWarning("[SceneSwitcher] targetSceneName is empty!");
            return;
        }

        Debug.Log($"[SceneSwitcher] Switching to: {targetSceneName}");
        SceneManager.LoadScene(targetSceneName);
    }
}
