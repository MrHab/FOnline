#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using RealmOfAshes.Game;
using UnityEditor;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    public static class RoaEnemyThreatTelegraphProbe
    {
        [MenuItem("Realm of Ashes/Снимок предупреждения атаки NPC")]
        private static void CapturePreview()
        {
            const int width = 1200;
            const int height = 675;
            GameObject stage = null;
            GameObject cameraObject = null;
            RenderTexture target = null;
            Texture2D image = null;
            Material groundMaterial = null;
            Material actorMaterial = null;
            Material playerMaterial = null;
            RenderTexture previous = RenderTexture.active;
            try
            {
                stage = new GameObject("Attack warning preview");
                GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
                ground.transform.SetParent(stage.transform, false);
                ground.transform.localPosition = new Vector3(0f, -0.05f, 0f);
                ground.transform.localScale = new Vector3(12f, 0.1f, 12f);
                groundMaterial = FlatMaterial(new Color(0.28f, 0.25f, 0.20f));
                ground.GetComponent<Renderer>().sharedMaterial = groundMaterial;

                GameObject enemy = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                enemy.transform.SetParent(stage.transform, false);
                enemy.transform.localPosition = Vector3.up;
                enemy.transform.localScale = new Vector3(0.72f, 0.85f, 0.72f);
                actorMaterial = FlatMaterial(new Color(0.24f, 0.28f, 0.29f));
                enemy.GetComponent<Renderer>().sharedMaterial = actorMaterial;

                Vector3 playerPosition = new Vector3(2.3f, 0f, 1.5f);
                GameObject player = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                player.transform.SetParent(stage.transform, false);
                player.transform.localPosition = playerPosition + Vector3.up;
                playerMaterial = FlatMaterial(new Color(0.65f, 0.66f, 0.56f));
                player.GetComponent<Renderer>().sharedMaterial = playerMaterial;

                RoaEnemyThreatTelegraph warning = stage.AddComponent<RoaEnemyThreatTelegraph>();
                warning.Present(RoaEnemyThreatTelegraph.Evaluate(0.08f, 0.4f, true, true),
                    Vector3.zero, playerPosition, true);
                foreach (Transform node in stage.GetComponentsInChildren<Transform>(true))
                    node.gameObject.layer = 30;

                cameraObject = new GameObject("Attack warning preview camera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.cullingMask = 1 << 30;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.08f, 0.08f, 0.08f);
                camera.orthographic = true;
                camera.orthographicSize = 3.1f;
                camera.transform.position = new Vector3(5f, 7f, 8f);
                camera.transform.LookAt(new Vector3(1.1f, 0f, 0.7f));
                target = new RenderTexture(width, height, 24);
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                image = new Texture2D(width, height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                image.Apply();
                string path = Path.GetFullPath(Path.Combine(Application.dataPath,
                    "../Temp/AttackTelegraphPreview.png"));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, image.EncodeToPNG());
                Debug.Log("[ПРЕДУПРЕЖДЕНИЕ NPC] снимок: " + path);
            }
            catch (Exception error)
            {
                Debug.LogError("[ПРЕДУПРЕЖДЕНИЕ NPC] снимок не создан: " + error);
            }
            finally
            {
                RenderTexture.active = previous;
                if (image != null) UnityEngine.Object.DestroyImmediate(image);
                if (target != null) UnityEngine.Object.DestroyImmediate(target);
                if (cameraObject != null) UnityEngine.Object.DestroyImmediate(cameraObject);
                if (stage != null) UnityEngine.Object.DestroyImmediate(stage);
                if (groundMaterial != null) UnityEngine.Object.DestroyImmediate(groundMaterial);
                if (actorMaterial != null) UnityEngine.Object.DestroyImmediate(actorMaterial);
                if (playerMaterial != null) UnityEngine.Object.DestroyImmediate(playerMaterial);
            }
        }

        private static Material FlatMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit")
                ?? Shader.Find("Unlit/Color");
            var material = new Material(shader);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            return material;
        }

        [MenuItem("Realm of Ashes/Проверить предупреждение атаки NPC")]
        private static void Run()
        {
            GameObject root = null;
            try
            {
                RoaEnemyThreatTelegraph.Frame early = RoaEnemyThreatTelegraph.Evaluate(
                    0.38f, 0.4f, true, true);
                RoaEnemyThreatTelegraph.Frame urgent = RoaEnemyThreatTelegraph.Evaluate(
                    0.05f, 0.4f, true, true);
                RoaEnemyThreatTelegraph.Frame party = RoaEnemyThreatTelegraph.Evaluate(
                    0.18f, 0.52f, false, false);
                RoaEnemyThreatTelegraph.Frame expired = RoaEnemyThreatTelegraph.Evaluate(
                    0f, 0.4f, true, true);

                Require(early.Visible && early.Progress < 0.1f,
                    "warning does not begin at the server window boundary");
                Require(urgent.Radius < early.Radius && urgent.Width > early.Width
                    && urgent.Color.r >= urgent.Color.g,
                    "attack tell does not converge and intensify before impact");
                Require(party.Visible && !party.TargetsLocalPlayer && party.AimAlpha <= 0f,
                    "party warning incorrectly draws a personal aim line");
                Require(!expired.Visible, "expired warning stays visible after impact");

                root = new GameObject("Enemy threat telegraph probe");
                RoaEnemyThreatTelegraph view = root.AddComponent<RoaEnemyThreatTelegraph>();
                view.Present(urgent, new Vector3(2f, 0f, 3f), new Vector3(6f, 0f, 7f), true);
                Require(view.ActiveRendererCount == 2,
                    "targeted ranged warning is missing ring or aim line");
                view.Present(expired, Vector3.zero, Vector3.forward, true);
                Require(view.ActiveRendererCount == 0,
                    "warning renderers are not disabled after expiry");

                RoaAudio audio = root.AddComponent<RoaAudio>();
                if (audio.GeneratedClipCount == 0)
                {
                    MethodInfo awake = typeof(RoaAudio).GetMethod("Awake",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    Require(awake != null, "audio Awake is missing");
                    awake.Invoke(audio, null);
                }
                Require(audio.ThreatWarningCueReady && audio.GeneratedClipCount == 38,
                    "personal threat warning audio is missing");

                Debug.Log("[ПРЕДУПРЕЖДЕНИЕ NPC] готово: сходящееся кольцо, личная линия и скрытие проверены.");
            }
            catch (Exception error)
            {
                Debug.LogError("[ПРЕДУПРЕЖДЕНИЕ NPC] ошибка: " + error.Message);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
