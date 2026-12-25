using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;

namespace Chessington.Client;

/// <summary>
/// Builds "CHESSINGTON" from 5-row x 3-column ASCII block letters as real Minecraft-style
/// voxel cubes (two stacked cube layers per filled cell) with a procedural smoothstone
/// texture, renders the scene once from a camera above looking down at the word into an
/// offscreen framebuffer, then adds a black silhouette outline in a post pass and exposes
/// that 2D texture for the main-menu HUD. The FBO keeps a transparent background so the
/// logo composites cleanly over the live menu arena backdrop.
/// </summary>
internal sealed class Logo3D : IDisposable
{
    public const int TextureWidth = 1280;
    public const int TextureHeight = 176;

    private const int FloatsPerVertex = 9; // pos(3) normal(3) color(3)
    private const int LayerCount = 2;
    private const float VoxelSize = 0.94f;

    private static readonly string[] Word =
    {
        "C", "H", "E", "S", "S", "I", "N", "G", "T", "O", "N",
    };

    // Simple 5-row x 3-column pixel letters, one character per voxel column/row.
    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['C'] = new[] { ".##", "#..", "#..", "#..", ".##" },
        ['H'] = new[] { "#.#", "#.#", "###", "#.#", "#.#" },
        ['E'] = new[] { "###", "#..", "##.", "#..", "###" },
        ['S'] = new[] { ".##", "#..", ".#.", "..#", "##." },
        ['I'] = new[] { "###", ".#.", ".#.", ".#.", "###" },
        ['N'] = new[] { "#.#", "###", "#.#", "#.#", "#.#" },
        ['G'] = new[] { ".##", "#..", "#.#", "#.#", ".##" },
        ['T'] = new[] { "###", ".#.", ".#.", ".#.", ".#." },
        ['O'] = new[] { ".#.", "#.#", "#.#", "#.#", ".#." },
    };

    private GL? _gl;
    private uint _fbo;
    private uint _colorTexture;
    private uint _depthRbo;
    private uint _outlinedTexture;
    private uint _outlineFbo;
    private uint _outlineVao;
    private uint _vao;
    private uint _vbo;
    private uint _program;
    private uint _outlineProgram;
    private int _uViewProj;
    private int _uLightDir;
    private int _uOutlineStep;
    private int _uOutlineScene;
    private int _vertexCount;
    private float _halfWidth = 21.5f;
    private float _halfDepth = 2.5f;

    public uint TextureId => _outlinedTexture;

    public void Initialize(GL gl)
    {
        _gl = gl;

        BuildMesh();
        CreateGpuResources(gl);
        RenderToTexture(gl);
    }

    // ------------------------------------------------------------------ voxel mesh

    private readonly List<float> _verts = new();

    private void BuildMesh()
    {
        _verts.Clear();

        int rows = 5;
        int glyphWidth = 3;
        const float spacing = 0.5f;
        float totalCols = Word.Length * glyphWidth + (Word.Length - 1) * spacing;
        float halfCols = (totalCols - 1) * 0.5f;
        float halfRows = (rows - 1) * 0.5f;
        _halfWidth = halfCols + 0.5f;
        _halfDepth = halfRows + 0.5f;

        for (int li = 0; li < Word.Length; li++)
        {
            string[] glyph = Glyphs[Word[li][0]];
            float baseCol = li * (glyphWidth + spacing);

            for (int gy = 0; gy < glyph.Length; gy++)
            {
                string line = glyph[gy];
                for (int gx = 0; gx < glyphWidth; gx++)
                {
                    if (line[gx] != '#')
                        continue;

                    float x = baseCol + gx - halfCols;
                    float z = gy - halfRows;
                    int colorCol = li * glyphWidth + gx;

                    for (int layer = 0; layer < LayerCount; layer++)
                    {
                        float y = 0.5f + layer;
                        Vector3 color = layer == 0 ? BaseStoneColor(colorCol, gy) : TopStoneColor(colorCol, gy);
                        AddVoxelCube(x, y, z, color);
                    }
                }
            }
        }

        _vertexCount = _verts.Count / FloatsPerVertex;
    }

    // Top layer: pale, slightly warm smoothstone. Base layer: darker cool stone so the
    // stacked two-layer look still reads clearly.
    private static Vector3 TopStoneColor(int col, int row)
    {
        float n = Hash(col, row, 11) - 0.5f;
        float n2 = Hash(col, row, 29) - 0.5f;
        return new Vector3(
            0.80f + n * 0.05f,
            0.79f + n * 0.05f,
            0.75f + n2 * 0.05f);
    }

    private static Vector3 BaseStoneColor(int col, int row)
    {
        float n = Hash(col, row, 53) - 0.5f;
        return new Vector3(
            0.46f + n * 0.05f,
            0.50f + n * 0.05f,
            0.57f + n * 0.05f);
    }

    private void AddVoxelCube(float cx, float cy, float cz, Vector3 color)
    {
        float h = VoxelSize * 0.5f;
        float x0 = cx - h, x1 = cx + h;
        float y0 = cy - h, y1 = cy + h;
        float z0 = cz - h, z1 = cz + h;

        // Top (+Y)
        AddQuad(new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), new Vector3(x0, y1, z0),
            Vector3.UnitY, color);
        // Front (+Z, facing the camera)
        AddQuad(new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1),
            Vector3.UnitZ, color);
        // Back (-Z)
        AddQuad(new Vector3(x1, y0, z0), new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0),
            -Vector3.UnitZ, color);
        // Left (-X)
        AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0),
            -Vector3.UnitX, color);
        // Right (+X)
        AddQuad(new Vector3(x1, y0, z1), new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1),
            Vector3.UnitX, color);
        // Bottom (-Y) is never visible from the overhead camera and is omitted.
    }

    private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Vector3 color)
    {
        PushVertex(a, normal, color);
        PushVertex(b, normal, color);
        PushVertex(c, normal, color);
        PushVertex(a, normal, color);
        PushVertex(c, normal, color);
        PushVertex(d, normal, color);
    }

    private void PushVertex(Vector3 p, Vector3 n, Vector3 color)
    {
        _verts.Add(p.X); _verts.Add(p.Y); _verts.Add(p.Z);
        _verts.Add(n.X); _verts.Add(n.Y); _verts.Add(n.Z);
        _verts.Add(color.X); _verts.Add(color.Y); _verts.Add(color.Z);
    }

    // ------------------------------------------------------------------ GPU setup

    private unsafe void CreateGpuResources(GL gl)
    {
        // Offscreen colour texture (transparent background) + depth renderbuffer.
        _colorTexture = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _colorTexture);
        gl.TexImage2D(
            TextureTarget.Texture2D,
            0,
            InternalFormat.Rgba8,
            TextureWidth,
            TextureHeight,
            0,
            PixelFormat.Rgba,
            PixelType.UnsignedByte,
            (void*)0);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        _depthRbo = gl.GenRenderbuffer();
        gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRbo);
        gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, TextureWidth, TextureHeight);

        _fbo = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        gl.FramebufferTexture2D(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.ColorAttachment0,
            TextureTarget.Texture2D,
            _colorTexture,
            0);
        gl.FramebufferRenderbuffer(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.DepthAttachment,
            RenderbufferTarget.Renderbuffer,
            _depthRbo);

        var status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != (GLEnum)FramebufferStatus.Complete)
            throw new InvalidOperationException($"Logo framebuffer incomplete: {status}");
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

        // Final texture (scene + black outline) and its colour-only FBO.
        _outlinedTexture = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _outlinedTexture);
        gl.TexImage2D(
            TextureTarget.Texture2D,
            0,
            InternalFormat.Rgba8,
            TextureWidth,
            TextureHeight,
            0,
            PixelFormat.Rgba,
            PixelType.UnsignedByte,
            (void*)0);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);

        _outlineFbo = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _outlineFbo);
        gl.FramebufferTexture2D(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.ColorAttachment0,
            TextureTarget.Texture2D,
            _outlinedTexture,
            0);
        status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != (GLEnum)FramebufferStatus.Complete)
            throw new InvalidOperationException($"Logo outline framebuffer incomplete: {status}");
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        gl.BindTexture(TextureTarget.Texture2D, 0);
        _outlineVao = gl.GenVertexArray();

        // Mesh VAO/VBO.
        _vao = gl.GenVertexArray();
        gl.BindVertexArray(_vao);
        _vbo = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);

        var span = CollectionsMarshal.AsSpan(_verts);
        fixed (float* p = span)
        {
            gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_verts.Count * sizeof(float)), p, BufferUsageARB.StaticDraw);
        }

        const int stride = FloatsPerVertex * sizeof(float);
        gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
        gl.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, stride, (void*)(6 * sizeof(float)));
        gl.EnableVertexAttribArray(0);
        gl.EnableVertexAttribArray(1);
        gl.EnableVertexAttribArray(2);
        gl.BindVertexArray(0);

        // Shader: directional + ambient block-face lighting with procedural smoothstone.
        _program = CreateProgram(gl, VertexShaderSource, FragmentShaderSource);
        _uViewProj = gl.GetUniformLocation(_program, "uViewProj");
        _uLightDir = gl.GetUniformLocation(_program, "uLightDir");

        _outlineProgram = CreateProgram(gl, OutlineVertexShaderSource, OutlineFragmentShaderSource);
        _uOutlineScene = gl.GetUniformLocation(_outlineProgram, "uScene");
        _uOutlineStep = gl.GetUniformLocation(_outlineProgram, "uStep");
    }

    // ------------------------------------------------------------------ render pass

    private unsafe void RenderToTexture(GL gl)
    {
        // Camera above and in front of the horizontal voxel word, looking down at it.
        const float elevationDegrees = 60f;
        float elevation = elevationDegrees * MathF.PI / 180f;
        Vector3 target = new(0f, 1f, 0f);
        Vector3 eye = target + new Vector3(0f, 52f * MathF.Sin(elevation), 52f * MathF.Cos(elevation));
        Vector3 forward = Vector3.Normalize(target - eye);
        Matrix4x4 view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(
            18f * MathF.PI / 180f,
            TextureWidth / (float)TextureHeight,
            0.1f,
            200f);

        // Fit the projected voxel word exactly inside the texture with a small margin.
        Matrix4x4 raw = view * projection;
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;

        float halfWidth = _halfWidth;
        float halfDepth = _halfDepth;
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? -halfWidth : halfWidth,
                (i & 2) == 0 ? 0f : 2f,
                (i & 4) == 0 ? -halfDepth : halfDepth);
            Vector4 clip = Vector4.Transform(new Vector4(corner, 1f), raw);
            float nx = clip.X / clip.W;
            float ny = clip.Y / clip.W;
            minX = MathF.Min(minX, nx);
            maxX = MathF.Max(maxX, nx);
            minY = MathF.Min(minY, ny);
            maxY = MathF.Max(maxY, ny);
        }

        float spanX = MathF.Max(maxX - minX, 0.001f);
        float spanY = MathF.Max(maxY - minY, 0.001f);
        float scale = MathF.Min(2f * 0.94f / spanX, 2f * 0.86f / spanY);
        float cx = (minX + maxX) * 0.5f;
        float cy = (minY + maxY) * 0.5f;
        var fit = new Matrix4x4(
            scale, 0f, 0f, 0f,
            0f, scale, 0f, 0f,
            0f, 0f, 1f, 0f,
            -cx * scale, -cy * scale, 0f, 1f);
        Matrix4x4 viewProjection = raw * fit;

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        gl.Viewport(0, 0, TextureWidth, TextureHeight);
        gl.Disable(EnableCap.Blend);
        gl.Enable(EnableCap.DepthTest);
        gl.DepthMask(true);
        gl.DepthFunc(DepthFunction.Less);
        gl.Disable(EnableCap.CullFace);
        gl.ClearColor(0.82f, 0.79f, 0.72f, 0f);
        gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        gl.UseProgram(_program);
        Matrix4x4 transposed = viewProjection;
        gl.UniformMatrix4(_uViewProj, 1, false, (float*)&transposed);
        Vector3 lightDir = Vector3.Normalize(new Vector3(0.45f, 1.0f, 0.35f));
        gl.Uniform3(_uLightDir, lightDir.X, lightDir.Y, lightDir.Z);
        gl.BindVertexArray(_vao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)_vertexCount);
        gl.BindVertexArray(0);

        gl.BindVertexArray(0);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        RenderOutline(gl);
    }

    /// <summary>Composites the rendered word over a dilated black silhouette outline.</summary>
    private unsafe void RenderOutline(GL gl)
    {
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _outlineFbo);
        gl.Viewport(0, 0, TextureWidth, TextureHeight);
        gl.Disable(EnableCap.Blend);
        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.CullFace);
        gl.ClearColor(0f, 0f, 0f, 0f);
        gl.Clear(ClearBufferMask.ColorBufferBit);

        gl.UseProgram(_outlineProgram);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _colorTexture);
        gl.Uniform1(_uOutlineScene, 0);
        gl.Uniform2(_uOutlineStep, 5f / TextureWidth, 5f / TextureHeight);
        gl.BindVertexArray(_outlineVao);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        gl.BindVertexArray(0);

        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        gl.BindTexture(TextureTarget.Texture2D, _outlinedTexture);
        gl.GenerateMipmap(TextureTarget.Texture2D);
        gl.BindTexture(TextureTarget.Texture2D, 0);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.UseProgram(0);
        gl.Enable(EnableCap.DepthTest);
        gl.DepthMask(true);
        gl.Enable(EnableCap.CullFace);
    }

    // ------------------------------------------------------------------ disposal

    public void Dispose()
    {
        GL? gl = _gl;
        if (gl is null)
            return;

        if (_vbo != 0) gl.DeleteBuffer(_vbo);
        if (_vao != 0) gl.DeleteVertexArray(_vao);
        if (_program != 0) gl.DeleteProgram(_program);
        if (_outlineProgram != 0) gl.DeleteProgram(_outlineProgram);
        if (_fbo != 0) gl.DeleteFramebuffer(_fbo);
        if (_outlineFbo != 0) gl.DeleteFramebuffer(_outlineFbo);
        if (_depthRbo != 0) gl.DeleteRenderbuffer(_depthRbo);
        if (_colorTexture != 0) gl.DeleteTexture(_colorTexture);
        if (_outlinedTexture != 0) gl.DeleteTexture(_outlinedTexture);
        if (_outlineVao != 0) gl.DeleteVertexArray(_outlineVao);

        _vbo = _vao = _program = _outlineProgram = _fbo = _outlineFbo = _depthRbo = _colorTexture = _outlinedTexture = _outlineVao = 0;
        _gl = null;
    }

    // ------------------------------------------------------------------ helpers

    private static uint CreateProgram(GL gl, string vertexSource, string fragmentSource)
    {
        uint vertex = CompileShader(gl, ShaderType.VertexShader, vertexSource);
        uint fragment = CompileShader(gl, ShaderType.FragmentShader, fragmentSource);
        uint program = gl.CreateProgram();
        gl.AttachShader(program, vertex);
        gl.AttachShader(program, fragment);
        gl.LinkProgram(program);

        gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0)
            throw new InvalidOperationException("Logo shader link failed: " + gl.GetProgramInfoLog(program));

        gl.DetachShader(program, vertex);
        gl.DetachShader(program, fragment);
        gl.DeleteShader(vertex);
        gl.DeleteShader(fragment);
        return program;
    }

    private static uint CompileShader(GL gl, ShaderType type, string source)
    {
        uint shader = gl.CreateShader(type);
        gl.ShaderSource(shader, source);
        gl.CompileShader(shader);

        gl.GetShader(shader, ShaderParameterName.CompileStatus, out int compiled);
        if (compiled == 0)
            throw new InvalidOperationException($"{type} compile failed: {gl.GetShaderInfoLog(shader)}");

        return shader;
    }

    private static float Hash(int a, int b, int c)
    {
        unchecked
        {
            uint h = (uint)(a * 374761393 + b * 668265263 + c * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }

    private const string VertexShaderSource = """
        #version 330 core
        layout (location = 0) in vec3 aPos;
        layout (location = 1) in vec3 aNormal;
        layout (location = 2) in vec3 aColor;

        uniform mat4 uViewProj;

        out vec3 vNormal;
        out vec3 vColor;
        out vec3 vWorldPos;

        void main()
        {
            vNormal = aNormal;
            vColor = aColor;
            vWorldPos = aPos;
            gl_Position = uViewProj * vec4(aPos, 1.0);
        }
        """;

    private const string FragmentShaderSource = """
        #version 330 core
        in vec3 vNormal;
        in vec3 vColor;
        in vec3 vWorldPos;

        uniform vec3 uLightDir;

        out vec4 FragColor;

        float hash31(vec3 p)
        {
            p = fract(p * 0.1031);
            p += dot(p, p.yzx + 33.33);
            return fract((p.x + p.y) * p.z);
        }

        void main()
        {
            vec3 n = normalize(vNormal);

            // Face-local coordinates (one voxel block spans one unit) and a stable block id.
            vec2 faceUv;
            if (abs(n.y) > 0.5)
                faceUv = vWorldPos.xz;
            else if (abs(n.z) > 0.5)
                faceUv = vec2(vWorldPos.x, vWorldPos.y);
            else
                faceUv = vec2(vWorldPos.z, vWorldPos.y);

            vec2 local = fract(faceUv);
            vec2 texel = floor(local * 8.0);       // 8x8 stone texels per block face
            vec2 cluster = floor(texel * 0.5);     // 2x2 texel mottling clusters
            vec3 blockId = floor(vWorldPos + 0.5);

            // Smoothstone-like surface: low-contrast soft blotches, a fine grain, and a
            // slightly darker seam around every block face so cubes stay readable.
            float coarse = hash31(blockId + vec3(cluster, 7.0));
            float fine = hash31(blockId * 1.7 + vec3(texel, 19.0));
            float mottle = 0.92 + (coarse - 0.5) * 0.14 + (fine - 0.5) * 0.05;
            float blockTone = 0.95 + hash31(blockId + 3.0) * 0.10;
            float edge = min(min(local.x, 1.0 - local.x), min(local.y, 1.0 - local.y));
            float seam = mix(0.72, 1.0, smoothstep(0.015, 0.11, edge));

            vec3 base = vColor * blockTone * mottle * seam;

            float diffuse = max(dot(n, normalize(uLightDir)), 0.0);
            float shade = 0.42 + 0.58 * diffuse;
            FragColor = vec4(base * shade, 1.0);
        }
        """;

    // Full-screen triangle generated from gl_VertexID; no vertex buffer needed.
    private const string OutlineVertexShaderSource = """
        #version 330 core
        out vec2 vUv;

        void main()
        {
            vec2 p = vec2((gl_VertexID == 1) ? 3.0 : -1.0, (gl_VertexID == 2) ? 3.0 : -1.0);
            vUv = p * 0.5 + 0.5;
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    private const string OutlineFragmentShaderSource = """
        #version 330 core
        in vec2 vUv;

        uniform sampler2D uScene;
        uniform vec2 uStep;   // outline radius in texture UV units

        out vec4 FragColor;

        void main()
        {
            vec4 center = texture(uScene, vUv);
            if (center.a > 0.01)
            {
                FragColor = vec4(center.rgb, 1.0);
                return;
            }

            // Dilate the silhouette by sampling rings around this transparent pixel.
            float mask = 0.0;
            for (int i = 0; i < 32; i++)
            {
                float a = float(i) * 0.19634954; // 2*pi/32
                vec2 dir = vec2(cos(a), sin(a));
                mask = max(mask, texture(uScene, vUv + dir * uStep).a);
            }
            for (int i = 0; i < 24; i++)
            {
                float a = float(i) * 0.26179939; // 2*pi/24
                vec2 dir = vec2(cos(a), sin(a));
                mask = max(mask, texture(uScene, vUv + dir * uStep * 0.7).a);
            }
            for (int i = 0; i < 16; i++)
            {
                float a = float(i) * 0.39269908; // 2*pi/16
                vec2 dir = vec2(cos(a), sin(a));
                mask = max(mask, texture(uScene, vUv + dir * uStep * 0.4).a);
            }

            FragColor = vec4(0.0, 0.0, 0.0, mask > 0.01 ? 1.0 : 0.0);
        }
        """;
}
