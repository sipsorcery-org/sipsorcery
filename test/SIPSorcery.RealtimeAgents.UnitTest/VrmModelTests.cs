//-----------------------------------------------------------------------------
// Filename: VrmModelTests.cs
//
// Description: Tests for loading the parts of a glTF or VRM model that FBX exports,
// such as Microsoft's Rocketbox avatars, rely on: node matrices, JPEG textures,
// VRM 0.x and 1.0 expressions, one mesh for the whole body, and blended materials.
// The models are made in the test.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorcery.RealtimeAgents.Avatars.Animation;
using SIPSorcery.RealtimeAgents.Avatars.LipSync;
using SIPSorcery.RealtimeAgents.Avatars.Loading;
using SIPSorcery.RealtimeAgents.Avatars.Scene;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public sealed class VrmModelTests : IDisposable
{
    private const int WIDTH = 160;
    private const int HEIGHT = 120;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vrmmodel-" + Guid.NewGuid().ToString("N"));

    public VrmModelTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void NodeMatrixIsReadAsTranslationRotationAndScale()
    {
        // Column-major, as glTF has it: scale 2, a quarter turn about Y, then a move to (1, 2, 3).
        var gltf = new GltfBuilder();
        gltf.Node("""{ "mesh": 0, "matrix": [ 0, 0, -2, 0, 0, 2, 0, 0, 2, 0, 0, 0, 1, 2, 3, 1 ] }""");
        gltf.Mesh(gltf.Quad(-0.1f, -0.1f, 0.1f, 0.1f, 0f, material: 0));
        gltf.Material(Red);

        var model = GltfLoader.Load(Save(gltf, "matrix.gltf"));

        var node = model.Nodes[0];
        AssertNear(new Vector3(1, 2, 3), node.Translation);
        AssertNear(new Vector3(2, 2, 2), node.Scale);
        Assert.InRange(MathF.Abs(Quaternion.Dot(node.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2))), 0.9999f, 1.0001f);
    }

    [Fact]
    public void Vrm0BlendShapeGroupsDriveTheMouthAndBlink()
    {
        // Morph names no name match finds: only the VRM's own groups say what they do.
        var gltf = new GltfBuilder();
        gltf.Node("""{ "mesh": 0, "translation": [ 0, 1.5, 0 ] }""");
        gltf.Mesh(
            gltf.Quad(-0.1f, -0.1f, 0.1f, 0.1f, 0f, material: 0, MouthOpen, EyesShut),
            targetNames: new[] { "Shape_01", "Shape_02" });
        gltf.Material(Red);
        gltf.Extension("VRM", """
            { "blendShapeMaster": { "blendShapeGroups": [
              { "name": "A", "presetName": "a", "binds": [ { "mesh": 0, "index": 0, "weight": 100 } ], "isBinary": false },
              { "name": "Blink", "presetName": "blink", "binds": [ { "mesh": 0, "index": 1, "weight": 50 } ] },
              { "name": "Smirk", "presetName": "unknown", "binds": [ { "mesh": 0, "index": 1, "weight": 20 } ] },
              { "name": "Broken", "presetName": "o", "binds": [ { "mesh": 7, "index": 0, "weight": 100 }, { "mesh": 0, "index": 9, "weight": 100 } ] }
            ] } }
            """);
        string path = Save(gltf, "vrm0.gltf");

        var model = GltfLoader.Load(path);

        Assert.Equal(new MorphBind(0, 0, 1f), Assert.Single(model.Expressions["aa"].Binds));
        Assert.Equal(new MorphBind(0, 1, 0.5f), Assert.Single(model.Expressions["blink"].Binds));
        Assert.Equal(new MorphBind(0, 1, 0.2f), Assert.Single(model.Expressions["Smirk"].Binds));
        Assert.Empty(model.Expressions["oh"].Binds);           // Binds to a mesh and a morph it hasn't.

        var visemes = new VisemeMapper(model);
        Assert.True(visemes.UsesExpressions);
        Assert.Equal("aa", visemes.Resolved[Viseme.Aa]);
        Assert.False(visemes.Resolved.ContainsKey(Viseme.Oh));
        Assert.Equal(new[] { (0, 0) }, visemes.DrivenMorphs);
        Assert.Equal(new[] { (0, 1) }, new LivenessAnimator(model).DrivenMorphs);
        Assert.Equal(new[] { "aa" }, GlbAvatarModel.Load(path).LipSyncMorphs);

        // The bottom edge drops 10 cm with the mouth open; the top edge 10 cm with the eyes
        // shut, which the blink group binds at half weight.
        var open = Evaluate(model, pose => pose.ExpressionWeights["aa"] = 1f);
        Assert.Equal(1.4f - 0.1f, open[0].Y, 3);
        var blink = Evaluate(model, pose => pose.ExpressionWeights["blink"] = 1f);
        Assert.Equal(1.6f - 0.05f, blink[2].Y, 3);

        // An expression and its morph set by name add up, to no more than full weight.
        var both = Evaluate(model, pose =>
        {
            pose.ExpressionWeights["aa"] = 1f;
            pose.MorphWeights["Shape_01"] = 1f;
        });
        Assert.Equal(1.4f - 0.1f, both[0].Y, 3);
    }

    [Fact]
    public void Vrm1ExpressionsBindByNode()
    {
        // Two nodes share the mesh; the expressions bind only the second's.
        var gltf = new GltfBuilder();
        gltf.Node("""{ "mesh": 0, "translation": [ 1, 1.5, 0 ] }""");
        gltf.Node("""{ "mesh": 0, "translation": [ 0, 1.5, 0 ] }""");
        gltf.Mesh(
            gltf.Quad(-0.1f, -0.1f, 0.1f, 0.1f, 0f, material: 0, MouthOpen, EyesShut),
            targetNames: new[] { "Fcl_ALL_Neutral", "Fcl_ALL_Joy" });
        gltf.Material(Red);
        gltf.Extension("VRMC_vrm", """
            { "specVersion": "1.0", "expressions": {
              "preset": {
                "aa": { "morphTargetBinds": [ { "node": 1, "index": 0, "weight": 1.0 } ] },
                "blinkLeft": { "morphTargetBinds": [ { "node": 1, "index": 1, "weight": 1.0 } ] },
                "blinkRight": { "morphTargetBinds": [ { "node": 1, "index": 1, "weight": 1.0 } ] },
                "happy": { "morphTargetBinds": [ { "node": 1, "index": 1, "weight": 1.0 } ], "isBinary": true }
              },
              "custom": { "aa": { "morphTargetBinds": [ ] } }
            } }
            """);

        var model = GltfLoader.Load(Save(gltf, "vrm1.gltf"));

        Assert.Equal(2, model.Meshes.Count);
        Assert.Equal(new MorphBind(1, 0, 1f), Assert.Single(model.Expressions["aa"].Binds));   // Not the custom one.
        Assert.Equal(new[] { (1, 0) }, new VisemeMapper(model).DrivenMorphs);
        Assert.Equal(new[] { (1, 1) }, new LivenessAnimator(model).DrivenMorphs);       // Both eyes, one morph.

        var mouth = Evaluate(model, pose => pose.ExpressionWeights["aa"] = 1f, mesh: 1);
        Assert.Equal(1.4f - 0.1f, mouth[0].Y, 3);
        Assert.Equal(1.4f, Evaluate(model, pose => pose.ExpressionWeights["aa"] = 1f, mesh: 0)[0].Y, 3);

        // A binary expression is all or nothing.
        Assert.Equal(1.6f, Evaluate(model, pose => pose.ExpressionWeights["happy"] = 0.4f, mesh: 1)[2].Y, 3);
        Assert.Equal(1.5f, Evaluate(model, pose => pose.ExpressionWeights["happy"] = 0.6f, mesh: 1)[2].Y, 3);
    }

    [Fact]
    public void FaceShotFramesTheHeadOfAModelThatIsOneMesh()
    {
        // A blue body and a red head in one mesh, as an FBX export makes it: the mouth
        // morph is on the whole mesh but moves only the head.
        var gltf = new GltfBuilder();
        gltf.Node("""{ "mesh": 0 }""");
        gltf.Mesh(
            new[]
            {
                gltf.Quad(-0.25f, 0f, 0.25f, 1.45f, 0f, material: 1, new float[12]),
                gltf.Quad(-0.1f, 1.5f, 0.1f, 1.7f, 0f, material: 0, MouthOpen),
            },
            targetNames: new[] { "mouth_open" });
        gltf.Material(Red);
        gltf.Material(Blue);
        gltf.Extension("VRM", """
            { "blendShapeMaster": { "blendShapeGroups": [
              { "name": "A", "presetName": "a", "binds": [ { "mesh": 0, "index": 0, "weight": 100 } ] } ] } }
            """);

        var frame = Draw(GlbAvatarModel.Load(Save(gltf, "onemesh.gltf"), faceAway: false));

        var (r, g, b) = Pixel(frame, WIDTH / 2, HEIGHT / 2);
        Assert.True(r > 150 && b < 100, $"The middle of the face shot is ({r}, {g}, {b}), not the red head.");
    }

    [Fact]
    public void BlendedMaterialShowsWhatIsBehindIt()
    {
        // A half see-through red square in front of a blue one, listed first so it would
        // be drawn first, and hide the blue, if blended triangles weren't drawn last.
        var gltf = new GltfBuilder();
        gltf.Node("""{ "mesh": 0, "translation": [ 0, 1.5, 0 ] }""");
        gltf.Mesh(
            gltf.Quad(-0.1f, -0.1f, 0.1f, 0.1f, 0.05f, material: 0),
            gltf.Quad(-0.1f, -0.1f, 0.1f, 0.1f, 0f, material: 1));
        gltf.Material("""{ "pbrMetallicRoughness": { "baseColorFactor": [ 0.9, 0.2, 0.2, 0.5 ] }, "alphaMode": "BLEND" }""");
        gltf.Material(Blue);

        var frame = Draw(GlbAvatarModel.Load(Save(gltf, "blend.gltf")));

        var (r, g, b) = Pixel(frame, WIDTH / 2, HEIGHT / 2);
        Assert.True(r > 110 && b > 110, $"The middle is ({r}, {g}, {b}), not red over blue.");
    }

    [Fact]
    public void JpegTextureIsDrawn()
    {
        var gltf = new GltfBuilder();
        gltf.Node("""{ "mesh": 0, "translation": [ 0, 1.5, 0 ] }""");
        gltf.Mesh(gltf.Quad(-0.1f, -0.1f, 0.1f, 0.1f, 0f, material: 0, uv: true));
        gltf.Material("""{ "pbrMetallicRoughness": { "baseColorTexture": { "index": 0 } } }""");
        gltf.Texture("image/jpeg", Convert.FromBase64String(GreenJpeg));
        var warnings = new List<string>();
        string path = Save(gltf, "jpeg.gltf");

        var texture = GltfLoader.Load(path, warnings.Add).Meshes[0].Primitives[0].Material.BaseColorTexture;

        Assert.Empty(warnings);
        Assert.NotNull(texture);
        var (r, g, b) = Pixel(Draw(GlbAvatarModel.Load(path)), WIDTH / 2, HEIGHT / 2);
        Assert.True(g > 150 && r < 100 && b < 100, $"The middle is ({r}, {g}, {b}), not the green texture.");
    }

    // An 8x8 JPEG of one green, (40, 200, 60), written by libjpeg-turbo.
    private const string GreenJpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAAIAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDoKKKK/lM/zrP/2Q==";

    private const string Red = """{ "pbrMetallicRoughness": { "baseColorFactor": [ 0.9, 0.2, 0.2, 1 ] }, "doubleSided": true }""";
    private const string Blue = """{ "pbrMetallicRoughness": { "baseColorFactor": [ 0.2, 0.2, 0.9, 1 ] }, "doubleSided": true }""";

    // A quad's four corners are bottom-left, bottom-right, top-right, top-left: the
    // mouth drops the bottom edge 10 cm, the eyes bring the top edge down 10 cm.
    private static readonly float[] MouthOpen = { 0, -0.1f, 0, 0, -0.1f, 0, 0, 0, 0, 0, 0, 0 };
    private static readonly float[] EyesShut = { 0, 0, 0, 0, 0, 0, 0, -0.1f, 0, 0, -0.1f, 0 };

    private string Save(GltfBuilder gltf, string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, gltf.Build());
        return path;
    }

    // The positions of one mesh's first primitive, posed.
    private static Vector3[] Evaluate(SkinnedModel model, Action<Pose> set, int mesh = 0)
    {
        var pose = new Pose();
        set(pose);
        return new PoseEvaluator(model).Evaluate(pose).Meshes[mesh].Primitives[0].Positions.ToArray();
    }

    private static byte[] Draw(GlbAvatarModel model)
    {
        using var renderer = new GlbAvatarRenderer(model, encoder: null, new AvatarRendererOptions { Width = WIDTH, Height = HEIGHT, FrameRate = 25 });
        byte[] latest = Array.Empty<byte>();
        renderer.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;
        renderer.RenderNow();
        return latest;
    }

    private static (int R, int G, int B) Pixel(byte[] bgra, int x, int y)
    {
        int o = (y * WIDTH + x) * 4;
        return (bgra[o + 2], bgra[o + 1], bgra[o]);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"Expected {expected}, got {actual}.");

    /// <summary>
    /// Writes a glTF of quads, in metres, facing +Z, with its buffer as a data URI.
    /// </summary>
    private sealed class GltfBuilder
    {
        private readonly List<byte> _buffer = new();
        private readonly List<string> _views = new();
        private readonly List<string> _accessors = new();
        private readonly List<string> _nodes = new();
        private readonly List<string> _meshes = new();
        private readonly List<string> _materials = new();
        private readonly List<string> _images = new();
        private readonly List<string> _extensions = new();

        public void Node(string json) => _nodes.Add(json);

        public void Material(string json) => _materials.Add(json);

        public void Extension(string name, string json) => _extensions.Add($"\"{name}\": {json}");

        public void Mesh(params string[] primitives) => Mesh(primitives, targetNames: null);

        public void Mesh(string primitive, string[] targetNames) => Mesh(new[] { primitive }, targetNames);

        public void Mesh(string[] primitives, string[]? targetNames)
        {
            string extras = targetNames is null ? "" : $", \"extras\": {{ \"targetNames\": [ {string.Join(", ", targetNames.Select(n => $"\"{n}\""))} ] }}";
            _meshes.Add($"{{ \"primitives\": [ {string.Join(", ", primitives)} ]{extras} }}");
        }

        public void Texture(string mimeType, byte[] image) =>
            _images.Add($"{{ \"uri\": \"data:{mimeType};base64,{Convert.ToBase64String(image)}\" }}");

        // A quad from (x0, y0) to (x1, y1) at depth z, with a morph target for each set of
        // four corner deltas.
        public string Quad(float x0, float y0, float x1, float y1, float z, int material, params float[][] morphs) =>
            Quad(x0, y0, x1, y1, z, material, uv: false, morphs);

        public string Quad(float x0, float y0, float x1, float y1, float z, int material, bool uv, params float[][] morphs)
        {
            int positions = Floats(3, true, x0, y0, z, x1, y0, z, x1, y1, z, x0, y1, z);
            int normals = Floats(3, false, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1);
            string attributes = $"\"POSITION\": {positions}, \"NORMAL\": {normals}";
            if (uv)
            {
                attributes += $", \"TEXCOORD_0\": {Floats(2, false, 0, 1, 1, 1, 1, 0, 0, 0)}";
            }
            string targets = morphs.Length == 0
                ? ""
                : $", \"targets\": [ {string.Join(", ", morphs.Select(m => $"{{ \"POSITION\": {Floats(3, true, m)} }}"))} ]";
            return $"{{ \"attributes\": {{ {attributes} }}, \"indices\": {Indices(0, 1, 2, 0, 2, 3)}, \"material\": {material}{targets} }}";
        }

        public string Build()
        {
            string images = _images.Count == 0
                ? ""
                : $"\"images\": [ {string.Join(", ", _images)} ], \"textures\": [ {string.Join(", ", _images.Select((_, i) => $"{{ \"source\": {i} }}"))} ],";
            string extensions = _extensions.Count == 0 ? "" : $"\"extensions\": {{ {string.Join(", ", _extensions)} }},";
            string used = _extensions.Count == 0 ? "" : $"\"extensionsUsed\": [ {string.Join(", ", _extensions.Select(e => e[..(e.IndexOf(':'))]))} ],";
            return $$"""
                {
                  "asset": { "version": "2.0" },
                  {{used}}
                  {{extensions}}
                  "scene": 0,
                  "scenes": [ { "nodes": [ {{string.Join(", ", Enumerable.Range(0, _nodes.Count))}} ] } ],
                  "nodes": [ {{string.Join(", ", _nodes)}} ],
                  "meshes": [ {{string.Join(", ", _meshes)}} ],
                  "materials": [ {{string.Join(", ", _materials)}} ],
                  {{images}}
                  "buffers": [ { "byteLength": {{_buffer.Count}}, "uri": "data:application/octet-stream;base64,{{Convert.ToBase64String(_buffer.ToArray())}}" } ],
                  "bufferViews": [ {{string.Join(", ", _views)}} ],
                  "accessors": [ {{string.Join(", ", _accessors)}} ]
                }
                """;
        }

        private int Floats(int components, bool bounds, params float[] values)
        {
            int offset = _buffer.Count;
            foreach (var value in values)
            {
                _buffer.AddRange(BitConverter.GetBytes(value));
            }
            _views.Add($"{{ \"buffer\": 0, \"byteOffset\": {offset}, \"byteLength\": {values.Length * 4} }}");
            string type = components == 3 ? "VEC3" : "VEC2";
            string minMax = "";
            if (bounds)
            {
                var min = new float[components];
                var max = new float[components];
                for (int c = 0; c < components; c++)
                {
                    min[c] = values.Where((_, i) => i % components == c).Min();
                    max[c] = values.Where((_, i) => i % components == c).Max();
                }
                minMax = $", \"min\": [ {Join(min)} ], \"max\": [ {Join(max)} ]";
            }
            _accessors.Add($"{{ \"bufferView\": {_views.Count - 1}, \"componentType\": 5126, \"count\": {values.Length / components}, \"type\": \"{type}\"{minMax} }}");
            return _accessors.Count - 1;
        }

        private int Indices(params ushort[] indices)
        {
            int offset = _buffer.Count;
            foreach (var index in indices)
            {
                _buffer.AddRange(BitConverter.GetBytes(index));
            }
            while (_buffer.Count % 4 != 0)
            {
                _buffer.Add(0);                    // The next view starts aligned.
            }
            _views.Add($"{{ \"buffer\": 0, \"byteOffset\": {offset}, \"byteLength\": {indices.Length * 2} }}");
            _accessors.Add($"{{ \"bufferView\": {_views.Count - 1}, \"componentType\": 5123, \"count\": {indices.Length}, \"type\": \"SCALAR\" }}");
            return _accessors.Count - 1;
        }

        private static string Join(float[] values) => string.Join(", ", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
    }
}
