// 由 verify.sh 临时放入独立 Unity 项目的 Assets/Editor。此脚本不包含在动画包中。
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class FramoraClipSmoke
{
    [Serializable]
    private sealed class Layout
    {
        public int frameCount;
        public int fps;
        public bool pixelArt;
    }

    public static void Check()
    {
        var json = File.ReadAllText(Path.Combine(Application.dataPath, "..", "expected.json"));
        var expected = JsonUtility.FromJson<Layout>(json);
        var id = AssetDatabase.FindAssets("t:AnimationClip", new[] { "Assets/Framora" }).Single();
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(id));
        var binding = AnimationUtility.GetObjectReferenceCurveBindings(clip).Single();
        if (binding.type != typeof(SpriteRenderer) || binding.path != "" || binding.propertyName != "m_Sprite")
            throw new InvalidOperationException("The clip must bind the root SpriteRenderer.");
        var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
        if (keys.Length != expected.frameCount || !clip.isLooping || clip.frameRate != expected.fps ||
            Mathf.Abs(clip.length - keys.Length / clip.frameRate) > .0001f)
            throw new InvalidOperationException("Clip length, fps, frame count or loop mode differs from the export.");

        var filter = expected.pixelArt ? FilterMode.Point : FilterMode.Bilinear;
        var go = new GameObject("Framora validation");
        try
        {
            var renderer = go.AddComponent<SpriteRenderer>();
            go.AddComponent<Animator>();
            for (int i = 0; i < keys.Length; i++)
            {
                var sprite = keys[i].value as Sprite;
                if (!sprite || sprite.name != $"frame_{i + 1:0000}" || Mathf.Abs(keys[i].time - i / clip.frameRate) > .0001f)
                    throw new InvalidOperationException($"Wrong sprite or key time at index {i}.");
                var importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(sprite));
                if (!importer.alphaIsTransparency || importer.mipmapEnabled || !importer.DoesSourceTextureHaveAlpha()
                    || sprite.texture.filterMode != filter)
                    throw new InvalidOperationException($"Texture settings for {sprite.name}, expected {filter}, got {sprite.texture.filterMode}.");
                clip.SampleAnimation(go, (i + .05f) / clip.frameRate);
                if (renderer.sprite != sprite) throw new InvalidOperationException($"Missing binding at index {i}.");
            }
            Debug.Log($"FRAMORA_OK {keys.Length} frames, {clip.frameRate} fps, {clip.length}s, alpha, loop, {filter}");
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }
}
