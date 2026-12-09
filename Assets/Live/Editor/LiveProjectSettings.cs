using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityChanLive.EditorTools
{
    /// <summary>
    /// Render settings the live scene relies on, applied to the active URP asset.
    ///   -executeMethod UnityChanLive.EditorTools.LiveProjectSettings.Apply
    /// </summary>
    public static class LiveProjectSettings
    {
        [MenuItem("Live/Setup/Apply Render Settings")]
        public static void Apply()
        {
            var asset = GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null)
            {
                Debug.LogError("[Live] The default render pipeline is not a URP asset.");
                return;
            }

            // Outlines and hair tips alias badly without MSAA.
            asset.msaaSampleCount = 4;
            // Post-processing (bloom, tone mapping) needs HDR.
            asset.supportsHDR = true;
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Debug.Log("[Live] Applied render settings to " + AssetDatabase.GetAssetPath(asset) + ": MSAA 4x, HDR on.");
        }
    }
}
