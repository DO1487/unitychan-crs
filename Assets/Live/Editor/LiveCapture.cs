using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;

namespace UnityChanLive.EditorTools
{
    /// <summary>
    /// Renders check images of the character without entering Play Mode, so the look
    /// can be reviewed from a batch-mode run (do not pass -nographics):
    ///   Unity -batchmode -quit -projectPath . -executeMethod UnityChanLive.EditorTools.LiveCapture.CaptureCharacter
    /// Images are written to Captures/ at the project root (git-ignored).
    /// </summary>
    public static class LiveCapture
    {
        const string CharacterPrefab = "Assets/UnityChan/Prefabs/CandyRockStar.prefab";
        const string DanceClipModel = "Assets/UnityChan/Animations/C86unitychan_001_SAK01_Final.fbx";
        const int Width = 1280;
        const int Height = 720;
        const int Supersample = 2;   // render size = output size x this, see Render
        const int Msaa = 4;

        struct Shot
        {
            public string name;
            public float danceTime;   // < 0: rest pose
            public float yaw;         // camera angle around the character, 0 = front
            public bool closeUp;
        }

        [MenuItem("Live/Capture/Character Check Images")]
        public static void CaptureCharacter()
        {
            var shots = new List<Shot>
            {
                new Shot { name = "01_rest_front", danceTime = -1, yaw = 0 },
                new Shot { name = "02_rest_face", danceTime = -1, yaw = 0, closeUp = true },
                new Shot { name = "03_rest_three_quarter", danceTime = -1, yaw = 35 },
                new Shot { name = "04_dance_20s", danceTime = 20, yaw = 20 },
                new Shot { name = "05_dance_60s", danceTime = 60, yaw = -25 },
                new Shot { name = "06_dance_60s_face", danceTime = 60, yaw = -15, closeUp = true },
            };

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefab);
            if (prefab == null) { Debug.LogError("[Live] Missing " + CharacterPrefab); return; }
            var character = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            var animator = character.GetComponent<Animator>();

            var danceClip = FindClip(DanceClipModel);

            // Lighting: a warm key light from the front left (the character faces +Z, so the
            // light travels toward -Z), and a magenta point light behind on the right to check
            // that additional lights reach the toon shader.
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.35f, 0.35f, 0.4f);
            RenderSettings.skybox = null;
            AddLight("Key Light", LightType.Directional, new Color(1f, 0.96f, 0.9f), 1.3f, new Vector3(35, 150, 0), Vector3.zero, true);
            AddLight("Back Light", LightType.Point, new Color(1f, 0.2f, 0.8f), 12f, Vector3.zero, new Vector3(-1.2f, 1.8f, -1.2f), false).range = 6;

            var camera = new GameObject("Capture Camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.08f, 0.08f, 0.12f);
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 100;
            camera.allowMSAA = true;

            var outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Captures"));
            Directory.CreateDirectory(outDir);

            // Humanoid clips must be evaluated through a PlayableGraph so that the muscle
            // curves are retargeted onto the avatar (AnimationMode sampling only moves
            // the generic transform curves).
            PlayableGraph graph = default;
            AnimationClipPlayable clipPlayable = default;
            if (danceClip != null && animator != null)
            {
                animator.applyRootMotion = false;
                // The prefab uses CullUpdateTransforms; nothing has rendered the character
                // yet in a batch run, so the graph would leave every bone at rest.
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                graph = PlayableGraph.Create("LiveCapture");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "Dance", animator);
                clipPlayable = AnimationClipPlayable.Create(graph, danceClip);
                clipPlayable.SetApplyFootIK(true);
                output.SetSourcePlayable(clipPlayable);
            }

            try
            {
                foreach (var shot in shots)
                {
                    var baked = new List<SkinnedMeshRenderer>();
                    var standIns = new List<GameObject>();
                    try
                    {
                        if (shot.danceTime >= 0)
                        {
                            if (!graph.IsValid()) continue;
                            clipPlayable.SetTime(shot.danceTime);
                            graph.Evaluate();
                            BakeSkinnedMeshes(character, baked, standIns);
                        }

                        Frame(camera, animator, character.transform, shot);
                        var path = Path.Combine(outDir, shot.name + ".png");
                        Render(camera, path);
                        Debug.Log("[Live] Captured " + path);
                    }
                    finally
                    {
                        foreach (var go in standIns)
                        {
                            Object.DestroyImmediate(go.GetComponent<MeshFilter>().sharedMesh);
                            Object.DestroyImmediate(go);
                        }
                        foreach (var smr in baked) smr.enabled = true;
                    }
                }
            }
            finally
            {
                if (graph.IsValid()) graph.Destroy();
            }
        }

        // Skinning normally runs in the player loop, which does not tick inside a batch-mode
        // method: without this the meshes keep their rest-pose skin and only follow their
        // root bones (gloves and shoes fly off, arms stay in the T-pose). BakeMesh skins on
        // demand, so each skinned mesh is replaced by a baked stand-in for the shot.
        // Meshes without bones (the face parts, blendshapes only) already follow their
        // parent bone and are left alone: baking them misplaces the face.
        static void BakeSkinnedMeshes(GameObject character, List<SkinnedMeshRenderer> baked, List<GameObject> standIns)
        {
            foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!smr.enabled || smr.sharedMesh == null || smr.bones.Length == 0) continue;
                var mesh = new Mesh { name = smr.sharedMesh.name + " (baked)" };
                smr.BakeMesh(mesh); // in the renderer's position and rotation, without its scale
                var go = new GameObject(smr.name + " (baked)");
                go.transform.SetPositionAndRotation(smr.transform.position, smr.transform.rotation);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = smr.sharedMaterials;
                renderer.shadowCastingMode = smr.shadowCastingMode;
                renderer.receiveShadows = smr.receiveShadows;
                smr.enabled = false;
                baked.Add(smr);
                standIns.Add(go);
            }
        }

        static AnimationClip FindClip(string modelPath)
        {
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(modelPath))
            {
                var clip = asset as AnimationClip;
                if (clip != null && !clip.name.StartsWith("__preview__")) return clip;
            }
            Debug.LogWarning("[Live] No animation clip found in " + modelPath);
            return null;
        }

        static Light AddLight(string name, LightType type, Color color, float intensity, Vector3 euler, Vector3 position, bool shadows)
        {
            var light = new GameObject(name).AddComponent<Light>();
            light.type = type;
            light.color = color;
            light.intensity = intensity;
            light.transform.eulerAngles = euler;
            light.transform.position = position;
            light.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            return light;
        }

        // Points the camera at the character, using the hips to find where it faces.
        static void Frame(Camera camera, Animator animator, Transform root, Shot shot)
        {
            var center = root.position + Vector3.up * 0.8f;
            var forward = root.forward;
            var head = root.position + Vector3.up * 1.35f;

            if (animator != null && animator.isHuman)
            {
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                var l = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                var r = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
                var h = animator.GetBoneTransform(HumanBodyBones.Head);
                if (hips != null) center = new Vector3(hips.position.x, root.position.y + 0.8f, hips.position.z);
                if (l != null && r != null)
                {
                    var right = r.position - l.position;
                    right.y = 0;
                    if (right.sqrMagnitude > 1e-6f) forward = Vector3.Cross(right.normalized, Vector3.up);
                }
                if (h != null) head = h.position + Vector3.up * 0.05f;
            }

            var dir = Quaternion.Euler(0, shot.yaw, 0) * forward;
            if (shot.closeUp)
            {
                camera.fieldOfView = 20;
                camera.transform.position = head + dir * 1.0f;
                camera.transform.LookAt(head);
            }
            else
            {
                camera.fieldOfView = 30;
                camera.transform.position = center + dir * 3.6f + Vector3.up * 0.1f;
                camera.transform.LookAt(center);
            }
        }

        // Renders at twice the output size with 4x MSAA, then halves it with a bilinear blit
        // (each output pixel averages 2x2 rendered pixels). URP takes the MSAA sample count
        // from the target texture, so a plain RenderTexture would render without MSAA; the
        // extra resolution keeps the thin toon outlines from breaking up into dots.
        static void Render(Camera camera, string path)
        {
            var rt = new RenderTexture(Width * Supersample, Height * Supersample, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                antiAliasing = Msaa,
                filterMode = FilterMode.Bilinear,
            };
            var output = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.Create();
            output.Create();
            var previous = RenderTexture.active;
            try
            {
                var request = new RenderPipeline.StandardRequest();
                if (RenderPipeline.SupportsRenderRequest(camera, request))
                {
                    request.destination = rt;
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
                else
                {
                    camera.targetTexture = rt;
                    camera.Render();
                    camera.targetTexture = null;
                }

                Graphics.Blit(rt, output); // also makes output the active render texture

                RenderTexture.active = output;
                var image = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                image.Apply();
                File.WriteAllBytes(path, image.EncodeToPNG());
                Object.DestroyImmediate(image);
            }
            finally
            {
                RenderTexture.active = previous;
                rt.Release();
                Object.DestroyImmediate(rt);
                output.Release();
                Object.DestroyImmediate(output);
            }
        }
    }
}
