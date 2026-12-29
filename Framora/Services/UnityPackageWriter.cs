using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Framora.Services;

/// <summary>无脚本的 Unity 包。每个 PNG 对应一个 Sprite，动画直接绑定 SpriteRenderer.m_Sprite。</summary>
internal static class UnityPackageWriter
{
    public const string PackageName = "Animation.unitypackage";

    public static void Write(string folder, string sourceName, int count, int fps, bool pixelArt, CancellationToken ct)
    {
        if (count <= 0 || fps <= 0) throw new ArgumentException("Unity 动画至少需要一帧。");
        var title = new string(sourceName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(40).ToArray());
        if (string.IsNullOrEmpty(title)) title = "Animation";
        var root = $"Assets/Framora/{title}_{Guid.NewGuid().ToString("N")[..8]}";
        string[] ids = new string[count];
        using var file = File.Create(Path.Combine(folder, PackageName));
        using var compressed = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(compressed, TarEntryFormat.Ustar);

        void Add(string name, Stream data) => tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = data });
        void Text(string name, string value)
        {
            using var data = new MemoryStream(Encoding.UTF8.GetBytes(value));
            Add(name, data);
        }
        string Entry(string path, string metadata)
        {
            var id = Guid.NewGuid().ToString("N");
            var dir = "./" + id + "/";
            tar.WriteEntry(new UstarTarEntry(TarEntryType.Directory, dir));
            Text(dir + "pathname", path);
            Text(dir + "asset.meta", $"fileFormatVersion: 2\nguid: {id}\n{metadata}\n");
            return id;
        }

        Entry(root, "folderAsset: yes\nDefaultImporter:\n  externalObjects: {}");
        var metadata = SpriteMetadata(pixelArt);
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string filename = $"frame_{i + 1:0000}.png";
            ids[i] = Entry($"{root}/{filename}", metadata);
            using var frame = File.OpenRead(Path.Combine(folder, filename));
            Add($"./{ids[i]}/asset", frame);
        }
        var clip = Entry($"{root}/{title}.anim", "NativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 7400000");
        Text($"./{clip}/asset", Animation(title, ids, fps));
    }

    private static string Animation(string title, string[] ids, int fps)
    {
        string Time(int index) => ((float)index / fps).ToString("R", CultureInfo.InvariantCulture);
        string Sprite(string guid) => $"{{fileID: 21300000, guid: {guid}, type: 3}}";
        // Unity 为每个 Sprite 键保留一整个采样周期。不要在结尾重复首帧。
        var keys = new StringBuilder();
        var mapping = new StringBuilder();
        for (int i = 0; i < ids.Length; i++)
        {
            keys.Append($"    - time: {Time(i)}\n      value: {Sprite(ids[i])}\n");
            mapping.Append($"    - {Sprite(ids[i])}\n");
        }
        return $$"""
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!74 &7400000
            AnimationClip:
              m_ObjectHideFlags: 0
              m_Name: "{{title}}"
              serializedVersion: 7
              m_Legacy: 0
              m_Compressed: 0
              m_UseHighQualityCurve: 1
              m_RotationCurves: []
              m_CompressedRotationCurves: []
              m_EulerCurves: []
              m_PositionCurves: []
              m_ScaleCurves: []
              m_FloatCurves: []
              m_PPtrCurves:
              - serializedVersion: 2
                curve:
            {{keys}}    attribute: m_Sprite
                path: ""
                classID: 212
                script: {fileID: 0}
                flags: 2
              m_SampleRate: {{fps}}
              m_WrapMode: 0
              m_ClipBindingConstant:
                genericBindings:
                - serializedVersion: 2
                  path: 0
                  attribute: 0
                  script: {fileID: 0}
                  typeID: 212
                  customType: 23
                  isPPtrCurve: 1
                  isIntCurve: 0
                  isSerializeReferenceCurve: 0
                pptrCurveMapping:
            {{mapping}}  m_AnimationClipSettings:
                serializedVersion: 2
                m_StartTime: 0
                m_StopTime: {{Time(ids.Length)}}
                m_LoopTime: 1
                m_KeepOriginalPositionY: 1
              m_EditorCurves: []
              m_EulerEditorCurves: []
              m_Events: []

            """;
    }

    private static string SpriteMetadata(bool pixelArt) => $$"""
        TextureImporter:
          serializedVersion: 13
          internalIDToNameTable: []
          externalObjects: {}
          mipmaps:
            enableMipMap: 0
            sRGBTexture: 1
          isReadable: 0
          textureFormat: 1
          maxTextureSize: 16384
          textureSettings:
            serializedVersion: 2
            filterMode: {{(pixelArt ? 0 : 1)}}
            aniso: 1
            wrapU: 1
            wrapV: 1
            wrapW: 1
          nPOTScale: 0
          spriteMode: 1
          spriteExtrude: 1
          spriteMeshType: 0
          alignment: 0
          spritePivot: {x: 0.5, y: 0.5}
          spritePixelsToUnits: 100
          alphaUsage: 1
          alphaIsTransparency: 1
          textureType: 8
          textureShape: 1
          platformSettings:
          - serializedVersion: 4
            buildTarget: DefaultTexturePlatform
            maxTextureSize: 16384
            textureFormat: -1
            textureCompression: 0
            compressionQuality: 50
            overridden: 0
        """;
}
